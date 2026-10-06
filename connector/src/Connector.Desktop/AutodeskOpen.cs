using System.Text.Json;
using System.IO;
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
        // Keep full diagnostics on disk; do not flood the model picker with empty fields.
        current=await retrievals.GetForDesktopAsync(id,ct);
        var reportFolder=Path.Combine(workspace.Root,"downloads",id.ToString("D"),current.Download!.DownloadId.ToString("D"));
        await File.WriteAllTextAsync(Path.Combine(reportFolder,"preflight.json"),
            JsonSerializer.Serialize(new {requestId=id,plan},ExportInbox.Json),ct);
        send(new {type="retrieval-preflight",requestId=id,operationId=command.GetProperty("operationId").GetString(),
            plan=new {plan.State,plan.Counts,plan.Blockers,plan.Exclusions,plan.UnitsPolicy}});
        if(plan.Blockers.Any(x=>x.Code!="units_crs_unverified"))
        {
            PublishStatus("Cannot open this source. Review the issue shown below. No target rows were changed.");
            return;
        }
        var sourceContext=ModelContext.Read(bytes);
        var liveTarget=await retrievals.CheckTargetAsync(id,current.Selection!,current.Download!,ct);
        if(sourceContext?.Conflicts(liveTarget.Context)==true)
            throw new Connector.Autodesk.AutodeskException("context_mismatch","Source and target model settings differ. Verify their units, coordinate reference and elevation datum; no conversion or import was performed.");
        var binding=ModelContextStore.Binding(current.Download!.Sha256,liveTarget.Identity!,sourceContext,liveTarget.Context,user,settings.ClientId);
        var store=new ModelContextStore(workspace.Root);
        bool Flag(string key)=>command.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.True;
        if(Flag("forgetContext"))store.Forget(binding);
        // Discard stale UI evidence on version/target changes. Native metadata is checked first.
        ModelContextConfirmation? confirmation=null;
        // WS Pro export into a WS Pro target: values are native and coordinates are copied
        // unchanged into an empty network, so no user confirmation is needed. Known
        // conflicts were rejected above; other sources still ask.
        var bothNative=sourceContext?.UnitMode=="wspro-native" && liveTarget.Context?.UnitMode=="wspro-native";
        if(bothNative && sourceContext?.Matches(liveTarget.Context)!=true) {
            confirmation=new(binding,"Automatic: WS Pro native units in source and target; values copied unchanged.",
                "Automatic: coordinates and elevations copied unchanged into an empty WS Pro target; no projection assigned.",DateTimeOffset.UtcNow);
        } else if(sourceContext?.Matches(liveTarget.Context)==true) {
            fields["automaticContext"]=JsonSerializer.SerializeToElement(sourceContext,ExportInbox.Json);
            confirmation=new(binding,"WS Pro native values; export and target profiles match.",sourceContext.CoordinateSystem+"; datum "+sourceContext.ElevationDatum,DateTimeOffset.UtcNow);
        } else {
            confirmation=await store.ReadAsync(binding,ct);
            if(confirmation is null && Flag("confirmedEvidence") && command.TryGetProperty("contextBinding",out var supplied) && supplied.GetString()==binding) {
                var units=command.TryGetProperty("unitsEvidence",out var u)?u.GetString():null;
                var crs=command.TryGetProperty("crsEvidence",out var c)?c.GetString():null;
                if(sourceContext?.UnitMode=="wspro-native" && liveTarget.Context?.UnitMode=="wspro-native") {
                    units=string.IsNullOrWhiteSpace(units)?"User confirmed native WS Pro units match, including elevations and pipe diameters.":units;
                    crs=string.IsNullOrWhiteSpace(crs)?"User confirmed source and target share the same coordinate grid, origin, scale and elevation reference. Values remain unchanged.":crs;
                }
                if(!string.IsNullOrWhiteSpace(units)&&!string.IsNullOrWhiteSpace(crs)) {
                    confirmation=new(binding,units,crs,DateTimeOffset.UtcNow);
                    if(Flag("rememberContext"))await store.SaveAsync(confirmation,ct);
                }
            }
        }
        if(confirmation is null) {
            send(new {type="retrieval-context-needed",requestId=id,contextBinding=binding,modelName=current.Download.ModelName,
                targetName=current.Intent.NetworkName,simple=sourceContext?.UnitMode=="wspro-native"&&liveTarget.Context?.UnitMode=="wspro-native"});
            PublishStatus("Confirm once that this source and empty target use matching units and coordinates, then click Open in WS Pro. No settings will be assigned or converted.");
            return;
        }
        fields["confirmedEvidence"]=JsonSerializer.SerializeToElement(true);
        fields["unitsEvidence"]=JsonSerializer.SerializeToElement(confirmation.UnitsEvidence);
        fields["crsEvidence"]=JsonSerializer.SerializeToElement(confirmation.CrsEvidence);
        fields["contextBinding"]=JsonSerializer.SerializeToElement(binding);
        if(!bothNative)
            send(new {type="retrieval-context-ready",requestId=id,message="Model settings confirmed for this source and target. Use Verify settings again if the actual WS Pro settings have changed."});
        current=await retrievals.GetForDesktopAsync(id,ct);
        await HandleImportAsync(WithAction("retrieval-prepare-import"),id,current,user,ct);
        var job=await retrievals.GetImportAsync(id,null,ct);
        if(job?.State!="Ready")return;
        fields["jobId"]=JsonSerializer.SerializeToElement(job.JobId.ToString());
        await HandleImportAsync(WithAction("retrieval-import"),id,current,user,ct);
    }
}
