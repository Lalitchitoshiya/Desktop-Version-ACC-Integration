using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Connector.Autodesk;

public sealed record PublicationInput(Guid PackageId, Guid RequestId, string ModelName,
    byte[] Source, string SourceExtension, string SourceSha256, byte[] Viewable, string ViewableSha256);
public sealed record PublicationTarget(string HubId, string ProjectId, string FolderId);
public sealed record PublicationFilePlan(string Name, string? ItemId);
public sealed record PublicationPlan(PublicationTarget Target, string ProjectName, string FolderName,
    IReadOnlyList<PublicationFilePlan> Files);
public sealed class PublishedFile
{
    public string Name { get; set; } = "";
    public string? StorageId { get; set; }
    public string? ItemId { get; set; }
    public string? VersionId { get; set; }
    public bool BytesReady { get; set; }
    public bool CommitPending { get; set; }
}
public sealed class PublicationJournal
{
    public string OperationId { get; set; } = "";
    public Guid PackageId { get; set; }
    public string UserId { get; set; } = "";
    public PublicationTarget Target { get; set; } = new("", "", "");
    public string ModelName { get; set; } = "";
    public string SourceSha256 { get; set; } = "";
    public string ViewableSha256 { get; set; } = "";
    public List<PublishedFile> Files { get; set; } = [];
    public string State { get; set; } = "Pending";
    public string Translation { get; set; } = "Not submitted";
    public string? TranslationUrn { get; set; }
}

// APS and signed-object transports are separate, and neither follows redirects.
public sealed class AccPublisher(HttpClient aps, HttpClient storage, IAutodeskAccess access, string journalDirectory)
{
    private const string Origin = "https://developer.api.autodesk.com";
    private readonly SemaphoreSlim gate = new(1, 1);
    public PublicationJournal? LastJournal { get; private set; }
    public const long MaxFileBytes = 256L * 1024 * 1024;

    public static void Validate(PublicationInput input)
    {
        if (input.PackageId == Guid.Empty || input.RequestId == Guid.Empty
            || input.ModelName.Length is < 1 or > 80
            || input.ModelName.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
            || input.SourceExtension is not (".csv" or ".inp"))
            throw new AutodeskException("invalid_publication", "Use a publication name of 1-80 letters, numbers, hyphens or underscores.");
        if (input.Source.LongLength == 0 || input.Viewable.LongLength == 0
            || input.Source.LongLength > MaxFileBytes || input.Viewable.LongLength > MaxFileBytes
            || Hash(input.Source) != input.SourceSha256 || Hash(input.Viewable) != input.ViewableSha256)
            throw new AutodeskException("invalid_package", "Package size or checksum verification failed. Prepare the model again.");
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string E(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1024) throw new AutodeskException("invalid_target", "Select an ACC account, project and folder.");
        return Uri.EscapeDataString(value);
    }
    private static string[] Names(PublicationInput input) =>
        [input.ModelName + ".source" + input.SourceExtension, input.ModelName + ".viewable.ifc", input.ModelName + ".publication.json"];

    public async Task<PublicationPlan> PreviewAsync(PublicationInput input, PublicationTarget target, CancellationToken ct)
    {
        Validate(input);
        using var project = await ApiAsync(HttpMethod.Get, $"/project/v1/hubs/{E(target.HubId)}/projects/{E(target.ProjectId)}", null, ct);
        using var folder = await ApiAsync(HttpMethod.Get, $"/data/v1/projects/{E(target.ProjectId)}/folders/{E(target.FolderId)}", null, ct);
        var listing = await new AccDiscovery(aps, access).ContentsAsync(target.ProjectId, target.FolderId, ct);
        if (listing.Warnings.Count != 0) throw new AutodeskException("incomplete_target", "Resolve folder access warnings before publishing.");
        var files = new List<PublicationFilePlan>();
        foreach (var name in Names(input))
        {
            var matches = listing.Entries.Where(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 1 || matches.Any(e => e.Type != "items"))
                throw new AutodeskException("ambiguous_lineage", "The destination has ambiguous file names. Choose a different publication name.");
            files.Add(new(name, matches.SingleOrDefault()?.Id));
        }
        return new(target, project.RootElement.GetProperty("data").GetProperty("attributes").GetProperty("name").GetString()!,
            folder.RootElement.GetProperty("data").GetProperty("attributes").GetProperty("name").GetString()!, files);
    }

