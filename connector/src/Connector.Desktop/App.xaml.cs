using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using Connector.Desktop.Bridge;

namespace Connector.Desktop;

public partial class App : Application
{
    private Mutex? owner;
    private bool ownsMutex;
    private DesktopBridge? bridge;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var sid = WindowsIdentity.GetCurrent().User!.Value;
            owner = new Mutex(true, $"Local\\CCTech.AccWaterConnectorDesktop.{sid}", out ownsMutex);
            var workspace = new LocalWorkspace();
            if (!ownsMutex)
            {
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    try
                    {
                        var session = JsonSerializer.Deserialize<BridgeSession>(await File.ReadAllTextAsync(workspace.SessionFile), ExportInbox.Json)!;
                        var uri = new Uri(session.Url);
                        if (uri.Scheme != "http" || uri.Host != "127.0.0.1") throw new InvalidDataException("Invalid local bridge address.");
                        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
                        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
                        using var response = await client.PostAsync(new Uri(uri, "/desktop/v1/activate"), null);
                        response.EnsureSuccessStatusCode();
                        Shutdown();
                        return;
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or TaskCanceledException)
                    { await Task.Delay(250); }
                }
                throw new InvalidOperationException("The desktop connector is already starting or running. Open its existing window and retry.");
            }
            var inbox = new ExportInbox(workspace);
            bridge = new DesktopBridge(workspace, inbox);
            var window = new MainWindow(workspace, inbox, bridge.Retrievals);
            MainWindow = window;
            bridge.ActivateRequested += () => Dispatcher.BeginInvoke(() =>
            {
                window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            });
            await bridge.StartAsync();
            window.Closed += async (_, _) =>
            {
                try { await bridge.DisposeAsync(); }
                finally { bridge = null; Shutdown(); }
            };
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Desktop connector could not start", MessageBoxButton.OK, MessageBoxImage.Error);
            if (bridge is not null) await bridge.DisposeAsync();
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ownsMutex) owner?.ReleaseMutex();
        owner?.Dispose();
        base.OnExit(e);
    }
}
