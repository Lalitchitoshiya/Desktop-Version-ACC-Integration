using System.Text.Json;
using Connector.Desktop.Bridge;
namespace Connector.Desktop;
internal sealed partial class AutodeskPanel
{
    private async Task OpenSelectedAsync(JsonElement command,Guid id,string user,CancellationToken ct)
    {
        var fields=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(command.GetRawText())!;
        JsonElement WithAction(string action)
        {
            fields["action"]=JsonSerializer.SerializeToElement(action);
            return JsonSerializer.SerializeToElement(fields);
        }
        var desired=command.GetProperty("versionId").GetString();
        var current=await retrievals.GetForDesktopAsync(id,ct);
        if(current.Selection is null||current.Selection.VersionId!=desired||current.Selection.UserId!=user||current.Selection.ClientId!=settings.ClientId)
            await HandleRetrievalAsync(WithAction("retrieval-select"),ct);
        current=await retrievals.GetForDesktopAsync(id,ct);
        if(current.Download is null)await HandleRetrievalAsync(WithAction("retrieval-download"),ct);
        var bytes=await retrievals.VerifiedSourceAsync(id,ct);
        ImportPlan plan;
        try {plan=await Task.Run(()=>TypedCsvPreflight.Build(bytes),ct);}
        catch(Exception e) when(e is System.IO.InvalidDataException or System.Text.DecoderFallbackException)
        {throw new Connector.Autodesk.AutodeskException("invalid_source","Cannot open source: "+e.Message);}
        send(new {type="retrieval-preflight",requestId=id,operationId=command.GetProperty("operationId").GetString(),
            plan=new {plan.State,plan.Counts,plan.Blockers,plan.Exclusions,plan.UnitsPolicy}});
        if(plan.Blockers.Any(x=>x.Code!="units_crs_unverified"))
        {
            PublishStatus("Cannot open this source. Review the blocking data issues in Details. No target rows were changed.");
            return;
        }
        if(!command.TryGetProperty("confirmedEvidence",out var evidence)||evidence.ValueKind!=JsonValueKind.True||
            !command.TryGetProperty("unitsEvidence",out var units)||string.IsNullOrWhiteSpace(units.GetString())||
            !command.TryGetProperty("crsEvidence",out var crs)||string.IsNullOrWhiteSpace(crs.GetString()))
        {
            send(new {type="retrieval-context-needed",requestId=id});
            PublishStatus("Source downloaded and checked. Confirm source/target units and coordinates below, then click Open in WS Pro again.");
            return;
        }
        current=await retrievals.GetForDesktopAsync(id,ct);
        await HandleImportAsync(WithAction("retrieval-prepare-import"),id,current,user,ct);
        var job=await retrievals.GetImportAsync(id,null,ct);
        if(job?.State!="Ready")return;
        fields["jobId"]=JsonSerializer.SerializeToElement(job.JobId.ToString());
        await HandleImportAsync(WithAction("retrieval-import"),id,current,user,ct);
    }
}