    public async Task<PublicationJournal> PublishAsync(PublicationInput input, PublicationPlan confirmed,
        string clientId, string userId, Action<string> progress, CancellationToken ct)
    {
        Validate(input);
        if (!await gate.WaitAsync(0, ct)) throw new AutodeskException("publication_busy", "Another publication is active.");
        try
        {
            LastJournal = null;
            var key = Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
                input.PackageId, confirmed.Target, input.ModelName, clientId, userId
            }, JsonOptions.Value)));
            Directory.CreateDirectory(journalDirectory);
            var path = Path.Combine(journalDirectory, key + ".json");
            PublicationJournal journal;
            if (File.Exists(path))
            {
                journal = JsonSerializer.Deserialize<PublicationJournal>(await File.ReadAllTextAsync(path, ct), JsonOptions.Value)
                    ?? throw new AutodeskException("journal_invalid", "Publication journal cannot be read.");
                if (journal.OperationId != key || journal.ModelName != input.ModelName || journal.PackageId != input.PackageId || journal.Target != confirmed.Target || journal.UserId != userId
                    || journal.SourceSha256 != input.SourceSha256 || journal.ViewableSha256 != input.ViewableSha256)
                    throw new AutodeskException("journal_mismatch", "Publication identity or package content changed.");
            }
            else
            {
                var current = await PreviewAsync(input, confirmed.Target, ct);
                if (!current.Files.SequenceEqual(confirmed.Files))
                    throw new AutodeskException("destination_changed", "Destination files changed after confirmation. Review and confirm again.");
                journal = new() { OperationId = key, PackageId = input.PackageId, UserId = userId,
                    Target = confirmed.Target, ModelName = input.ModelName, SourceSha256 = input.SourceSha256,
                    ViewableSha256 = input.ViewableSha256,
                    Files = confirmed.Files.Select(f => new PublishedFile { Name = f.Name, ItemId = f.ItemId }).ToList() };
                await SaveAsync(path, journal);
            }
            LastJournal = journal;
            if (journal.Files.Count != 3 || !journal.Files.Select(f => f.Name).SequenceEqual(Names(input)))
                throw new AutodeskException("journal_invalid", "Publication journal files do not match the package.");
            if (journal.State == "Published") { progress("This package is already published. No new versions were created."); return journal; }
            try
            {
                await PublishFileAsync(journal, journal.Files[0], input.Source, path, progress, ct);
                await PublishFileAsync(journal, journal.Files[1], input.Viewable, path, progress, ct);
                var pairing = JsonSerializer.SerializeToUtf8Bytes(new {
                    schemaVersion = "1.0", input.PackageId, input.RequestId, input.ModelName, journal.Target,
                    source = new { journal.Files[0].ItemId, journal.Files[0].VersionId, sha256 = input.SourceSha256 },
                    viewable = new { journal.Files[1].ItemId, journal.Files[1].VersionId, sha256 = input.ViewableSha256 },
                    conversionMethod = "v4"
                }, JsonOptions.Value);
                await PublishFileAsync(journal, journal.Files[2], pairing, path, progress, ct);
                journal.State = "Published";
                await SaveAsync(path, journal);
                progress("Source, viewable and exact-version publication record are published. Translation is separate.");
                return journal;
            }
            catch
            {
                journal.State = journal.Files.Any(f => f.CommitPending) ? "Needs reconciliation" : "Partial";
                await SaveAsync(path, journal);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    private async Task PublishFileAsync(PublicationJournal journal, PublishedFile file, byte[] bytes,
        string path, Action<string> progress, CancellationToken ct)
    {
        if (file.VersionId is not null) { progress("Keeping completed version: " + file.Name); return; }
        var project = E(journal.Target.ProjectId);
        if (file.CommitPending)
        {
            progress("Checking an uncertain commit: " + file.Name);
            await ReconcileAsync(journal, file, ct);
            await SaveAsync(path, journal);
            return;
        }
        if (!file.BytesReady)
        {
            progress("Creating storage: " + file.Name);
            using var location = await ApiAsync(HttpMethod.Post, $"/data/v1/projects/{project}/storage", new {
                jsonapi = new { version = "1.0" }, data = new { type = "objects", attributes = new { name = file.Name },
                    relationships = new { target = new { data = new { type = "folders", id = journal.Target.FolderId } } } }
            }, ct);
            file.StorageId = location.RootElement.GetProperty("data").GetProperty("id").GetString()!;
            await SaveAsync(path, journal);
            const string prefix = "urn:adsk.objects:os.object:";
            if (!file.StorageId.StartsWith(prefix, StringComparison.Ordinal))
                throw new AutodeskException("invalid_storage", "Autodesk returned an unexpected storage identifier.");
            var split = file.StorageId[prefix.Length..].Split('/', 2);
            if (split.Length != 2) throw new AutodeskException("invalid_storage", "Autodesk returned an incomplete storage identifier.");
            var storagePath = $"/oss/v2/buckets/{E(split[0])}/objects/{E(Uri.UnescapeDataString(split[1]))}/signeds3upload";
            using var signed = await ApiAsync(HttpMethod.Get, storagePath + "?parts=1", null, ct);
            var url = new Uri(signed.RootElement.GetProperty("urls")[0].GetString()!);
            if (url.Scheme != "https" || url.Port != 443 || url.UserInfo.Length != 0 || url.Fragment.Length != 0
                || !(url.Host.EndsWith(".amazonaws.com", StringComparison.OrdinalIgnoreCase)
                    || url.Host.EndsWith(".amazonaws.com.cn", StringComparison.OrdinalIgnoreCase)))
                throw new AutodeskException("invalid_upload_url", "Unexpected signed upload destination.");
            using (var put = new HttpRequestMessage(HttpMethod.Put, url) { Content = new UploadContent(bytes,
                percent => progress($"Uploading {file.Name}: {percent}%")) })
            using (var response = await storage.SendAsync(put, ct))
            {
                if (!response.IsSuccessStatusCode)
                    throw new AutodeskException("storage_failed", $"Byte upload failed (HTTP {(int)response.StatusCode}). Retry to resume; completed versions are retained.");
            }
            using var complete = await ApiAsync(HttpMethod.Post, storagePath,
                new { uploadKey = signed.RootElement.GetProperty("uploadKey").GetString() }, ct, false);
            file.BytesReady = true;
            await SaveAsync(path, journal);
        }
        ct.ThrowIfCancellationRequested();
        progress("Committing ACC version: " + file.Name);
        // Persist intent BEFORE the non-idempotent POST.
        file.CommitPending = true;
        await SaveAsync(path, journal);
        try
        {
            object attributes = new { name = file.Name, extension = new { type = "versions:autodesk.bim360:File", version = "1.0" } };
            object storageRelationship = new { data = new { type = "objects", id = file.StorageId } };
            if (file.ItemId is null)
            {
                using var result = await ApiAsync(HttpMethod.Post, $"/data/v1/projects/{project}/items", new {
                    jsonapi = new { version = "1.0" }, data = new { type = "items",
                        attributes = new { displayName = file.Name, extension = new { type = "items:autodesk.bim360:File", version = "1.0" } },
                        relationships = new { tip = new { data = new { type = "versions", id = "1" } },
                            parent = new { data = new { type = "folders", id = journal.Target.FolderId } } } },
                    included = new[] { new { type = "versions", id = "1", attributes,
                        relationships = new { storage = storageRelationship } } }
                }, ct);
                file.ItemId = result.RootElement.GetProperty("data").GetProperty("id").GetString()!;
                file.VersionId = result.RootElement.GetProperty("included").EnumerateArray()
                    .Single(v => v.GetProperty("type").GetString() == "versions").GetProperty("id").GetString()!;
            }
            else
            {
                using var result = await ApiAsync(HttpMethod.Post, $"/data/v1/projects/{project}/versions", new {
                    jsonapi = new { version = "1.0" }, data = new { type = "versions", attributes,
                        relationships = new { item = new { data = new { type = "items", id = file.ItemId } }, storage = storageRelationship } }
                }, ct);
                file.VersionId = result.RootElement.GetProperty("data").GetProperty("id").GetString()!;
            }
            if (string.IsNullOrWhiteSpace(file.VersionId)) throw new AutodeskException("invalid_commit", "Autodesk did not return a version ID; reconcile before retry.");
            file.CommitPending = false;
            await SaveAsync(path, journal);
        }
        catch (AutodeskException e) when (e.Code is "http_400" or "http_401" or "http_403" or "http_404" or "http_422")
        {
            file.CommitPending = false; // Explicit rejection, not a lost outcome.
            await SaveAsync(path, journal);
            throw;
        }
    }

    private async Task ReconcileAsync(PublicationJournal journal, PublishedFile file, CancellationToken ct)
    {
        var item = file.ItemId;
        if (item is null)
        {
            var listing = await new AccDiscovery(aps, access).ContentsAsync(journal.Target.ProjectId, journal.Target.FolderId, ct);
            var matches = listing.Entries.Where(x => x.Type == "items" && x.Name.Equals(file.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 1 && listing.Warnings.Count == 0) item = matches[0].Id;
        }
        if (item is not null)
        {
            var versions = await VersionsAsync(journal.Target.ProjectId, item, ct);
            var matches = versions.Where(v => v.TryGetProperty("relationships", out var r)
                && r.TryGetProperty("storage", out var s) && s.GetProperty("data").GetProperty("id").GetString() == file.StorageId).ToArray();
            if (matches.Length == 1)
            {
                var recoveredId = matches[0].GetProperty("id").GetString();
                if (string.IsNullOrWhiteSpace(recoveredId)) throw new AutodeskException("invalid_commit", "Reconciliation returned an empty version identifier.");
                file.ItemId = item; file.VersionId = recoveredId;
                file.CommitPending = false; return;
            }
        }
        throw new AutodeskException("uncertain_commit", "A previous version commit is unresolved. No duplicate was sent. Retry later to recheck ACC; retain the local journal for investigation.");
    }
    private async Task<List<JsonElement>> VersionsAsync(string project, string item, CancellationToken ct)
    {
        var path = $"/data/v1/projects/{E(project)}/items/{E(item)}/versions";
        Uri? next = new(Origin + path);
        var seen = new HashSet<string>();
        var entries = new List<JsonElement>();
        while (next is not null)
        {
            if (next.Scheme != "https" || next.Host != "developer.api.autodesk.com" || next.Port != 443
                || next.AbsolutePath != path || next.UserInfo.Length != 0 || next.Fragment.Length != 0 || !seen.Add(next.AbsoluteUri) || seen.Count > 1000)
                throw new AutodeskException("invalid_pagination", "Cannot safely complete version reconciliation.");
            using var page = await ApiAsync(HttpMethod.Get, next.PathAndQuery, null, ct);
            entries.AddRange(page.RootElement.GetProperty("data").EnumerateArray().Select(x => x.Clone()));
            next = null;
            if (page.RootElement.TryGetProperty("links", out var links) && links.TryGetProperty("next", out var link))
            {
                var href = link.ValueKind == JsonValueKind.String ? link.GetString()
                    : link.ValueKind == JsonValueKind.Object && link.TryGetProperty("href", out var h) ? h.GetString() : null;
                if (!string.IsNullOrWhiteSpace(href)) next = new Uri(new Uri(Origin), href);
            }
        }
        return entries;
    }
    public async Task<PublicationJournal> TranslationAsync(PublicationJournal journal, bool submit, CancellationToken ct)
    {
        if (journal.State != "Published") throw new AutodeskException("not_published", "Complete publication before requesting translation.");
        var urn = Convert.ToBase64String(Encoding.UTF8.GetBytes(journal.Files[1].StorageId!)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        journal.TranslationUrn = urn;
        if (submit)
        {
            using var result = await ApiAsync(HttpMethod.Post, "/modelderivative/v2/designdata/job",
                new { input = new { urn }, output = new { formats = new[] { new { type = "svf2", views = new[] { "3d" }, advanced = new { conversionMethod = "v4" } } } } }, ct, false);
            journal.Translation = "Submitted";
        }
        else
        {
            using var result = await ApiAsync(HttpMethod.Get, $"/modelderivative/v2/designdata/{urn}/manifest", null, ct);
            journal.Translation = result.RootElement.TryGetProperty("status", out var status) ? status.GetString() ?? "Unknown" : "Unknown";
        }
        await SaveAsync(Path.Combine(journalDirectory, journal.OperationId + ".json"), journal);
        return journal;
    }
    private async Task<JsonDocument> ApiAsync(HttpMethod method, string path, object? body, CancellationToken ct, bool jsonApi = true)
    {
        using var request = new HttpRequestMessage(method, Origin + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await access.GetAccessTokenAsync(ct));
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions.Value), Encoding.UTF8);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(jsonApi ? "application/vnd.api+json" : "application/json");
        }
        using var response = await aps.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new AutodeskException("http_" + (int)response.StatusCode,
                $"Autodesk request failed (HTTP {(int)response.StatusCode}). Check account permissions, app provisioning and publication authorization. Completed versions remain saved.");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }
    private static async Task SaveAsync(string path, PublicationJournal journal)
    {
        await using (var file = new FileStream(path + ".partial", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(file, journal, JsonOptions.Value);
            await file.FlushAsync(); file.Flush(true);
        }
        File.Move(path + ".partial", path, true);
    }
    private sealed class UploadContent(byte[] bytes, Action<int> progress) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = bytes.LongLength; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => CopyAsync(stream, CancellationToken.None);
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct) => CopyAsync(stream, ct);
        private async Task CopyAsync(Stream stream, CancellationToken ct)
        {
            var last = -1;
            for (int offset = 0; offset < bytes.Length; offset += 65536)
            {
                var size = Math.Min(65536, bytes.Length - offset);
                await stream.WriteAsync(bytes.AsMemory(offset, size), ct);
                var percent = (int)((offset + (long)size) * 100 / bytes.Length);
                if (percent != last) { progress(percent); last = percent; }
            }
        }
    }
}
