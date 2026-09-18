using System.IO;
using System.Text.Json;
using System.Windows;
using Connector.Autodesk;
using Connector.Desktop.Bridge;

namespace Connector.Desktop;

internal sealed partial class AutodeskPanel
{
    private async Task PublishPackageAsync(JsonElement command, CancellationToken ct)
    {
        await session.GetAccessTokenAsync(ct);
        if (!session.Status.CanPublish)
            throw new AutodeskException("write_authorization_required", "Select Enable publishing and complete Autodesk consent before uploading.");
        string Field(string name) => command.GetProperty(name).GetString() ?? "";
        if (!Guid.TryParse(Field("requestId"), out var requestId))
            throw new AutodeskException("invalid_package", "Select and prepare a local inspection first.");
        var preparation = new PublicationPreparation(workspace, new ExportInbox(workspace));
        var report = await preparation.LatestAsync(requestId, ct);
        if (report?.State != "Prepared") throw new AutodeskException("not_prepared", "Prepare this inspection successfully before publishing.");
        var directory = Path.Combine(workspace.Root, "packages", report.PreparationId.ToString("D"));
        var manifest = JsonSerializer.Deserialize<PackageManifest>(await File.ReadAllTextAsync(Path.Combine(directory, "manifest.json"), ct), ExportInbox.Json)
            ?? throw new AutodeskException("invalid_package", "The package manifest cannot be read.");
        if (manifest.PreparationId != report.PreparationId || manifest.RequestId != requestId
            || manifest.Source.Name is not ("source.csv" or "source.inp") || manifest.Viewable.Name != "network.ifc"
            || manifest.Source.Sha256 != report.SourceSha256 || manifest.Viewable.Sha256 != report.ViewableSha256)
            throw new AutodeskException("invalid_package", "Package identity changed. Prepare the inspection again.");
        async Task<byte[]> ReadAsync(PackageFile file)
        {
            await using var stream = new FileStream(Path.Combine(directory, file.Name), FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length != file.SizeBytes || stream.Length > AccPublisher.MaxFileBytes || stream.Length <= 0)
                throw new AutodeskException("invalid_package", "Package file size changed or exceeds 256 MiB. Prepare again.");
            var bytes = new byte[checked((int)stream.Length)];
            await stream.ReadExactlyAsync(bytes, ct);
            return bytes;
        }
        var input = new PublicationInput(manifest.PreparationId, requestId, Field("modelName").Trim(),
            await ReadAsync(manifest.Source), Path.GetExtension(manifest.Source.Name), manifest.Source.Sha256,
            await ReadAsync(manifest.Viewable), manifest.Viewable.Sha256);
        var target = new PublicationTarget(Field("hubId"), Field("projectId"), Field("folderId"));
        PublishStatus("Verifying package and ACC destination...");
        var plan = await publisher.PreviewAsync(input, target, ct);
        ct.ThrowIfCancellationRequested();
        var description = $"Publish prepared model '{input.ModelName}'?\n\nProject: {plan.ProjectName}\nFolder: {plan.FolderName}\nFolder ID: {target.FolderId}\nPackage: {input.PackageId}\n\n"
            + string.Join("\n", plan.Files.Select(f => f.Name + (f.ItemId is null ? " - create new item" : " - add version to existing item")))
            + "\n\nUsing an existing publication name adds versions to those files. Source and viewable become a complete pair only after the publication record is committed."
            + "\n\nReview the preparation warnings before proceeding. This sends data to ACC and requests viewable translation.";
        if (MessageBox.Show(Application.Current.MainWindow, description, "Confirm ACC publication",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        { PublishStatus("Publication cancelled before cloud writes."); return; }
        var progress = new Progress<string>(PublishStatus);
        try
        {
            publication = await publisher.PublishAsync(input, plan, settings.ClientId, session.Status.UserId!,
                value => ((IProgress<string>)progress).Report(value), ct);
        }
        finally
        {
            if (publisher.LastJournal is not null) { publication = publisher.LastJournal; SendPublication(); }
        }
        PublishStatus("Published. Source and viewable version IDs are recorded. Translation is not yet verified.");
        if (publication.Translation == "Not submitted")
        {
            publication = await publisher.TranslationAsync(publication, true, ct);
            SendPublication();
            PublishStatus("Published; translation submitted. Use Check translation to refresh its status.");
        }
    }
    private void SendPublication() => send(new { type = "publication-result", publication });
}
