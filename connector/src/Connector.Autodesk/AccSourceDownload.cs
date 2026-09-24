using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Connector.Autodesk;

public sealed record DownloadRequest(Guid RequestId, string ClientId, string UserId, PublicationChoice Choice);
public sealed record DownloadResult(Guid DownloadId, Guid PackageId, string ModelName, string SourceItemId,
    string SourceVersionId, string Sha256, long Bytes);

// Only exact API-resolved versions are downloaded. No URLs from publication JSON are used.
public sealed class AccSourceDownload(HttpClient aps, HttpClient storage, IAutodeskAccess access, string root)
{
    public const long MaxSourceBytes = 64L * 1024 * 1024;
    public const long MaxRecordBytes = 1024L * 1024;
    private static AutodeskException Invalid(string message) => new("invalid_source_package", message);
    private static string E(string value) => Uri.EscapeDataString(value);
    private static string Text(JsonElement element, string key, int max = 2048)
    {
        var value = element.GetProperty(key).GetString();
        if (string.IsNullOrWhiteSpace(value) || value.Length > max || value.Any(char.IsControl))
            throw Invalid("Publication metadata contains an invalid identifier.");
        return value;
    }
    private static string Relation(JsonElement data, string key, string type)
    {
        var relation = data.GetProperty("relationships").GetProperty(key).GetProperty("data");
        if (Text(relation, "type") != type) throw Invalid("Unexpected file relationship.");
        return Text(relation, "id");
    }
    private async Task<JsonDocument> Api(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://developer.api.autodesk.com" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await access.GetAccessTokenAsync(ct));
        using var response = await aps.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new AutodeskException("download_api_failed", $"Cannot read the selected ACC version (HTTP {(int)response.StatusCode}). Check access or select again; no newer version was substituted.");
        using var bytes = new MemoryStream();
        await Copy(response, bytes, MaxRecordBytes, ct);
        return JsonDocument.Parse(bytes.ToArray());
    }
    private async Task<string> Resolve(PublicationChoice choice, string itemId, string versionId, string expectedName, CancellationToken ct)
    {
        var prefix = "/data/v1/projects/" + E(choice.ProjectId);
        using var item = await Api(prefix + "/items/" + E(itemId), ct);
        var i = item.RootElement.GetProperty("data");
        if (expectedName.EndsWith(".source.csv",StringComparison.Ordinal) && Text(i.GetProperty("attributes"),"displayName").EndsWith(".inp",StringComparison.OrdinalIgnoreCase))
            throw Invalid("INP sources are not supported in Phase 3A. Select a CSV publication.");
        if (Text(i,"id") != itemId || Text(i,"type") != "items" ||
            Relation(i,"parent","folders") != choice.FolderId ||
            Text(i.GetProperty("attributes"),"displayName") != expectedName)
            throw Invalid("The file was moved, renamed or belongs to a different folder. Select a matching publication.");
        using var version = await Api(prefix + "/versions/" + E(versionId), ct);
        var v = version.RootElement.GetProperty("data");
        if (Text(v,"id") != versionId || Text(v,"type") != "versions" || Relation(v,"item","items") != itemId)
            throw Invalid("The exact version does not belong to the recorded item.");
        return Relation(v,"storage","objects");
    }
    private static void RejectDuplicateProperties(JsonElement element)
    {
        if(element.ValueKind==JsonValueKind.Object)
        {
            var names=new HashSet<string>(StringComparer.Ordinal);
            foreach(var property in element.EnumerateObject())
            {
                if(!names.Add(property.Name)) throw Invalid("Ambiguous duplicate publication properties.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if(element.ValueKind==JsonValueKind.Array)
            foreach(var child in element.EnumerateArray()) RejectDuplicateProperties(child);
    }
    public static bool IsSupportedStorageUrl(Uri uri) =>
        uri.Scheme == "https" && uri.Port == 443 && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        Regex.IsMatch(uri.DnsSafeHost,
            @"^(?:[a-z0-9][a-z0-9.-]*\.)?s3(?:[.-][a-z0-9-]+)?\.amazonaws\.com$", RegexOptions.CultureInvariant);
    private async Task Download(string storageId, Stream output, long limit, CancellationToken ct)
    {
        const string prefix = "urn:adsk.objects:os.object:";
        if (!storageId.StartsWith(prefix, StringComparison.Ordinal)) throw Invalid("Unsupported Autodesk storage identity.");
        var parts = storageId[prefix.Length..].Split('/', 2);
        if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace)) throw Invalid("Incomplete storage identity.");
        using var signed = await Api("/oss/v2/buckets/" + E(parts[0]) + "/objects/" +
            E(Uri.UnescapeDataString(parts[1])) + "/signeds3download?useCdn=false", ct);
        if (Text(signed.RootElement,"status") != "complete")
            throw Invalid("The source is not ready for a complete download. Retry later.");
        if (!Uri.TryCreate(Text(signed.RootElement,"url",16384), UriKind.Absolute, out var uri) || !IsSupportedStorageUrl(uri))
            throw Invalid("Unsupported download host. No source was downloaded.");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await storage.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != System.Net.HttpStatusCode.OK)
            throw new AutodeskException("storage_download_failed", $"Source download failed (HTTP {(int)response.StatusCode}). Retry the selected version.");
        await Copy(response, output, limit, ct);
    }
    public static async Task<long> Copy(HttpResponseMessage response, Stream output, long limit, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > limit) throw Invalid("Download exceeds the allowed size.");
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[65536]; long total = 0;
        while (true)
        {
            int count = await input.ReadAsync(buffer, ct);
            if (count == 0) break;
            total += count;
            if (total > limit) throw Invalid("Download exceeds the allowed size.");
            await output.WriteAsync(buffer.AsMemory(0,count), ct);
        }
        if (total == 0 || (response.Content.Headers.ContentLength is long expected && expected != total))
            throw Invalid("Download is empty or incomplete.");
        return total;
    }
    public async Task<DownloadResult> RunAsync(DownloadRequest request, Action<string> progress, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.ClientId) || string.IsNullOrWhiteSpace(request.UserId))
            throw Invalid("A live account-bound request is required.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5)); ct = timeout.Token;
        var c = request.Choice;
        var id = Guid.NewGuid();
        var requestRoot = Path.Combine(root, request.RequestId.ToString("D"));
        var pending = Path.Combine(requestRoot, id.ToString("D") + ".partial");
        var completed = Path.Combine(requestRoot, id.ToString("D"));
        Directory.CreateDirectory(pending);
        try
        {
            progress("Reading the exact publication-record version...");
            var recordStorage = await Resolve(c, c.ItemId, c.VersionId, c.ItemName, ct);
            using var recordBytes = new MemoryStream();
            await Download(recordStorage, recordBytes, MaxRecordBytes, ct);
            using var record = JsonDocument.Parse(recordBytes.ToArray());
            var r = record.RootElement;
            RejectDuplicateProperties(r);
            if(Text(r,"conversionMethod") != "v4") throw Invalid("Unsupported publication conversion contract.");
            if (Text(r,"schemaVersion") != "1.0" || !Guid.TryParse(Text(r,"packageId"),out var packageId) || packageId == Guid.Empty ||
                !Guid.TryParse(Text(r,"requestId"),out var exportId) || exportId == Guid.Empty)
                throw Invalid("Unsupported publication schema or package identity.");
            var model = Text(r,"modelName");
            if (model.Length > 80 || model.Any(x => !char.IsAsciiLetterOrDigit(x) && x != '_' && x != '-')
                || c.ItemName != model + ".publication.json") throw Invalid("Publication name does not match its record.");
            var target = r.GetProperty("target");
            if (Text(target,"hubId") != c.HubId || Text(target,"projectId") != c.ProjectId || Text(target,"folderId") != c.FolderId)
                throw Invalid("Moved or cross-project publication packages are not supported.");
            var source = r.GetProperty("source"); var viewable = r.GetProperty("viewable");
            string sourceItem = Text(source,"itemId"), sourceVersion = Text(source,"versionId"), hash = Text(source,"sha256");
            if (!Regex.IsMatch(hash, "^[a-fA-F0-9]{64}$") || !Regex.IsMatch(Text(viewable,"sha256"), "^[a-fA-F0-9]{64}$") ||
                sourceItem == c.ItemId || sourceItem == Text(viewable,"itemId") || Text(viewable,"itemId") == c.ItemId)
                throw Invalid("Invalid or ambiguous source/viewable identities or checksums.");
            progress("Checking source and viewable associations. Only CSV sources are supported in this step...");
            // INP, renamed and moved sources cannot match the required CSV filename.
            var sourceStorage = await Resolve(c, sourceItem, sourceVersion, model + ".source.csv", ct);
            _ = await Resolve(c, Text(viewable,"itemId"), Text(viewable,"versionId"), model + ".viewable.ifc", ct);
            progress("Downloading source CSV (maximum 64 MiB)...");
            var sourcePath = Path.Combine(pending,"source.csv");
            await using (var file = new FileStream(sourcePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,65536,true))
                await Download(sourceStorage,file,MaxSourceBytes,ct);
            progress("Verifying source SHA-256...");
            string actual;
            await using (var file = File.OpenRead(sourcePath)) actual = Convert.ToHexString(await SHA256.HashDataAsync(file,ct));
            if (!actual.Equals(hash,StringComparison.OrdinalIgnoreCase)) throw Invalid("Source checksum mismatch. The package was not accepted.");
            var result = new DownloadResult(id,packageId,model,sourceItem,sourceVersion,actual,new FileInfo(sourcePath).Length);
            await File.WriteAllBytesAsync(Path.Combine(pending,"publication.json"),recordBytes.ToArray(),ct);
            await File.WriteAllTextAsync(Path.Combine(pending,"manifest.json"),JsonSerializer.Serialize(new {
                schemaVersion="1.0", request, result, downloadedAt=DateTimeOffset.UtcNow,
                state="Downloaded", importEnabled=false, approval="Not verified"
            },JsonOptions.Value),ct);
            ct.ThrowIfCancellationRequested();
            Directory.Move(pending,completed);
            return result;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw Invalid("Malformed publication or Autodesk metadata. No source package was accepted."); }
        finally
        {
            // Only generated files in this invocation's exact staging directory are cleaned.
            foreach(var name in new[]{"source.csv","publication.json","manifest.json"})
                if(File.Exists(Path.Combine(pending,name))) File.Delete(Path.Combine(pending,name));
            if(Directory.Exists(pending)) Directory.Delete(pending);
        }
    }
}
