using System.IO;
using System.Net.Http;
using System.Text.Json;
using Connector.Autodesk;
using Connector.Desktop.Bridge;

namespace Connector.Desktop;

// Only the trusted packaged UI can send commands here. No tokens go to WebView2
// or the Ruby HTTP bridge. Publication requires scoped consent and native confirmation.
internal sealed partial class AutodeskPanel : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };
    private readonly LocalWorkspace workspace;
    private readonly RetrievalInbox retrievals;
    private readonly HttpClient uploadHttp = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(10) };
    private readonly AccPublisher publisher;
    private PublicationJournal? publication;
    private readonly AutodeskSettingsStore settingsStore;
    private readonly string statusPath;
    private readonly AutodeskSession session;
    private readonly AccDiscovery discovery;
    private readonly Action<object> send;
    private readonly CancellationToken lifetime;
    private AutodeskSettings settings = AutodeskSettings.Empty;
    private CancellationTokenSource? active;
    private int busy;

    public AutodeskPanel(LocalWorkspace workspace, Action<object> send, CancellationToken lifetime, RetrievalInbox retrievals)
    {
        this.workspace = workspace;
        this.retrievals = retrievals;
        this.send = send;
        this.lifetime = lifetime;
        settingsStore = new(workspace.Root);
        statusPath = Path.Combine(workspace.Root, "autodesk-status.txt");
        session = new(http, new WindowsCredentialStore(workspace.Root), new BrowserAuthorization());
        discovery = new(http, session);
        publisher = new(http, uploadHttp, session, Path.Combine(workspace.Root, "publications"));
    }
    public async Task InitializeAsync()
    {
        try
        {
            settings = await settingsStore.LoadAsync(lifetime);
            await session.RestoreAsync(settings, lifetime);
            PublishStatus();
        }
        catch (Exception e) when (e is AutodeskException or IOException or UnauthorizedAccessException)
        { PublishStatus(e is AutodeskException ? e.Message : "Could not read local account settings."); }
    }
    private void PublishStatus(string? message = null)
    {
        var statusMessage = message ?? session.Status.Message;
        // Only application-authored status text; no tokens, callback URLs or API bodies.
        try { File.WriteAllText(statusPath, $"{DateTimeOffset.UtcNow:O} {statusMessage}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        send(new { type = "autodesk-status", settings, account = session.Status, busy = busy != 0,
            message = statusMessage });
    }

    public async Task HandleAsync(string message)
    {
        using var json = JsonDocument.Parse(message);
        var command = json.RootElement;
        var action = command.GetProperty("action").GetString();
        if (action == "cancel")
        {
            active?.Cancel();
            return;
        }
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        active = operation;
        PublishStatus("Working…");
        try
        {
            string Field(string name) => command.GetProperty(name).GetString() ?? "";
            if (action?.StartsWith("retrieval-", StringComparison.Ordinal) == true)
                await HandleRetrievalAsync(command, operation.Token);
            else switch (action)
            {
                case "save-settings":
                    var updated = new AutodeskSettings(Field("clientId").Trim(), Field("redirectUri").Trim());
                    updated.Validate();
                    if (settings != updated) await session.DisconnectAsync(operation.Token);
                    await settingsStore.SaveAsync(updated, operation.Token);
                    settings = updated;
                    foreach(var requestId in retrievalPickers.Keys)await retrievals.CancelImportAsync(requestId,operation.Token);
                    retrievalPickers.Clear();
                    send(new { type = "autodesk-clear" });
                    PublishStatus("Settings saved. Connect Autodesk to validate access.");
                    break;
                case "connect-publish":
                    settings = settings with { EnablePublishing = true };
                    await settingsStore.SaveAsync(settings, operation.Token);
                    goto case "connect";
                case "connect":
                    foreach(var requestId in retrievalPickers.Keys)await retrievals.CancelImportAsync(requestId,operation.Token);
                    retrievalPickers.Clear();
                    send(new { type = "autodesk-clear" });
                    await session.ConnectAsync(settings, operation.Token, PublishStatus);
                    PublishStatus("Connected. Select Load ACC accounts to test project access.");
                    break;
                case "publish":
                    await PublishPackageAsync(command, operation.Token);
                    break;
                case "translation":
                    if (publication is null || publication.UserId != session.Status.UserId) throw new AutodeskException("no_publication", "Publish or resume the selected package to load its result first.");
                    publication = await publisher.TranslationAsync(publication, false, operation.Token);
                    SendPublication();
                    PublishStatus("Translation status: " + publication.Translation + ". Verify geometry and properties in ACC before review.");
                    break;
                case "disconnect":
                    await session.DisconnectAsync(operation.Token);
                    foreach(var requestId in retrievalPickers.Keys)await retrievals.CancelImportAsync(requestId,operation.Token);
                    retrievalPickers.Clear();
                    send(new { type = "autodesk-clear" });
                    PublishStatus("Disconnected locally. This does not sign you out of Autodesk in your browser.");
                    break;
                case "hubs":
                    send(new { type = "autodesk-list", kind = "hubs", listing = await discovery.HubsAsync(operation.Token) });
                    PublishStatus("ACC accounts loaded. Read access does not establish upload permission.");
                    break;
                case "projects":
                    send(new { type = "autodesk-list", kind = "projects", listing = await discovery.ProjectsAsync(Field("hubId"), operation.Token) });
                    PublishStatus("Projects loaded.");
                    break;
                case "folders":
                    send(new { type = "autodesk-list", kind = "folders",
                        listing = await discovery.TopFoldersAsync(Field("hubId"), Field("projectId"), operation.Token) });
                    PublishStatus("Project folders loaded.");
                    break;
                case "contents":
                    send(new { type = "autodesk-list", kind = "contents", folderId = Field("folderId"),
                        listing = await discovery.ContentsAsync(Field("projectId"), Field("folderId"), operation.Token) });
                    PublishStatus("Folder contents loaded. Prepare an inspection and confirm this destination before publishing.");
                    break;
                default:
                    throw new AutodeskException("unknown_action", "Unsupported account action.");
            }
        }
        catch (OperationCanceledException)
        { PublishStatus(lifetime.IsCancellationRequested ? "Closing…" : action?.StartsWith("retrieval-", StringComparison.Ordinal) == true ? "Retrieval cancelled or timed out. Nothing was imported. Retry the selected version." : "Operation cancelled or timed out. Check the publication result; committed cloud versions are retained. Publish / Resume rechecks the journal before continuing."); }
        catch (ExportRejectedException e) { PublishStatus(e.Message); }
        catch (AutodeskException e) { PublishStatus(e.Message); }
        catch (HttpRequestException) { PublishStatus("Could not reach Autodesk. Check internet/proxy settings, then retry."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { PublishStatus("Local account storage could not be updated. Check access and disk space."); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { PublishStatus("An unexpected account or API response was received. Reconnect or refresh before continuing."); }
        catch (System.ComponentModel.Win32Exception)
        { PublishStatus("Could not open the system browser. Check the default browser configuration."); }
        finally
        {
            active = null;
            Interlocked.Exchange(ref busy, 0);
            send(new { type = "autodesk-idle", account = session.Status });
        }
    }
    public void Dispose()
    {
        active?.Cancel();
        http.Dispose();
        uploadHttp.Dispose();
    }
}
