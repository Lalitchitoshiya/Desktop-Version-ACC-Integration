using System.IO;
using System.Net.Http;
using System.Text.Json;
using Connector.Autodesk;
using Connector.Desktop.Bridge;

namespace Connector.Desktop;

internal sealed partial class AutodeskPanel
{
    private readonly Dictionary<Guid, (string Account, string Client, AccPublicationPicker Picker)> retrievalPickers = [];
    public void ForgetRetrieval(Guid requestId) => retrievalPickers.Remove(requestId);

    private async Task HandleRetrievalAsync(JsonElement command, CancellationToken ct)
    {
        string Field(string key) => command.GetProperty(key).GetString() ?? "";
        if (!Guid.TryParse(Field("requestId"), out var id))
            throw new AutodeskException("invalid_request", "Select an active retrieval request.");
        var receipt = await retrievals.GetForDesktopAsync(id, ct);
        await session.GetAccessTokenAsync(ct);
        var user = session.Status.UserId ?? throw new AutodeskException("sign_in_required", "Connect Autodesk first.");
        var action = Field("action");
        if (action == "retrieval-hubs" || !retrievalPickers.TryGetValue(id, out var context) ||
            context.Account != user || context.Client != settings.ClientId)
        {
            if (action != "retrieval-hubs")
                throw new AutodeskException("stale_selection", "Account or browsing context changed. Load ACC accounts again.");
            retrievalPickers[id] = (user, settings.ClientId, new AccPublicationPicker(discovery));
        }
        var picker = retrievalPickers[id].Picker;
        if(action=="retrieval-open")
        {
            await OpenSelectedAsync(command,id,user,ct);
            return;
        }
        if(action is "retrieval-prepare-import" or "retrieval-import")
        {
            await HandleImportAsync(command,id,receipt,user,ct);
            return;
        }
        if(action == "retrieval-preflight")
        {
            var source=receipt.Download; var selection=receipt.Selection;
            if(source is null || selection is null || selection.UserId!=user || selection.ClientId!=settings.ClientId)
                throw new AutodeskException("stale_selection","Download the source with this Autodesk account first.");
            var folder=Path.Combine(workspace.Root,"downloads",id.ToString("D"),source.DownloadId.ToString("D"));
            var path=Path.Combine(folder,"source.csv");
            if(new FileInfo(path).Length!=source.Bytes || source.Bytes>AccSourceDownload.MaxSourceBytes)
                throw new AutodeskException("source_changed","Local source size changed. Download again.");
            var bytes=await File.ReadAllBytesAsync(path,ct);
            if(!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).Equals(source.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new AutodeskException("source_changed","Local source checksum changed. Download again.");
            PublishStatus("Checking CSV structure, typed fields, identities, references and unsupported data...");
            ImportPlan plan;
            try {plan=await Task.Run(()=>TypedCsvPreflight.Build(bytes),ct);}
            catch(Exception e) when(e is InvalidDataException or System.Text.DecoderFallbackException)
            {throw new AutodeskException("invalid_import_source","Preflight rejected the CSV structure/encoding: "+e.Message);}
            ct.ThrowIfCancellationRequested();
            var report=JsonSerializer.Serialize(new { requestId=id, source.DownloadId,selection,plan },ExportInbox.Json);
            await File.WriteAllTextAsync(Path.Combine(folder,"preflight.json.partial"),report,ct);
            File.Move(Path.Combine(folder,"preflight.json.partial"),Path.Combine(folder,"preflight.json"),true);
            send(new {type="retrieval-preflight",requestId=id,operationId=Field("operationId"),
                plan=new {plan.State,plan.PlanSha256,plan.Counts,plan.Blockers,plan.Exclusions,plan.UnitsPolicy,importEnabled=false}});
            PublishStatus("Engineering preflight: "+plan.State+". Resolve blockers, then provide units/CRS evidence and prepare the typed import.");
            return;
        }
        if(action == "retrieval-check-target")
        {
            var selected=receipt.Selection;
            var source=receipt.Download;
            if(selected is null || source is null || selected.UserId!=user || selected.ClientId!=settings.ClientId)
                throw new AutodeskException("stale_selection","Download the source with the current Autodesk account first.");
            async Task VerifySource()
            {
                var path=Path.Combine(workspace.Root,"downloads",id.ToString("D"),source.DownloadId.ToString("D"),"source.csv");
                await using var file=File.OpenRead(path);
                if(file.Length!=source.Bytes || !Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file,ct)).Equals(source.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new AutodeskException("source_changed","The local source changed. Download and validate it again.");
            }
            await VerifySource();
            PublishStatus("Waiting for WS Pro to check the active database/network and every target table...");
            var snapshot=await retrievals.CheckTargetAsync(id,selected,source,ct);
            var target=snapshot.Identity!;
            var answer=System.Windows.MessageBox.Show(
                $"Source: {source.ModelName}\nSource version: {source.SourceVersionId}\nSHA-256: {source.Sha256}\n\nTarget: {receipt.Intent.NetworkName}\nDatabase: {target.DatabaseGuid}\nNetwork: {target.NetworkType} / {target.NetworkId}\nChecked tables: {snapshot.Tables.Length}; all empty.\n\nConfirm this target for the selected source? WS Pro will recheck it immediately. This acknowledges the target only. Engineering preflight and separate import approval are still required. No rows will be written.",
                "Confirm empty WS Pro target",System.Windows.MessageBoxButton.YesNo,System.Windows.MessageBoxImage.Question,System.Windows.MessageBoxResult.No);
            if(answer!=System.Windows.MessageBoxResult.Yes) { PublishStatus("Target confirmation declined. Nothing was imported."); return; }
            ct.ThrowIfCancellationRequested();
            PublishStatus("Rechecking target identity and emptiness after confirmation...");
            var rechecked=await retrievals.CheckTargetAsync(id,selected,source,ct);
            await VerifySource();
            await retrievals.AcknowledgeTargetAsync(id,selected,source,rechecked,ct);
            send(new {type="retrieval-target-reviewed",requestId=id,operationId=Field("operationId"),
                identity=rechecked.Identity,tableCount=rechecked.Tables.Length});
            PublishStatus("Empty target rechecked and acknowledged. No import is enabled; engineering preflight and final import confirmation are still required.");
            return;
        }
        if (action == "retrieval-download")
        {
            var selection = receipt.Selection;
            if(selection is null || selection.UserId != user || selection.ClientId != settings.ClientId)
                throw new AutodeskException("stale_selection","Select a version with the current Autodesk account first.");
            await retrievals.SetSelectionAsync(id,selection,ct);
            var choice = await picker.ConfirmAsync(selection.VersionId,ct);
            if(choice.ItemId != selection.ItemId || choice.ProjectId != selection.ProjectId || choice.FolderId != selection.FolderId)
                throw new AutodeskException("stale_selection","Selection changed. Select the version again.");
            using var transport = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false }) { Timeout=TimeSpan.FromMinutes(5) };
            var downloader = new AccSourceDownload(http,transport,session,Path.Combine(workspace.Root,"downloads"));
            var result = await downloader.RunAsync(new(id,settings.ClientId,user,choice),PublishStatus,ct);
            await retrievals.SetDownloadedAsync(id,selection,new(result.DownloadId,result.PackageId,result.ModelName,
                result.SourceItemId,result.SourceVersionId,result.Sha256,result.Bytes),ct);
            send(new { type="retrieval-downloaded", requestId=id, operationId=Field("operationId"), result });
            PublishStatus("Source downloaded and checksum verified. Engineering preflight and target checks are still required; nothing was imported.");
            return;
        }
        // Parent changes or failed refreshes cannot leave a saved selection import-ready.
        await retrievals.SetSelectionAsync(id, null, ct);
        CloudListing listing;
        switch (action)
        {
            case "retrieval-clear":
                send(new { type = "retrieval-cleared", requestId = id, operationId = Field("operationId") });
                PublishStatus("Selection cleared. Choose a version and use selected version to save it.");
                return;
            case "retrieval-hubs": listing = await picker.LoadHubsAsync(ct); break;
            case "retrieval-projects": listing = await picker.SelectHubAsync(Field("hubId"), ct); break;
            case "retrieval-folders": listing = await picker.SelectProjectAsync(Field("projectId"), ct); break;
            case "retrieval-contents": listing = await picker.OpenFolderAsync(Field("folderId"), ct); break;
            case "retrieval-versions": listing = await picker.SelectPublicationAsync(Field("itemId"), ct); break;
            case "retrieval-select":
                var selected = await picker.ConfirmAsync(Field("versionId"), ct);
                var selection = new RetrievalSelection(settings.ClientId, user, selected.HubId, selected.ProjectId,
                    selected.FolderId, selected.ItemId, selected.VersionId, selected.ItemName,
                    selected.VersionNumber, selected.CreatedAt);
                await retrievals.SetSelectionAsync(id, selection, ct);
                send(new { type = "retrieval-selected", requestId = id, operationId = Field("operationId"), selection });
                PublishStatus("Publication version selected. Click Download and validate source to retrieve this exact package.");
                return;
            default: throw new AutodeskException("unknown_action", "Unknown retrieval selection action.");
        }
        send(new { type = "retrieval-list", requestId = id, operationId = Field("operationId"),
            kind = action["retrieval-".Length..], listing });
        PublishStatus(listing.Warnings.Count == 0 ? "ACC listing loaded. Select an entry to continue." : action == "retrieval-hubs" ? "ACC accounts loaded with access warnings. You can select a returned account; other accounts or regions may be unavailable." : "ACC listing contains access warnings. Resolve them before selection.");
    }
}
