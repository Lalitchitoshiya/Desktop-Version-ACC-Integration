using System.IO;
using System.Text.Json;
using System.Windows;
using Connector.Desktop.Bridge;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Connector.Desktop;

public partial class MainWindow : Window
{
    private const string Page = "https://desktop.connector.local/index.html";
    private readonly LocalWorkspace workspace;
    private readonly ExportInbox inbox;
    private readonly CancellationTokenSource lifetime = new();
    private readonly AutodeskPanel autodesk;
    private readonly PreparationPanel preparation;
    private readonly RetrievalInbox retrievals;
    private readonly Dictionary<Guid, RetrievalReceipt> pendingRetrievals = [];
    private bool ready;
    private bool selecting;
    private readonly Dictionary<Guid, ExportReceipt> pendingUploads = [];

    public MainWindow(LocalWorkspace workspace, ExportInbox inbox, RetrievalInbox? retrievals = null)
    {
        InitializeComponent();
        this.workspace = workspace;
        this.inbox = inbox;
        this.retrievals = retrievals ?? new RetrievalInbox(workspace);
        this.retrievals.Received += OnRetrieval;
        autodesk = new AutodeskPanel(workspace, SendCloud, lifetime.Token, this.retrievals);
        preparation = new(new PublicationPreparation(workspace, inbox), SendCloud, lifetime.Token);
        inbox.Received += OnReceived;
        Loaded += InitializeAsync;
        Closed += (_, _) =>
        {
            ready = false;
            lifetime.Cancel();
            autodesk.Dispose();
            inbox.Received -= OnReceived;
            this.retrievals.Received -= OnRetrieval;
            Browser.Dispose();
        };
    }

    private async void InitializeAsync(object sender, RoutedEventArgs args)
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: workspace.WebViewData);
            if (lifetime.IsCancellationRequested) return;
            await Browser.EnsureCoreWebView2Async(environment);
            if (lifetime.IsCancellationRequested) return;
            var core = Browser.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping("desktop.connector.local",
                Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.DenyCors);
            core.NavigationStarting += (_, e) => { if (e.Uri != Page) e.Cancel = true; };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.WebMessageReceived += OnWebMessage;
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess) StartupStatus.Text = "The local dashboard could not load. Close the application and retry.";
            };
            core.Navigate(Page);
        }
        catch (Exception ex)
        {
            if (!lifetime.IsCancellationRequested)
                StartupStatus.Text = "Unable to load the local dashboard. Verify Microsoft Edge WebView2 Runtime is installed.\n\n" + ex.Message;
        }
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (args.Source != Page || lifetime.IsCancellationRequested) return;
        try
        {
            var message = args.TryGetWebMessageAsString();
            if (message == "ready")
            {
                ready = true;
                StartupStatus.Visibility = Visibility.Collapsed;
                foreach (var receipt in (await inbox.RecentAsync(lifetime.Token)).Reverse()) Send(receipt);
                await autodesk.InitializeAsync();
                foreach (var pending in pendingUploads.Values) SendCloud(new { type = "upload-request", receipt = pending });
                pendingUploads.Clear();
                foreach (var pending in pendingRetrievals.Values) SendCloud(new { type = "retrieval-request", receipt = pending });
                pendingRetrievals.Clear();
            }
            else if (message.StartsWith("cancel-retrieval:", StringComparison.Ordinal) &&
                     Guid.TryParse(message["cancel-retrieval:".Length..], out var retrievalId))
            {
                try
                {
                    await retrievals.CancelAsync(retrievalId, lifetime.Token);
                    autodesk.ForgetRetrieval(retrievalId);
                    SendCloud(new { type = "retrieval-cancelled", requestId = retrievalId });
                }
                catch (Exception e) when (e is IOException or ExportRejectedException or UnauthorizedAccessException)
                { SendCloud(new { type = "retrieval-error", requestId = retrievalId, message = "Could not save cancellation. Retry or close the connector; no import is enabled." }); }
            }
            else if (message.StartsWith("prepare-package:", StringComparison.Ordinal) || message.StartsWith("get-preparation:", StringComparison.Ordinal) || message == "cancel-preparation")
            {
                await preparation.HandleAsync(message);
            }
            else if (message.StartsWith("{", StringComparison.Ordinal))
            {
                await autodesk.HandleAsync(message);
            }
            else if (message == "choose-export" && !selecting)
            {
                selecting = true;
                try
                {
                    var dialog = new OpenFileDialog { Filter = "Network exports (*.csv;*.inp)|*.csv;*.inp", Multiselect = false };
                    if (dialog.ShowDialog(this) != true) return;
                    SendStatus("Inspecting export…");
                    var intent = new ExportIntent(Guid.NewGuid(), Path.GetFileNameWithoutExtension(dialog.FileName),
                        "unknown (selected file)", $"desktop-{Environment.ProcessId}", Path.GetFileName(dialog.FileName));
                    await Task.Run(async () =>
                    {
                        await using var file = File.OpenRead(dialog.FileName);
                        await inbox.ReceiveAsync(intent, file, lifetime.Token);
                    }, lifetime.Token);
                }
                finally { selecting = false; }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or ExportRejectedException or ArgumentException or UnauthorizedAccessException or FormatException or JsonException)
        { SendStatus(ex.Message); }
    }

    private void OnReceived(ExportReceipt receipt) => Dispatcher.BeginInvoke(() =>
    {
        if (lifetime.IsCancellationRequested) return;
        Send(receipt);
        if (ready) SendCloud(new { type = "upload-request", receipt });
        else pendingUploads[receipt.Intent.RequestId] = receipt;
        if (!IsLoaded) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    });

    private void OnRetrieval(RetrievalReceipt receipt) => Dispatcher.BeginInvoke(() =>
    {
        if (lifetime.IsCancellationRequested) return;
        if (ready) SendCloud(new { type = "retrieval-request", receipt });
        else pendingRetrievals[receipt.Intent.RequestId] = receipt;
        if (!IsLoaded) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    });
    private void Send(ExportReceipt receipt)
    {
        if (ready) Browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "receipt", receipt }, ExportInbox.Json));
    }
    private void SendCloud(object payload)
    {
        if (ready && !lifetime.IsCancellationRequested)
            Browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(payload, ExportInbox.Json));
    }
    private void SendStatus(string message)
    {
        if (ready) Browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "status", message }));
    }
}
