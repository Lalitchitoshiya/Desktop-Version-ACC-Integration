using System.IO;
using System.Text;
using System.Windows;
using Connector.Desktop;
using Connector.Desktop.Bridge;
using Microsoft.Web.WebView2.Wpf;

internal static class DesktopUiChecks
{
    public static int Run(string root)
    {
        int exitCode = 1;
        var thread = new Thread(() =>
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            application.Startup += async (_, _) =>
            {
                // Publish only non-secret evidence outside the restricted local store.
                var evidence = Path.Combine(Path.GetFullPath(root), "ui-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(evidence);
                MainWindow? window = null;
                try
                {
                    var workspace = new LocalWorkspace(Path.Combine(evidence, "private"));
                    var inbox = new ExportInbox(workspace);
                    var retrievals = new RetrievalInbox(workspace);
                    const string csv = "## table=wn_node\ntable,node_id,x,y\nwn_node,N1,0,0\nwn_node,N2,10,20\n## table=wn_pipe\ntable,us_node_id,ds_node_id,length,diameter\nwn_pipe,N1,N2,22,100\n";
                    using (var historical = new MemoryStream(Encoding.UTF8.GetBytes(csv)))
                        await inbox.ReceiveAsync(new ExportIntent(Guid.NewGuid(), "History fixture", "fixture", "ui-test", "network.csv"), historical, default);
                    window = new MainWindow(workspace, inbox, retrievals);
                    application.MainWindow = window;
                    window.Show();
                    var browser = (WebView2)window.FindName("Browser");
                    async Task WaitFor(Func<Task<bool>> condition)
                    {
                        for (var i = 0; i < 150; i++)
                        {
                            if (await condition()) return;
                            await Task.Delay(200);
                        }
                        throw new TimeoutException("The WPF/WebView2 dashboard did not reach the expected state.");
                    }
                    await WaitFor(async () => browser.CoreWebView2 is not null &&
                        await browser.ExecuteScriptAsync("document.getElementById('network')?.textContent === 'History fixture'") == "true");

                    if (await browser.ExecuteScriptAsync("document.getElementById('upload-dialog').open") != "false")
                        throw new Exception("History restoration must not auto-open the upload popup.");
                    await using var input = new MemoryStream(Encoding.UTF8.GetBytes(csv));
                    await inbox.ReceiveAsync(new ExportIntent(Guid.NewGuid(), "UI <script>probe</script>", "fixture",
                        "ui-test", "network.csv"), input, CancellationToken.None);
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('upload-dialog').open && document.getElementById('network').textContent === 'UI <script>probe</script>' && document.getElementById('nodes').textContent === '2 recognized nodes' && document.getElementById('links').textContent === '1 recognized links'") == "true");
                    var safe = await browser.ExecuteScriptAsync("document.getElementById('network').textContent === 'UI <script>probe</script>' && document.getElementById('network').children.length === 0");
                    if (safe != "true") throw new Exception("Untrusted source name was not rendered as text.");
                    var css = await browser.ExecuteScriptAsync("getComputedStyle(document.querySelector('header')).backgroundColor === 'rgb(11, 31, 58)'");
                    if (css != "true") throw new Exception("Bundled styling did not load.");

                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('preparation-result').textContent.includes('Prepared locally - not uploaded to ACC')") == "true");
                    if (await browser.ExecuteScriptAsync("document.getElementById('publish-package').disabled && document.getElementById('enable-publishing') !== null") != "true")
                        throw new Exception("Publication must remain disabled without authorization and destination.");
                    if (await browser.ExecuteScriptAsync("document.getElementById('publication-prerequisites').textContent.includes('publishing permission') && document.getElementById('publication-prerequisites').textContent.includes('folder')") != "true")
                        throw new Exception("Missing publication prerequisites must be explained.");
                    await using (var popupImage = File.Create(Path.Combine(evidence, "upload-popup.png")))
                        await browser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, popupImage);
                    var queuedIntent = new ExportIntent(Guid.NewGuid(), "Queued network", "fixture", "ui-test", "network.csv");
                    for (var repeat = 0; repeat < 2; repeat++)
                    {
                        using var queuedSource = new MemoryStream(Encoding.UTF8.GetBytes(csv));
                        await inbox.ReceiveAsync(queuedIntent, queuedSource, default);
                    }
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('upload-queue').textContent.startsWith('1 additional')") == "true");
                    if (await browser.ExecuteScriptAsync("document.getElementById('upload-model').textContent === 'UI <script>probe</script>'") != "true")
                        throw new Exception("Queued exports replaced the active model.");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("!document.getElementById('close-upload').disabled") == "true");
                    await browser.ExecuteScriptAsync("document.getElementById('close-upload').click()");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('upload-model').textContent === 'Queued network' && document.getElementById('preparation-result').textContent.includes('Prepared locally') && !document.getElementById('close-upload').disabled") == "true");
                    await browser.ExecuteScriptAsync("document.getElementById('close-upload').click()");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("!document.getElementById('upload-dialog').open && document.getElementById('autodesk').parentElement.tagName === 'MAIN'") == "true");
                    var beforeReopen = Directory.GetDirectories(Path.Combine(workspace.Root, "packages")).Length;
                    await browser.ExecuteScriptAsync("document.getElementById('open-upload').click()");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('upload-dialog').open && document.getElementById('preparation-result').textContent.includes('Prepared locally')") == "true");
                    if (Directory.GetDirectories(Path.Combine(workspace.Root, "packages")).Length != beforeReopen)
                        throw new Exception("Reopening must reuse the existing prepared package.");
                    await browser.ExecuteScriptAsync("document.getElementById('close-upload').click()");
                    using (var blockedSource = new MemoryStream(Encoding.UTF8.GetBytes(csv.Replace("N2,10,20", "N2,,20"))))
                        await inbox.ReceiveAsync(new ExportIntent(Guid.NewGuid(), "Blocked geometry", "fixture", "ui-test", "network.csv"), blockedSource, default);
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('upload-model').textContent === 'Blocked geometry' && !document.getElementById('close-upload').disabled && document.getElementById('upload-preparation-summary').textContent.includes('Geometry coverage differs')") == "true");
                    if (await browser.ExecuteScriptAsync("document.getElementById('publish-package').disabled && document.getElementById('upload-validation').open") != "true")
                        throw new Exception("Blocked preparation must retain its specific reason and prevent publishing.");
                    await using (var blockedImage = File.Create(Path.Combine(evidence, "blocked-popup.png")))
                        await browser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, blockedImage);
                    await browser.ExecuteScriptAsync("document.getElementById('close-upload').click()");
                    // Try to navigate outside the packaged application; navigation must be cancelled.
                    browser.CoreWebView2.Navigate("https://blocked.example/");
                    await Task.Delay(300);
                    if (browser.Source.Host != "desktop.connector.local") throw new Exception("External navigation was not blocked.");
                    await using (var screenshot = File.Create(Path.Combine(evidence, "dashboard.png")))
                        await browser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, screenshot);
                                        await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('client-id') !== null && document.getElementById('load-hubs').disabled === true") == "true");
                    await browser.ExecuteScriptAsync("document.getElementById('connect-autodesk').click()");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('autodesk-message').textContent.includes('Client ID')") == "true");
                    await browser.ExecuteScriptAsync("document.getElementById('client-id').value='fixture-client'; document.getElementById('redirect-uri').value='https://untrusted.example/callback'; document.getElementById('save-autodesk').click()");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('autodesk-message').textContent.includes('registered HTTP callback')") == "true");
                    await browser.ExecuteScriptAsync("document.getElementById('client-id').value='fixture-client'; document.getElementById('redirect-uri').value='http://localhost:49157/oauth/callback'; document.getElementById('save-autodesk').click()");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('autodesk-message').textContent.includes('Settings saved')") == "true");
                    await browser.ExecuteScriptAsync("document.getElementById('autodesk').scrollIntoView(); document.querySelector('#autodesk details').open = true");
                    await using (var accountScreenshot = File.Create(Path.Combine(evidence, "autodesk-panel.png")))
                        await browser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, accountScreenshot);
                    await browser.ExecuteScriptAsync("document.getElementById('publish-package').scrollIntoView({block:'center'}); document.querySelector('#autodesk details').open = false");
                    await using (var publicationScreenshot = File.Create(Path.Combine(evidence, "publication-panel.png")))
                        await browser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, publicationScreenshot);
                    window.WindowState = WindowState.Minimized;
                    var retrieval = new RetrievalIntent(Guid.NewGuid(), "ui-owner", Environment.ProcessId,
                        System.Diagnostics.Process.GetCurrentProcess().SessionId, "Target <script>probe</script>", "target-1", "fixture");
                    await retrievals.RegisterAsync(retrieval, default);
                    await retrievals.RegisterAsync(retrieval, default);
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('retrieval-dialog').open && document.getElementById('retrieval-target').textContent === 'Target <script>probe</script>'") == "true");
                    if (window.WindowState == WindowState.Minimized ||
                        await browser.ExecuteScriptAsync("document.getElementById('retrieval-target').children.length === 0 && document.querySelectorAll('#retrieval-dialog button:disabled').length === 2") != "true")
                        throw new Exception("Retrieval must restore the window, render safe text and disable future operations.");
                    var queuedRetrieval = retrieval with { RequestId = Guid.NewGuid(), NetworkName = "Second target" };
                    await retrievals.RegisterAsync(queuedRetrieval, default);
                    using (var duringRetrieval = new MemoryStream(Encoding.UTF8.GetBytes(csv)))
                        await inbox.ReceiveAsync(new ExportIntent(Guid.NewGuid(), "Queued upload", "fixture", "ui-test", "network.csv"), duringRetrieval, default);
                    await Task.Delay(200);
                    if (await browser.ExecuteScriptAsync("document.getElementById('retrieval-target').textContent === 'Target <script>probe</script>' && !document.getElementById('upload-dialog').open") != "true")
                        throw new Exception("Another request replaced the active retrieval.");
                    await using (var retrievalImage = File.Create(Path.Combine(evidence, "retrieval-handoff.png")))
                        await browser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, retrievalImage);
                    await browser.ExecuteScriptAsync("document.getElementById('close-retrieval').click()");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('retrieval-dialog').open && document.getElementById('retrieval-target').textContent === 'Second target'") == "true");
                    if ((await retrievals.FindAsync(retrieval.RequestId, retrieval.ClientInstanceId, default)).State != "Cancelled")
                        throw new Exception("Closing retrieval must persist cancellation.");
                    await browser.ExecuteScriptAsync("document.getElementById('close-retrieval').click()");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('upload-dialog').open && document.getElementById('upload-model').textContent === 'Queued upload' && !document.getElementById('close-upload').disabled") == "true");
                    await browser.ExecuteScriptAsync("document.getElementById('close-upload').click()");
                    window.Close();
                    window = new MainWindow(workspace, inbox, retrievals);
                    application.MainWindow = window;
                    using (var earlySource = new MemoryStream(Encoding.UTF8.GetBytes(csv)))
                        await inbox.ReceiveAsync(new ExportIntent(Guid.NewGuid(), "Startup export", "fixture", "ui-test", "network.csv"), earlySource, default);
                    var startupRetrieval = retrieval with { RequestId = Guid.NewGuid(), NetworkName = "Startup retrieval" };
                    await retrievals.RegisterAsync(startupRetrieval, default);
                    await Task.Delay(100); // Dispatch the receipt before the WPF window is loaded.
                    window.Show();
                    browser = (WebView2)window.FindName("Browser");
                    await WaitFor(async () => browser.CoreWebView2 is not null && await browser.ExecuteScriptAsync("document.getElementById('upload-dialog')?.open && document.getElementById('upload-model').textContent === 'Startup export' && document.getElementById('preparation-result').textContent.includes('Prepared locally')") == "true");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("!document.getElementById('close-upload').disabled") == "true");
                    await browser.ExecuteScriptAsync("document.getElementById('close-upload').click()");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("document.getElementById('retrieval-dialog').open && document.getElementById('retrieval-target').textContent === 'Startup retrieval'") == "true");
                    await browser.ExecuteScriptAsync("document.getElementById('close-retrieval').click()");
                    await WaitFor(async () => await browser.ExecuteScriptAsync("!document.getElementById('retrieval-dialog').open") == "true");
                    var result = "PASS: standalone WPF window; bundled HTML/JS/CSS; 2-node/1-link receipt; safe text rendering; external navigation blocked; account controls reject missing client/unsafe callback and save valid public settings without live requests; local preparation produced a package; upload popup automatic preparation, history isolation, pre-window startup receipt replay, queue deduplication, disabled-state guidance and package reuse passed; retrieval handoff, minimized activation, safe target text, duplicate suppression, queued requests, cancellation, upload coexistence and startup buffering passed; screenshots captured.";
                    await File.WriteAllTextAsync(Path.Combine(evidence, "result.txt"), result);
                    Console.WriteLine(result + "\nEvidence: " + evidence);
                    exitCode = 0;
                }
                catch (Exception ex)
                {
                    await File.WriteAllTextAsync(Path.Combine(evidence, "result.txt"), "FAIL: " + ex);
                    Console.Error.WriteLine(ex.Message);
                }
                finally { window?.Close(); application.Shutdown(); }
            };
            application.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }
}
