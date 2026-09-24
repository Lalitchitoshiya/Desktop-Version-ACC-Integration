using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
namespace Connector.Desktop.Bridge;
public sealed partial class DesktopBridge
{
    private static async Task<T> ImportBody<T>(HttpContext context)
    {
        if(context.Request.ContentType?.Split(';')[0].Trim()!="application/json")
            throw new ExportRejectedException(415,"unsupported_content_type","Send application/json.");
        using var body=new MemoryStream();var buffer=new byte[4096];int n;
        while((n=await context.Request.Body.ReadAsync(buffer,context.RequestAborted))!=0)
        {
            if(body.Length+n>65536)throw new ExportRejectedException(413,"import_body_too_large","Import report exceeds 64 KiB.");
            body.Write(buffer,0,n);
        }
        try{return JsonSerializer.Deserialize<T>(body.ToArray(),ExportInbox.Json)??throw new JsonException();}
        catch(JsonException){throw new ExportRejectedException(400,"invalid_import_json","Invalid import JSON.");}
    }
    private void MapImportRoutes(WebApplication app)
    {
        string Owner(HttpContext c)=>c.Request.Headers["X-Client-Instance"].ToString();
        app.MapGet("/desktop/v1/retrievals/{id:guid}/import-job",async(Guid id,HttpContext c)=>{
            var j=await Retrievals.GetImportAsync(id,Owner(c),c.RequestAborted);
            if(j is null)return Results.Text("null","application/json");
            return Results.Json(new {j.JobId,j.DownloadId,j.PlanHash,j.SourceHash,j.SourceVersionId,j.Target,j.State,j.ExpiresAt,j.CancelRequested,j.Result},ExportInbox.Json);
        });
        app.MapGet("/desktop/v1/retrievals/{id:guid}/import-source/{jobId:guid}",async(Guid id,Guid jobId,HttpContext c)=>
            Results.Bytes(await Retrievals.ImportPayloadAsync(id,jobId,Owner(c),false,c.RequestAborted),"application/octet-stream"));
        app.MapGet("/desktop/v1/retrievals/{id:guid}/import-plan/{jobId:guid}",async(Guid id,Guid jobId,HttpContext c)=>
            Results.Bytes(await Retrievals.ImportPayloadAsync(id,jobId,Owner(c),true,c.RequestAborted),"application/json"));
        app.MapPost("/desktop/v1/retrievals/{id:guid}/import-preflight",async(Guid id,HttpContext c)=>{
            await Retrievals.SubmitImportPreflightAsync(id,Owner(c),await ImportBody<ImportPreflightReply>(c),c.RequestAborted);return Results.Ok();
        });
        app.MapPost("/desktop/v1/retrievals/{id:guid}/import-claim",async(Guid id,HttpContext c)=>{
            var claim=await Retrievals.ClaimImportAsync(id,Owner(c),await ImportBody<ImportClaimRequest>(c),c.RequestAborted);
            return Results.Json(new {claim.Execute,claim.ClaimId},ExportInbox.Json);
        });
        app.MapPost("/desktop/v1/retrievals/{id:guid}/import-result",async(Guid id,HttpContext c)=>{
            await Retrievals.SubmitImportResultAsync(id,Owner(c),await ImportBody<ImportOutcome>(c),c.RequestAborted);return Results.Ok();
        });
    }
}
