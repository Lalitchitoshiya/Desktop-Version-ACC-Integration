using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Connector.Autodesk;

// The callback listener is temporary and separate from the authenticated Ruby bridge.
public sealed class BrowserAuthorization(Func<Uri, Task>? launch = null)
{
    public async Task<(string Code, string Verifier)> AuthorizeAsync(
        AutodeskSettings settings, CancellationToken ct, TimeSpan? timeout = null)
    {
        var redirect = settings.Validate();
        var pkce = PkceChallenge.Create();
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutSource.CancelAfter(timeout ?? TimeSpan.FromMinutes(3));
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            if (redirect.Host == "localhost") options.ListenLocalhost(redirect.Port);
            else options.Listen(IPAddress.Loopback, redirect.Port);
            options.Limits.MaxRequestBodySize = 0;
        });
        await using var callback = builder.Build();
        callback.Run(async context =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'none'";
            if (context.Request.Method != "GET" || context.Request.Host.Host != redirect.Host
                || context.Request.Host.Port != redirect.Port || context.Request.Path != redirect.AbsolutePath)
            { context.Response.StatusCode = 404; return; }
            var states = context.Request.Query["state"];
            if (states.Count != 1 || !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(states.ToString()), Encoding.UTF8.GetBytes(pkce.State)))
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsync("Invalid sign-in response. Return to the connector.");
                return;
            }
            var codes = context.Request.Query["code"];
            if (context.Request.Query.ContainsKey("error"))
            {
                completion.TrySetException(new AutodeskException("authorization_denied", "Autodesk authorization was declined. Connect again when ready."));
                await context.Response.WriteAsync("Authorization was not completed. Return to the connector.");
            }
            else if (codes.Count != 1 || string.IsNullOrWhiteSpace(codes.ToString()) || codes.ToString().Length > 4096)
            { context.Response.StatusCode = 400; await context.Response.WriteAsync("Missing sign-in code."); }
            else if (!completion.TrySetResult(codes.ToString()))
            { context.Response.StatusCode = 409; await context.Response.WriteAsync("This sign-in response has already been handled."); }
            else
                await context.Response.WriteAsync("Sign-in response received. Return to the connector to check connection status.");
        });
        try
        {
            try { await callback.StartAsync(timeoutSource.Token); }
            catch (IOException)
            { throw new AutodeskException("callback_unavailable", "The registered callback port is unavailable. Close conflicting applications or register another callback port."); }
            var uri = pkce.AuthorizeUri(settings);
            if (launch is not null) await launch(uri);
            else Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            var code = await completion.Task.WaitAsync(timeoutSource.Token);
            return (code, pkce.Verifier);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new AutodeskException("authorization_timeout", "Sign-in timed out. Select Connect Autodesk to try again."); }
        finally { await callback.StopAsync(CancellationToken.None); }
    }
}
