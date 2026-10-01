using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Connector.Desktop.Bridge;

internal static class RetrievalChecks
{
    public static async Task RunAsync(string root)
    {
        var workspace = new LocalWorkspace(System.IO.Path.Combine(System.IO.Path.GetFullPath(root), "retrieval-" + Guid.NewGuid().ToString("N")));
        var retrievals = new RetrievalInbox(workspace);
        int events = 0, checks = 0;
        retrievals.Received += _ => events++;
        void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); checks++; Console.WriteLine("PASS: " + name); }
        await using var bridge = new DesktopBridge(workspace, new ExportInbox(workspace), retrievals);
        await bridge.StartAsync();
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(bridge.Session.Url) };
        var intent = new RetrievalIntent(Guid.NewGuid(), "wspro-test-owner", Environment.ProcessId,
            Process.GetCurrentProcess().SessionId, "Empty <network>", "ruby-object-1", "fixture");
        var route = "/desktop/v1/retrievals/" + intent.RequestId;
        async Task<HttpResponseMessage> Post(RetrievalIntent value, string? path = null) =>
            await http.PostAsJsonAsync(path ?? route, value, ExportInbox.Json);
        using (var denied = await Post(intent)) Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Unauthenticated registration rejected");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bridge.Session.Token);
        using (var caps = await http.GetAsync("/desktop/v1/capabilities"))
        {
            var doc = JsonDocument.Parse(await caps.Content.ReadAsStringAsync());
            Check(doc.RootElement.GetProperty("retrievalHandoff").GetBoolean() &&
                doc.RootElement.GetProperty("retrievalImportProtocol").GetBoolean() && !doc.RootElement.TryGetProperty("retrievalImport", out _), "Capabilities list only flags Ruby reads");
        }
        using (var ok = await Post(intent))
        {
            var receipt = await ok.Content.ReadFromJsonAsync<RetrievalReceipt>(ExportInbox.Json);
            Check(ok.IsSuccessStatusCode && receipt?.State == "HandoffOnly" && !receipt.ImportEnabled && !receipt.TargetVerified, "Register target without authorizing import");
        }
        using (var duplicate = await Post(intent)) Check(duplicate.IsSuccessStatusCode && events == 1, "Duplicate intent is idempotent and does not reopen popup");
        using (var conflict = await Post(intent with { NetworkName = "Different" })) Check(conflict.StatusCode == HttpStatusCode.Conflict, "Changed target conflicts");
        using (var wrongId = await Post(intent with { RequestId = Guid.NewGuid() })) Check(wrongId.StatusCode == HttpStatusCode.BadRequest, "Route/body identity mismatch rejected");
        using (var wrongSession = await Post(intent with { WindowsSessionId = intent.WindowsSessionId + 1 })) Check(wrongSession.StatusCode == HttpStatusCode.Forbidden, "Foreign Windows session rejected");
        using (var invalid = await Post(intent with { NetworkName = "" })) Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Blank target rejected");
        using (var malformed = await http.PostAsync(route, new StringContent("{", Encoding.UTF8, "application/json"))) Check(malformed.StatusCode == HttpStatusCode.BadRequest, "Malformed JSON rejected");
        using (var oversized = await http.PostAsync(route, new StringContent(new string('x', 17000), Encoding.UTF8, "application/json"))) Check(oversized.StatusCode == HttpStatusCode.RequestEntityTooLarge, "Oversized intent rejected");
        http.DefaultRequestHeaders.Add("X-Client-Instance", "wrong-owner");
        try { await retrievals.FindAsync(intent.RequestId, "wrong-owner", default); throw new Exception("Wrong owner read request"); }
        catch (ExportRejectedException e) { Check(e.Status == 403, "Other invocation cannot read request"); }
        http.DefaultRequestHeaders.Remove("X-Client-Instance");
        http.DefaultRequestHeaders.Add("X-Client-Instance", intent.ClientInstanceId);
        using (var removed = await http.GetAsync(route)) Check(removed.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, "Receipt is not exposed over HTTP");
        Check((await new RetrievalInbox(workspace).FindAsync(intent.RequestId, intent.ClientInstanceId, default)).State == "HandoffOnly", "Receipt survives service reconstruction without replay");
        using (var unavailable = await http.GetAsync(route + "/source")) Check(unavailable.StatusCode == HttpStatusCode.NotFound, "No caller-controlled source endpoint");
        await retrievals.CancelAsync(intent.RequestId, default);
        await retrievals.CancelAsync(intent.RequestId, default);
        Check((await new RetrievalInbox(workspace).FindAsync(intent.RequestId, intent.ClientInstanceId, default)).State == "Cancelled", "Cancellation is durable and idempotent");
        using (var retry = await Post(intent)) Check(retry.IsSuccessStatusCode && events == 1, "Cancelled retry does not reactivate stale request");
        Console.WriteLine(checks + " retrieval handoff checks passed.");
    }
}
