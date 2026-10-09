using System.Text.Json;
using System.Windows;
using Connector.Autodesk;
using Connector.Desktop.Bridge;
namespace Connector.Desktop;
internal sealed partial class AutodeskPanel
{
    private async Task HandleImportAsync(JsonElement command, Guid id, RetrievalReceipt receipt, string user, CancellationToken ct)
    {
        string Field(string name)=>command.GetProperty(name).GetString()??"";
        void VerifyAutomaticContext(TargetSnapshot target) {
            if(command.TryGetProperty("automaticContext",out var element)) {
                var sourceContext=element.Deserialize<ModelContext>(ExportInbox.Json);
                if(sourceContext is null || !sourceContext.Matches(target.Context))
                    throw new AutodeskException("context_changed","Model settings changed or are unavailable. Reopen the request before importing.");
            }
        }
        async Task VerifyContextBinding(TargetSnapshot target) {
            VerifyAutomaticContext(target);
            if(command.TryGetProperty("contextBinding",out var binding)) {
                var data=await retrievals.VerifiedSourceAsync(id,ct);
                var actual=ModelContextStore.Binding(receipt.Download!.Sha256,target.Identity!,ModelContext.Read(data),target.Context,user,settings.ClientId);
                if(binding.GetString()!=actual)throw new AutodeskException("context_changed","Source or target settings changed. Verify model settings again before importing.");
            }
        }
        var selection=receipt.Selection;
        var source=receipt.Download;
        if(selection is null||source is null||selection.UserId!=user||selection.ClientId!=settings.ClientId)
            throw new AutodeskException("stale_selection","Download a source with this Autodesk account first.");
        void Report(ImportJob job)=>send(new {type="retrieval-import-state",requestId=id,operationId=Field("operationId"),
            jobId=job.JobId,state=job.State,job.ExpiresAt,job.Blockers,job.Result});
        async Task<ImportJob> WaitFor(Func<string,bool> done,TimeSpan timeout)
        {
            var end=DateTimeOffset.UtcNow+timeout;
            while(DateTimeOffset.UtcNow<end)
            {
                ct.ThrowIfCancellationRequested();
                var job=await retrievals.GetImportAsync(id,null,ct)??throw new InvalidOperationException("Import job missing.");
                if(done(job.State))return job;
                await Task.Delay(400,ct);
            }
            throw new TimeoutException();
        }
        try
        {
            if(Field("action")=="retrieval-prepare-import")
            {
                if(!command.TryGetProperty("confirmedEvidence",out var confirmed)||confirmed.ValueKind!=JsonValueKind.True)
                    throw new AutodeskException("units_required","Confirm native units and matching source/target coordinate systems.");
                var units=Field("unitsEvidence").Trim();var crs=Field("crsEvidence").Trim();
                if(string.IsNullOrWhiteSpace(units)||string.IsNullOrWhiteSpace(crs))
                    throw new AutodeskException("units_required","Describe the native units and matching coordinate reference systems.");
                PublishStatus("Checking the current WS Pro target...");
                var snapshot=await retrievals.CheckTargetAsync(id,selection,source,ct);
                await VerifyContextBinding(snapshot);
                var job=await retrievals.PrepareImportAsync(id,user,settings.ClientId,units,crs,snapshot,ct);
                PublishStatus("Waiting for Ruby to match CSV names against installed table fields and types and the empty target. No rows are being written.");
                job=await WaitFor(s=>s!="Preflighting",TimeSpan.FromSeconds(75));
                Report(job);
                PublishStatus(job.State=="Ready"?"Source and target checks passed. Importing...":"Import preparation: "+job.State+". "+string.Join(" ",job.Blockers??[]));
                return;
            }
            if(!Guid.TryParse(Field("jobId"),out var jobId))throw new AutodeskException("invalid_job","Click Open in WS Pro to check again.");
            var ready=await retrievals.GetImportAsync(id,null,ct);
            if(ready is null||ready.JobId!=jobId||ready.State!="Ready")
                throw new AutodeskException("not_ready","Import is not ready. Click Open in WS Pro to check again.");
            _=await retrievals.VerifiedSourceAsync(id,ct);
            var target=await retrievals.CheckTargetAsync(id,selection,source,ct);
            await VerifyContextBinding(target);
            // Clicking Open in WS Pro is the user's confirmation; the target is re-checked
            // live (identity, emptiness, settings) immediately before and after this point.
            target=await retrievals.CheckTargetAsync(id,selection,source,ct);
            await VerifyContextBinding(target);
            await retrievals.ConfirmImportAsync(id,jobId,user,settings.ClientId,target,ct);
            PublishStatus("Ruby is qualifying rollback and importing the typed rows. Keep WS Pro and the connector open.");
            var outcome=await WaitFor(s=>s is not ("Confirmed" or "Claimed"),TimeSpan.FromMinutes(10));
            Report(outcome);
            PublishStatus(outcome.State=="Committed" ? "✓ Imported" :
                "WS Pro import: "+outcome.State+". "+(outcome.Result?.Message??"No commit was confirmed."));
        }
        catch(Exception e) when(e is OperationCanceledException or TimeoutException)
        {
            await retrievals.CancelImportAsync(id,CancellationToken.None);
            var job=await retrievals.GetImportAsync(id,null,CancellationToken.None);
            // Give Ruby a bounded opportunity to report verified rollback after cancellation.
            var until=DateTimeOffset.UtcNow.AddSeconds(15);
            while(job?.State=="Claimed" && DateTimeOffset.UtcNow<until && !lifetime.IsCancellationRequested)
            {
                await Task.Delay(400);
                job=await retrievals.GetImportAsync(id,null,CancellationToken.None);
            }
            if(job?.State=="Claimed")
            {
                await retrievals.MarkImportUnknownAsync(id,CancellationToken.None);
                job=await retrievals.GetImportAsync(id,null,CancellationToken.None);
            }
            if(job is not null)Report(job);
            PublishStatus(job?.Result is not null ? "WS Pro import: "+job.State+". "+job.Result.Message : job?.ClaimId is not null
                ?"Stop requested or wait expired after import claim. Check the durable import result and WS Pro target; do not repeat the import until resolved."
                :"Import preparation/confirmation cancelled or timed out. No import claim was issued.");
        }
    }
}
