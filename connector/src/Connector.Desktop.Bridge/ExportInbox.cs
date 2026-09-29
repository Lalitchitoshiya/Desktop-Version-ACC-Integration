using System.Security.Cryptography;
using System.Text.Json;
using Connector.Core.Metadata;

namespace Connector.Desktop.Bridge;

public sealed record ExportIntent(Guid RequestId, string NetworkName, string SourceToolVersion,
    string ClientInstanceId, string FileName, int UnreadableFieldCount = 0);
public sealed record ExportReceipt(ExportIntent Intent, string Sha256, long SizeBytes,
    DateTimeOffset ReceivedAt, string State, ModelMetadata? Metadata, string? ParseError);
public sealed class ExportRejectedException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

public sealed class ExportInbox(LocalWorkspace workspace)
{
    public const long MaxBytes = 64L * 1024 * 1024; // Explicit local Phase 1 limit.
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim gate = new(1, 1);
    public event Action<ExportReceipt>? Received;

    public static void Validate(ExportIntent intent)
    {
        if (intent.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(intent.NetworkName)
            || intent.NetworkName.Length > 256 || string.IsNullOrWhiteSpace(intent.ClientInstanceId)
            || intent.ClientInstanceId.Length > 128 || string.IsNullOrWhiteSpace(intent.SourceToolVersion)
            || intent.SourceToolVersion.Length > 128 || string.IsNullOrWhiteSpace(intent.FileName)
            || intent.FileName.Length > 128 || Path.GetFileName(intent.FileName) != intent.FileName
            || intent.UnreadableFieldCount < 0
            || !new[] { ".csv", ".inp" }.Contains(Path.GetExtension(intent.FileName).ToLowerInvariant()))
            throw new ExportRejectedException(400, "invalid_export",
                "Provide a request ID, network, client instance, source version and CSV/INP filename.");
    }

    public async Task<ExportReceipt> ReceiveAsync(ExportIntent intent, Stream source, CancellationToken ct)
    {
        Validate(intent);
        if (!await gate.WaitAsync(0, ct))
            throw new ExportRejectedException(409, "inbox_busy", "Another export is being inspected. Retry after it finishes.");
        var temporary = Path.Combine(workspace.Exports, $"{Guid.NewGuid():N}.partial");
        try
        {
            long size = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 65536, FileOptions.Asynchronous))
            {
                var buffer = new byte[65536];
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) != 0)
                {
                    size += read;
                    if (size > MaxBytes)
                        throw new ExportRejectedException(413, "export_too_large", "Phase 1 accepts exports up to 64 MiB.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                await output.FlushAsync(ct);
                output.Flush(true);
            }
            if (size == 0) throw new ExportRejectedException(400, "empty_export", "The export is empty.");
            var checksum = Convert.ToHexString(hash.GetHashAndReset());
            var existing = await FindAsync(intent.RequestId, ct);
            if (existing is not null)
            {
                if (existing.Intent != intent || existing.Sha256 != checksum)
                    throw new ExportRejectedException(409, "request_conflict", "This request ID belongs to a different export.");
                // Replenish a missing local staged copy only with the same verified bytes.
                File.Move(temporary, SourcePath(intent.RequestId), overwrite: true);
                Received?.Invoke(existing);
                return existing;
            }
            MetadataResult result;
            await using (var input = File.OpenRead(temporary))
                result = await new WsProMetadataExtractor().ExtractAsync(input, intent.FileName, ct);
            if (result.Metadata is not null)
            {
                result.Metadata.SourceToolVersion = intent.SourceToolVersion;
                if (intent.UnreadableFieldCount > 0)
                    result.Metadata.ParseWarnings.Add($"{intent.UnreadableFieldCount} source field value(s) could not be read by the WS Pro export script.");
            }
            var count = (result.Metadata?.Network.Nodes.Total ?? 0) + (result.Metadata?.Network.Links.Total ?? 0);
            var state = result.ParseError is not null || count == 0 || intent.UnreadableFieldCount > 0 ? "NeedsAttention" : "Inspected";
            var receipt = new ExportReceipt(intent, checksum, size, DateTimeOffset.UtcNow, state, result.Metadata, result.ParseError);
            // No cloud effects exist. If interrupted before the receipt commit, a repeat
            // local request can replace the orphan source; it was never reported completed.
            File.Move(temporary, SourcePath(intent.RequestId), overwrite: true);
            var receiptPath = Path.Combine(workspace.Exports, $"{intent.RequestId:D}.json");
            var receiptTemp = receiptPath + ".partial";
            await using (var output = new FileStream(receiptTemp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(output, receipt, Json, ct);
                await output.FlushAsync(ct);
                output.Flush(true);
            }
            File.Move(receiptTemp, receiptPath, overwrite: true);
            Received?.Invoke(receipt);
            return receipt;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            finally { gate.Release(); }
        }
    }

    private string SourcePath(Guid id) => Path.Combine(workspace.Exports, $"{id:D}.source");

    public async Task<ExportReceipt?> FindAsync(Guid id, CancellationToken ct = default)
    {
        var path = Path.Combine(workspace.Exports, $"{id:D}.json");
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<ExportReceipt>(await File.ReadAllTextAsync(path, ct), Json); }
        catch (JsonException)
        {
            throw new ExportRejectedException(409, "receipt_unreadable",
                "The saved receipt needs recovery. The source has been retained; do not assume inspection completed.");
        }
    }

    public async Task<IReadOnlyList<ExportReceipt>> RecentAsync(CancellationToken ct = default)
    {
        var results = new List<ExportReceipt>();
        foreach (var path in Directory.EnumerateFiles(workspace.Exports, "*.json")
                     .OrderByDescending(File.GetLastWriteTimeUtc).Take(20))
        {
            var receipt = await FindAsync(Guid.Parse(Path.GetFileNameWithoutExtension(path)), ct);
            if (receipt is not null) results.Add(receipt);
        }
        return results;
    }
}
