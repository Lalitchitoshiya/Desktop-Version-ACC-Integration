using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Connector.Autodesk;

internal static class PublicationChecks
{
    public static async Task RunAsync(string root)
    {
        int checks = 0;
        void Check(bool valid, string name) { if (!valid) throw new Exception("FAIL: " + name); checks++; Console.WriteLine("PASS: " + name); }
        var evidence = Path.Combine(Path.GetFullPath(root), "publication-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(evidence);
        var target = new PublicationTarget("hub", "project", "folder");
        PublicationInput Input() {
            var source = Encoding.UTF8.GetBytes("source fixture");
            var viewable = Encoding.UTF8.GetBytes("viewable fixture");
            return new(Guid.NewGuid(), Guid.NewGuid(), "TestNetwork", source, ".csv",
                Convert.ToHexString(SHA256.HashData(source)), viewable, Convert.ToHexString(SHA256.HashData(viewable)));
        }
        async Task<(AccPublisher, Fixture)> Publisher(string name)
        {
            var fixture = new Fixture();
            var publisher = new AccPublisher(new HttpClient(fixture), new HttpClient(new S3(fixture)), new Access(), Path.Combine(evidence, name));
            await Task.CompletedTask;
            return (publisher, fixture);
        }
        var (publisher, server) = await Publisher("normal");
        var input = Input();
        var plan = await publisher.PreviewAsync(input, target, default);
        Check(plan.ProjectName == "Test Project" && plan.FolderName == "Test Folder" && plan.Files.All(f => f.ItemId is null), "Preview resolves destination and new file lineage");
        var journal = await publisher.PublishAsync(input, plan, "app", "user", _ => {}, default);
        Check(journal.State == "Published" && journal.Files.All(f => f.VersionId is not null), "Three file versions publish as a complete pair");
        Check(server.Commits == 3 && server.Uploads.Count == 3 && server.NoS3Bearer, "Signed storage receives bytes without Autodesk bearer headers");
        using var pairing = JsonDocument.Parse(server.Uploads.Values.Single(b => Encoding.UTF8.GetString(b).Contains("schemaVersion")));
        Check(pairing.RootElement.GetProperty("source").GetProperty("versionId").GetString() == journal.Files[0].VersionId
            && pairing.RootElement.GetProperty("viewable").GetProperty("versionId").GetString() == journal.Files[1].VersionId, "Cloud publication record references exact source/viewable versions");
        await publisher.PublishAsync(input, plan, "app", "user", _ => {}, default);
        Check(server.Commits == 3, "Repeated completed operation creates no new versions");
        var second = Input();
        var existingPlan = await publisher.PreviewAsync(second, target, default);
        Check(existingPlan.Files.All(f => f.ItemId is not null), "Preview detects existing item lineage");
        await publisher.PublishAsync(second, existingPlan, "app", "user", _ => {}, default);
        Check(server.Items.Count == 3 && server.Commits == 6, "Later package adds versions to existing items");
        await publisher.TranslationAsync(journal, true, default);
        await publisher.TranslationAsync(journal, false, default);
        Check(server.V4 && journal.Translation == "success", "SVF2 translation explicitly uses IFC v4 and reads manifest status");

        var (lost, lostServer) = await Publisher("lost");
        var lostInput = Input();
        var lostPlan = await lost.PreviewAsync(lostInput, target, default);
        lostServer.LoseCommit = 2;
        try { await lost.PublishAsync(lostInput, lostPlan, "app", "user", _ => {}, default); throw new Exception("Expected lost response"); }
        catch (HttpRequestException) { }
        Check(lostServer.Commits == 2, "Lost companion commit response leaves source and uncertain companion on ACC");
        var recovered = await lost.PublishAsync(lostInput, lostPlan, "app", "user", _ => {}, default);
        Check(recovered.State == "Published" && lostServer.Commits == 3 && lostServer.PaginationUsed, "Retry reconciles exact storage across version pages without duplicate commit");

        var (unknown, unknownServer) = await Publisher("unknown");
        var unknownInput = Input();
        var unknownPlan = await unknown.PreviewAsync(unknownInput, target, default);
        unknownServer.FailBeforeCommit = true;
        try { await unknown.PublishAsync(unknownInput, unknownPlan, "app", "user", _ => {}, default); }
        catch (HttpRequestException) { }
        try { await unknown.PublishAsync(unknownInput, unknownPlan, "app", "user", _ => {}, default); throw new Exception("Uncertain outcome retried"); }
        catch (AutodeskException e) { Check(e.Code == "uncertain_commit" && unknownServer.Commits == 0, "Unresolved commit stops without a blind repeat"); }

        var (bad, badServer) = await Publisher("bad");
        try { await bad.PreviewAsync(Input() with { SourceSha256 = "wrong" }, target, default); throw new Exception("Bad hash accepted"); }
        catch (AutodeskException e) { Check(e.Code == "invalid_package" && badServer.Calls == 0, "Hash mismatch stops before any API request"); }
        var badInput = Input();
        var badPlan = await bad.PreviewAsync(badInput, target, default);
        badServer.EvilSignedHost = true;
        try { await bad.PublishAsync(badInput, badPlan, "app", "user", _ => {}, default); throw new Exception("Unsafe host accepted"); }
        catch (AutodeskException e) { Check(e.Code == "invalid_upload_url" && badServer.Uploads.Count == 0, "Untrusted signed upload host is rejected"); }

        var (denied, deniedServer) = await Publisher("denied");
        deniedServer.Deny = true;
        try { await denied.PreviewAsync(Input(), target, default); throw new Exception("Denied access accepted"); }
        catch (AutodeskException e) { Check(e.Code == "http_403" && !e.Message.Contains("RAW_SECRET"), "Permission failure excludes provider response body"); }

        var (cancelled, cancelServer) = await Publisher("cancel");
        var cancelInput = Input();
        var cancelPlan = await cancelled.PreviewAsync(cancelInput, target, default);
        using var cancellation = new CancellationTokenSource();
        try {
            await cancelled.PublishAsync(cancelInput, cancelPlan, "app", "user", value => {
                if (value.Contains("viewable")) cancellation.Cancel();
            }, cancellation.Token);
            throw new Exception("Cancellation ignored");
        } catch (OperationCanceledException) { }
        Check(cancelServer.Commits == 1, "Cancellation after source leaves a partial publication");
        await cancelled.PublishAsync(cancelInput, cancelPlan, "app", "user", _ => {}, default);
        Check(cancelServer.Commits == 3, "Resume keeps source version and completes remaining files");
        Console.WriteLine(checks + " publication checks passed against synthetic endpoints; no live ACC writes. Evidence: " + evidence);
    }
    private sealed class Access : IAutodeskAccess { public Task<string> GetAccessTokenAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult("fixture-token"); } }
    private sealed class Item(string id, string name)
    {
        public string Id = id; public string Name = name;
        public List<(string Id, string Storage)> Versions = [];
    }
    private sealed class Fixture : HttpMessageHandler
    {
        public Dictionary<string, Item> Items = [];
        public Dictionary<string, byte[]> Uploads = [];
        public int Calls, Commits, Stores, LoseCommit;
        public bool FailBeforeCommit, EvilSignedHost, Deny, NoS3Bearer = true, PaginationUsed, V4;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); Calls++;
            if (request.Headers.Authorization?.Parameter != "fixture-token") throw new Exception("Missing APS bearer");
            if (Deny) return new(HttpStatusCode.Forbidden) { Content = new StringContent("RAW_SECRET") };
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            if (path == "/project/v1/hubs/hub/projects/project") return Json(new { data = new { attributes = new { name = "Test Project" } } });
            if (path == "/data/v1/projects/project/folders/folder") return Json(new { data = new { attributes = new { name = "Test Folder" } } });
            if (path.EndsWith("/contents")) return Json(new { data = Items.Values.Select(i => new { id = i.Id, type = "items", attributes = new { displayName = i.Name } }) });
            if (path.EndsWith("/storage"))
            { Stores++; return Json(new { data = new { id = "urn:adsk.objects:os.object:bucket/object" + Stores } }); }
            if (path.EndsWith("/signeds3upload"))
            {
                if (request.Method == HttpMethod.Post) return Json(new { success = true });
                var key = path.Split('/')[6];
                return Json(new { urls = new[] { EvilSignedHost ? "https://evil.example/upload" : "https://fixture.s3.amazonaws.com/" + key }, uploadKey = "fixture-key" });
            }
            if (path.EndsWith("/items") || (path.EndsWith("/versions") && request.Method == HttpMethod.Post))
            {
                if (FailBeforeCommit) throw new HttpRequestException("Simulated unknown commit outcome");
                if (request.Content!.Headers.ContentType!.ToString() != "application/vnd.api+json") throw new Exception("Invalid Data Management content type");
                using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct));
                Item item;
                JsonElement version;
                var create = path.EndsWith("/items");
                if (create)
                {
                    item = new Item("item" + (Items.Count + 1), body.RootElement.GetProperty("data").GetProperty("attributes").GetProperty("displayName").GetString()!);
                    Items.Add(item.Id, item);
                    version = body.RootElement.GetProperty("included")[0];
                }
                else { version = body.RootElement.GetProperty("data"); item = Items[version.GetProperty("relationships").GetProperty("item").GetProperty("data").GetProperty("id").GetString()!]; }
                var versionId = item.Id + "-version" + (item.Versions.Count + 1);
                item.Versions.Add((versionId, version.GetProperty("relationships").GetProperty("storage").GetProperty("data").GetProperty("id").GetString()!));
                Commits++;
                if (Commits == LoseCommit) throw new HttpRequestException("Simulated lost response after commit");
                return create ? Json(new { data = new { id = item.Id }, included = new[] { new { type = "versions", id = versionId } } })
                    : Json(new { data = new { id = versionId } });
            }
            if (path.Contains("/items/") && path.EndsWith("/versions"))
            {
                var item = Items[path.Split('/')[6]];
                if (request.RequestUri.Query.Length == 0)
                    return Json(new { data = Array.Empty<object>(), links = new { next = request.RequestUri.AbsoluteUri + "?page=2" } });
                PaginationUsed = true;
                return Json(new { data = item.Versions.Select(v => new { id = v.Id, relationships = new { storage = new { data = new { id = v.Storage } } } }) });
            }
            if (path.EndsWith("/job")) { V4 = (await request.Content!.ReadAsStringAsync(ct)).Contains("\"conversionMethod\":\"v4\""); return Json(new { result = "success" }); }
            if (path.EndsWith("/manifest")) return Json(new { status = "success" });
            throw new Exception("Unexpected synthetic endpoint: " + path);
        }
    }
    private sealed class S3(Fixture fixture) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            fixture.NoS3Bearer &= request.Headers.Authorization is null;
            fixture.Uploads[request.RequestUri!.AbsolutePath] = await request.Content!.ReadAsByteArrayAsync(ct);
            return new(HttpStatusCode.OK);
        }
    }
    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) {
        Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions.Value), Encoding.UTF8, "application/json")
    };
}
