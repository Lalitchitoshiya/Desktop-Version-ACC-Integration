using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Connector.Desktop.Bridge;

public sealed record BridgeSession(string Url, string Token, int ProcessId, int WindowsSessionId);

public sealed partial class DesktopBridge(LocalWorkspace workspace, ExportInbox inbox, RetrievalInbox? retrievals = null) : IAsyncDisposable
{
    private WebApplication? app;
    public RetrievalInbox Retrievals { get; } = retrievals ?? new RetrievalInbox(workspace);
    public BridgeSession Session { get; private set; } = null!;
    public event Action? ActivateRequested;

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.Limits.MaxRequestBodySize = ExportInbox.MaxBytes;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
        });
        app = builder.Build();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        app.Use(async (context, next) =>
        {
            if (context.Request.Host.Host != "127.0.0.1" || context.Request.Headers.ContainsKey("Origin")
                || context.Request.Headers.ContainsKey("X-Dev-User"))
            {
                await Error(context, 403, "forbidden", "Only the authorized local desktop client may use this bridge.");
                return;
            }
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString()),
                    Encoding.UTF8.GetBytes("Bearer " + token)))
            {
                await Error(context, 401, "unauthenticated", "A valid desktop session is required.");
                return;
            }
            try { await next(context); }
            catch (ExportRejectedException e) { await Error(context, e.Status, e.Code, e.Message); }
            catch (BadHttpRequestException e) { await Error(context, e.StatusCode, "invalid_request", "The export could not be received."); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (IOException) { await Error(context, 500, "storage_error", "Check local disk space and retry the same request."); }
        });
        app.MapGet("/desktop/v1/capabilities", () => Results.Json(new { localInspection = true, retrievalHandoff = true, retrievalTargetCheck = true, retrievalImportProtocol = true, retrievalImport = false, accConnected = false, maxBytes = ExportInbox.MaxBytes }));
        app.MapPost("/desktop/v1/activate", () => { ActivateRequested?.Invoke(); return Results.NoContent(); });
        app.MapPost("/desktop/v1/exports/{id:guid}", async (Guid id, HttpContext context) =>
        {
            if (context.Request.ContentType != "application/octet-stream")
                throw new ExportRejectedException(415, "unsupported_content_type", "Send a CSV/INP application/octet-stream body.");
            string Header(string name) => Uri.UnescapeDataString(context.Request.Headers[name].ToString());
            var unreadableText = Header("X-Unreadable-Fields");
            if (!int.TryParse(unreadableText.Length == 0 ? "0" : unreadableText, out var unreadable))
                throw new ExportRejectedException(400, "invalid_export", "Invalid unreadable-field count.");
            var intent = new ExportIntent(id, Header("X-Network-Name"), Header("X-Source-Version"),
                Header("X-Client-Instance"), Header("X-File-Name"), unreadable);
            var receipt = await inbox.ReceiveAsync(intent, context.Request.Body, context.RequestAborted);
            return Results.Json(receipt, ExportInbox.Json);
        });
        app.MapGet("/desktop/v1/exports/{id:guid}", async (Guid id, HttpContext context) =>
        {
            var receipt = await inbox.FindAsync(id, context.RequestAborted);
            return receipt is null
                ? Results.Json(new { error = "not_found", message = "No completed local inspection for this request.", details = new { } }, statusCode: 404)
                : Results.Json(receipt, ExportInbox.Json);
        });
        app.MapPost("/desktop/v1/retrievals/{id:guid}", async (Guid id, HttpContext context) =>
        {
            if (context.Request.ContentType?.Split(';')[0].Trim() != "application/json")
                throw new ExportRejectedException(415, "unsupported_content_type", "Send application/json.");
            using var body = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) != 0)
            {
                if (body.Length + read > RetrievalInbox.MaxIntentBytes)
                    throw new ExportRejectedException(413, "intent_too_large", "Retrieval intent exceeds 16 KiB.");
                body.Write(buffer, 0, read);
            }
            RetrievalIntent intent;
            try
            {
                intent = JsonSerializer.Deserialize<RetrievalIntent>(body.ToArray(), ExportInbox.Json)
                    ?? throw new JsonException();
            }
            catch (JsonException) { throw new ExportRejectedException(400, "invalid_json", "Invalid retrieval intent JSON."); }
            if (intent.RequestId != id)
                throw new ExportRejectedException(400, "invalid_retrieval", "Request ID differs from route.");
            return Results.Json(await Retrievals.RegisterAsync(intent, context.RequestAborted), ExportInbox.Json);
        });
        app.MapGet("/desktop/v1/retrievals/{id:guid}", async (Guid id, HttpContext context) =>
            Results.Json(await Retrievals.FindAsync(id, context.Request.Headers["X-Client-Instance"].ToString(),
                context.RequestAborted), ExportInbox.Json));
        app.MapGet("/desktop/v1/retrievals/{id:guid}/target-check", async (Guid id, HttpContext context) =>
        {
            var owner=context.Request.Headers["X-Client-Instance"].ToString();
            var receipt=await Retrievals.FindAsync(id,owner,context.RequestAborted);
            var finished=receipt.State=="Cancelled";
            return Results.Json(new {finished, challenge=finished ? null : await Retrievals.PollTargetAsync(id,owner,context.RequestAborted)},ExportInbox.Json);
        });
        app.MapPost("/desktop/v1/retrievals/{id:guid}/target-check", async (Guid id,HttpContext context)=>
        {
            if(context.Request.ContentType?.Split(';')[0].Trim()!="application/json")
                throw new ExportRejectedException(415,"unsupported_content_type","Send application/json.");
            using var body=new MemoryStream();
            var buffer=new byte[4096]; int read;
            while((read=await context.Request.Body.ReadAsync(buffer,context.RequestAborted))!=0)
            {
                if(body.Length+read>65536) throw new ExportRejectedException(413,"target_too_large","Target report exceeds 64 KiB.");
                body.Write(buffer,0,read);
            }
            TargetReply reply;
            try {reply=JsonSerializer.Deserialize<TargetReply>(body.ToArray(),ExportInbox.Json) ?? throw new JsonException();}
            catch(JsonException){throw new ExportRejectedException(400,"invalid_target_json","Invalid target report.");}
            await Retrievals.ReplyTargetAsync(id,context.Request.Headers["X-Client-Instance"].ToString(),reply,context.RequestAborted);
            return Results.Ok();
        });
        MapImportRoutes(app);
        await app.StartAsync();
        Session = new BridgeSession(app.Urls.Single(), token, Environment.ProcessId,
            System.Diagnostics.Process.GetCurrentProcess().SessionId);
        var temporary = workspace.SessionFile + ".partial";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(Session, ExportInbox.Json));
        File.Move(temporary, workspace.SessionFile, overwrite: true);
    }

    private static async Task Error(HttpContext context, int status, string code, string message)
    {
        if (context.Response.HasStarted) return;
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new { error = code, message, details = new { } });
    }

    public async ValueTask DisposeAsync()
    {
        if (app is null) return;
        await app.StopAsync();
        await app.DisposeAsync();
        if (File.Exists(workspace.SessionFile)) File.Delete(workspace.SessionFile);
    }
}
