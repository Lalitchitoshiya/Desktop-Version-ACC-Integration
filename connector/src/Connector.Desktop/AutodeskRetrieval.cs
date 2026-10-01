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
                PublishStatus("Choose a version, then Open in WS Pro.");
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
                PublishStatus("Publication version selected. Downloading its exact source package...");
                return;
            default: throw new AutodeskException("unknown_action", "Unknown retrieval selection action.");
        }
        send(new { type = "retrieval-list", requestId = id, operationId = Field("operationId"),
            kind = action["retrieval-".Length..], listing });
        PublishStatus(listing.Warnings.Count == 0 ? "ACC listing loaded. Select an entry to continue." : action == "retrieval-hubs" ? "ACC accounts loaded with access warnings. You can select a returned account; other accounts or regions may be unavailable." : "ACC listing contains access warnings. Resolve them before selection.");
    }
}
