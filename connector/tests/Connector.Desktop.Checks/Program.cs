using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Connector.Desktop.Bridge;

if(args.Length==2 && args[0]=="--transfer-source")
{
    var bytes=await File.ReadAllBytesAsync(args[1]);
    var unconfirmed=TypedCsvPreflight.Build(bytes);
    if(unconfirmed.Blockers.Any(x=>x.Code!="units_crs_unverified"))throw new Exception("Unexpected Net2 source blocker");
    // Parser test only: true does not save an attestation or authorize a live import.
    var plan=TypedCsvPreflight.Build(bytes,true);
    if(plan.State!="PreflightPassed" || plan.Rows.Length!=90 || plan.Counts["wn_transfer_node"]!=1 || plan.Counts["wn_node"]!=34 || plan.Counts["wn_reservoir"]!=1 || plan.Counts["wn_pipe"]!=40)throw new Exception("Net2 fixture counts or preflight changed");
    var transfer=Array.FindIndex(plan.Rows,x=>x.Table=="wn_transfer_node" && x.Values["node_id"]!.Equals("1"));
    var connected=Array.FindIndex(plan.Rows,x=>x.Table=="wn_pipe" && x.Values["us_node_id"]!.Equals("1") && x.Values["ds_node_id"]!.Equals("2"));
    if(transfer<0 || connected<=transfer)throw new Exception("Net2 transfer-node order/endpoint mismatch");
    Console.WriteLine("PASS: supplied D8/Net2 CSV: 90 source rows, transfer node 1 before pipe 1 -> 2, no unsupported-table or missing-endpoint blockers. Units/context confirmation remains required. No WS Pro or ACC writes.");
    return;
}
if(args.Length==2 && args[0]=="--context") { await ModelContextChecks.RunAsync(args[1]); return; }
if(args.Length==2 && args[0]=="--import") { await ImportChecks.RunAsync(args[1]); return; }
if(args.Length==2 && args[0]=="--preflight-source")
{
    var plan=TypedCsvPreflight.Build(await File.ReadAllBytesAsync(args[1]));
    Console.WriteLine(JsonSerializer.Serialize(new {plan.State,plan.Counts,blockerCodes=plan.Blockers.Select(x=>x.Code).Distinct(),blockedTables=plan.Blockers.Where(x=>x.Code=="unsupported_table").Select(x=>x.Table) },ExportInbox.Json));
    return;
}
if (args.Length == 2 && args[0] == "--preflight") { await PreflightChecks.RunAsync(args[1]); return; }
if (args.Length == 2 && args[0] == "--target") { await TargetChecks.RunAsync(args[1]); return; }
if (args.Length == 2 && args[0] == "--download") { await DownloadChecks.RunAsync(args[1]); return; }
if (args.Length == 2 && args[0] == "--picker")
{
    await PickerChecks.RunAsync(args[1]);
    return;
}
if (args.Length == 2 && args[0] == "--retrieval")
{
    await RetrievalChecks.RunAsync(args[1]);
    return;
}
if (args.Length == 2 && args[0] == "--autodesk")
{
    await AutodeskChecks.RunAsync(args[1]);
    return;
}
if (args.Length == 2 && args[0] == "--prepare")
{
    await PreparationChecks.RunAsync(args[1]);
    return;
}
if (args.Length == 2 && args[0] == "--publish")
{
    await PublicationChecks.RunAsync(args[1]);
    return;
}
if (args.Length == 2 && args[0] == "--ui")
{
    Environment.ExitCode = DesktopUiChecks.Run(args[1]);
    return;
}
// Real filesystem and loopback HTTP; synthetic data; no Autodesk or WS Pro calls.
var root = Path.GetFullPath(args.Single());
var workspace = new LocalWorkspace(Path.Combine(root, Guid.NewGuid().ToString("N")));
var inbox = new ExportInbox(workspace);
await using var bridge = new DesktopBridge(workspace, inbox);
await bridge.StartAsync();
using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(bridge.Session.Url) };
int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    Console.WriteLine("PASS: " + name); checks++;
}
var id = Guid.NewGuid();
const string csv = "## table=wn_node\ntable,node_id,x,y\nwn_node,N1,0,0\nwn_node,N2,10,20\n## table=wn_pipe\ntable,us_node_id,ds_node_id,length,diameter\nwn_pipe,N1,N2,22,100\n";
HttpRequestMessage Export(Guid requestId, string body = csv)
{
    var request = new HttpRequestMessage(HttpMethod.Post, $"/desktop/v1/exports/{requestId}");
    request.Headers.Add("X-Network-Name", Uri.EscapeDataString("Demo <network>"));
    request.Headers.Add("X-Source-Version", "2026.3");
    request.Headers.Add("X-Client-Instance", "test-wspro-1");
    request.Headers.Add("X-File-Name", "network.csv");
    request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
    return request;
}
using (var response = await http.GetAsync("/desktop/v1/capabilities"))
    Check(response.StatusCode == HttpStatusCode.Unauthorized, "Reject missing session credential");
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invalid");
using (var response = await http.GetAsync("/desktop/v1/capabilities"))
    Check(response.StatusCode == HttpStatusCode.Unauthorized, "Reject wrong credential");
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bridge.Session.Token);
foreach (var pair in new[] { ("Origin", "https://untrusted.example"), ("X-Dev-User", "admin@demo.local"), ("Host", "untrusted.example") })
{
    using var request = new HttpRequestMessage(HttpMethod.Get, "/desktop/v1/capabilities");
    request.Headers.Add(pair.Item1, pair.Item2);
    using var response = await http.SendAsync(request);
    Check(response.StatusCode == HttpStatusCode.Forbidden, "Reject " + pair.Item1);
}
using (var response = await http.GetAsync("/desktop/v1/capabilities"))
{
    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    Check(response.IsSuccessStatusCode && json.RootElement.GetProperty("retrievalImportProtocol").GetBoolean() && !json.RootElement.TryGetProperty("accConnected", out _), "Report only capabilities Ruby uses");
}
var activated = false;
bridge.ActivateRequested += () => activated = true;
using (var response = await http.PostAsync("/desktop/v1/activate", null))
    Check(response.StatusCode == HttpStatusCode.NoContent && activated, "Dispatch activation to owner");
using (var response = await http.SendAsync(Export(id)))
{
    Check(response.IsSuccessStatusCode, "Receive streamed export");
    var receipt = JsonSerializer.Deserialize<ExportReceipt>(await response.Content.ReadAsStringAsync(), ExportInbox.Json)!;
    Check(receipt.Metadata?.Network.Nodes.Total == 2 && receipt.Metadata.Network.Links.Total == 1, "Shared parser: 2 nodes / 1 link");
    Check(receipt.State == "Inspected" && receipt.Metadata!.ParseWarnings.Count > 0, "Keep coverage warnings");
}
using (var response = await http.SendAsync(Export(id)))
    Check(response.IsSuccessStatusCode && Directory.GetFiles(workspace.Exports, "*.json").Length == 1, "Same request retry creates no duplicate receipt");
using (var response = await http.SendAsync(Export(id, csv + "wn_pipe,N2,N1,22,100\n")))
    Check(response.StatusCode == HttpStatusCode.Conflict, "Reject changed bytes under same ID");
using (var request = Export(id))
{
    request.Headers.Remove("X-Client-Instance"); request.Headers.Add("X-Client-Instance", "another-wspro");
    using var response = await http.SendAsync(request);
    Check(response.StatusCode == HttpStatusCode.Conflict, "Reject changed source instance under same ID");
}
using (var response = await http.SendAsync(Export(Guid.NewGuid(), "")))
    Check(response.StatusCode == HttpStatusCode.BadRequest, "Reject empty source");
using (var response = await http.SendAsync(Export(Guid.NewGuid(), "unrecognized data")))
{
    var receipt = JsonSerializer.Deserialize<ExportReceipt>(await response.Content.ReadAsStringAsync(), ExportInbox.Json)!;
    Check(receipt.State == "NeedsAttention", "Unknown data does not pass validation");
}
using (var request = Export(Guid.NewGuid()))
{
    request.Headers.Add("X-Unreadable-Fields", "3");
    using var response = await http.SendAsync(request);
    var receipt = JsonSerializer.Deserialize<ExportReceipt>(await response.Content.ReadAsStringAsync(), ExportInbox.Json)!;
    Check(receipt.State == "NeedsAttention" && receipt.Metadata!.ParseWarnings.Any(x => x.Contains("3 source field")), "Source read failures reach receipt warnings");
}
using (var request = Export(Guid.NewGuid()))
{
    request.Headers.Remove("X-File-Name"); request.Headers.Add("X-File-Name", "..%2Fnetwork.csv");
    using var response = await http.SendAsync(request);
    Check(response.StatusCode == HttpStatusCode.BadRequest, "Reject path traversal");
}
using (var response = await http.GetAsync($"/desktop/v1/exports/{Guid.NewGuid()}"))
    Check(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, "Export receipts are not readable over HTTP");
var restored = await new ExportInbox(workspace).FindAsync(id);
Check(restored?.Metadata?.Network.Nodes.Total == 2, "Restore receipt from disk");
Check(!Directory.EnumerateFiles(workspace.Exports, "*.partial").Any(), "No incomplete staging after finished requests");

var interruptedId = Guid.NewGuid();
await using (var interrupted = new GeneratedStream(1000, throwAfterFirstRead: true))
{
    try
    {
        await inbox.ReceiveAsync(new ExportIntent(interruptedId, "Interrupted", "fixture", "test", "network.csv"), interrupted, default);
        throw new Exception("Interrupted receive was accepted.");
    }
    catch (IOException) { }
}
Check(await inbox.FindAsync(interruptedId) is null && !Directory.EnumerateFiles(workspace.Exports, "*.partial").Any(),
    "Interrupted source leaves no completed receipt or partial receive");
await using (var huge = new GeneratedStream(ExportInbox.MaxBytes + 1))
{
    try
    {
        await inbox.ReceiveAsync(new ExportIntent(Guid.NewGuid(), "Large", "fixture", "test", "network.csv"), huge, default);
        throw new Exception("Oversize source was accepted.");
    }
    catch (ExportRejectedException e) { Check(e.Status == 413, "Reject >64 MiB while streaming without a large source buffer"); }
}
using (var request = Export(Guid.NewGuid()))
{
    request.Content!.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
    using var response = await http.SendAsync(request);
    Check(response.StatusCode == HttpStatusCode.UnsupportedMediaType, "Reject unsupported request content type");
}
Console.WriteLine($"{checks} checks passed. Evidence: {workspace.Root}");

sealed class GeneratedStream(long length, bool throwAfterFirstRead = false) : Stream
{
    private long sent;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => sent; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (throwAfterFirstRead && sent > 0) throw new IOException("Synthetic interrupted transfer");
        var size = (int)Math.Min(Math.Min(count, 512), length - sent);
        buffer.AsSpan(offset, size).Fill((byte)'x');
        sent += size;
        return size;
    }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
