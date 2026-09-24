using System.Diagnostics;
using System.Text.Json;

namespace Connector.Desktop.Bridge;

// TargetHandle is diagnostic within one Ruby invocation, NOT stable import authorization.
public sealed record RetrievalIntent(Guid RequestId, string ClientInstanceId, int ProcessId,
    int WindowsSessionId, string NetworkName, string TargetHandle, string SourceToolVersion, TargetSnapshot? InitialTarget = null);
public sealed record RetrievalSelection(string ClientId, string UserId, string HubId, string ProjectId,
    string FolderId, string ItemId, string VersionId, string ItemName, int? VersionNumber, string? CreatedAt);
public sealed record RetrievedSource(Guid DownloadId, Guid PackageId, string ModelName, string SourceItemId, string SourceVersionId, string Sha256, long Bytes);
public sealed record RetrievalReceipt(RetrievalIntent Intent, DateTimeOffset CreatedAt,
    string State, bool ImportEnabled = false, bool TargetVerified = false, RetrievalSelection? Selection = null, RetrievedSource? Download = null, TargetReview? TargetReview = null);

public sealed partial class RetrievalInbox(LocalWorkspace workspace)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private string DirectoryPath => Path.Combine(workspace.Root, "retrievals");
    public event Action<RetrievalReceipt>? Received;
    public const int MaxIntentBytes = 16384;

    private static void Validate(RetrievalIntent intent)
    {
        bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) &&
            value.Length <= max && !value.Any(char.IsControl);
        if (intent.RequestId == Guid.Empty || !Text(intent.ClientInstanceId, 128) ||
            !Text(intent.NetworkName, 256) || !Text(intent.TargetHandle, 128) ||
            !Text(intent.SourceToolVersion, 128) || intent.ProcessId <= 0)
            throw new ExportRejectedException(400, "invalid_retrieval", "Provide a valid WS Pro request and target description.");
        if (intent.WindowsSessionId != Process.GetCurrentProcess().SessionId)
            throw new ExportRejectedException(403, "wrong_session", "The request belongs to another Windows session.");
        try
        {
            using var process = Process.GetProcessById(intent.ProcessId);
            if (process.SessionId != intent.WindowsSessionId || process.HasExited)
                throw new ExportRejectedException(403, "wrong_process", "The requesting process is unavailable in this session.");
        }
        catch (ArgumentException) { throw new ExportRejectedException(403, "wrong_process", "The requesting process is no longer running."); }
        catch (System.ComponentModel.Win32Exception) { throw new ExportRejectedException(403, "wrong_process", "Cannot verify the requesting Windows process."); }
    }

    private string PathFor(Guid id) => Path.Combine(DirectoryPath, id.ToString("D") + ".json");
    private async Task<RetrievalReceipt?> ReadAsync(Guid id, CancellationToken ct)
    {
        var path = PathFor(id);
        if (!File.Exists(path)) return null;
        try
        {
            var record = JsonSerializer.Deserialize<RetrievalReceipt>(await File.ReadAllTextAsync(path, ct), ExportInbox.Json);
            if (record is null || record.Intent.RequestId != id || record.ImportEnabled || record.TargetVerified ||
                record.State is not ("HandoffOnly" or "PublicationSelected" or "Downloaded" or "Cancelled"))
                throw new JsonException();
            return record;
        }
        catch (JsonException) { throw new ExportRejectedException(409, "invalid_retrieval_record", "Saved request is unreadable; create a fresh request."); }
    }
    private async Task SaveAsync(RetrievalReceipt record, CancellationToken ct)
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = PathFor(record.Intent.RequestId);
        await File.WriteAllTextAsync(path + ".partial", JsonSerializer.Serialize(record, ExportInbox.Json), ct);
        File.Move(path + ".partial", path, true);
    }
    public async Task<RetrievalReceipt> RegisterAsync(RetrievalIntent intent, CancellationToken ct)
    {
        Validate(intent);
        await gate.WaitAsync(ct);
        RetrievalReceipt record;
        bool created = false;
        try
        {
            var existing = await ReadAsync(intent.RequestId, ct);
            if (existing is not null)
            {
                if (JsonSerializer.Serialize(existing.Intent, ExportInbox.Json) != JsonSerializer.Serialize(intent, ExportInbox.Json))
                    throw new ExportRejectedException(409, "retrieval_conflict", "This request ID already belongs to a different intent.");
                return existing;
            }
            record = new(intent, DateTimeOffset.UtcNow, "HandoffOnly");
            await SaveAsync(record, ct);
            created = true;
        }
        finally { gate.Release(); }
        if (created) Received?.Invoke(record);
        return record;
    }
    public async Task<RetrievalReceipt> FindAsync(Guid id, string clientInstance, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var record = await ReadAsync(id, ct) ??
                throw new ExportRejectedException(404, "retrieval_not_found", "No retrieval request with this ID.");
            if (record.Intent.ClientInstanceId != clientInstance)
                throw new ExportRejectedException(403, "wrong_owner", "This request belongs to another WS Pro invocation.");
            Validate(record.Intent);
            return record;
        }
        finally { gate.Release(); }
    }
    public async Task<RetrievalReceipt> GetForDesktopAsync(Guid id, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var record = await ReadAsync(id, ct) ??
                throw new ExportRejectedException(404, "retrieval_not_found", "No retrieval request with this ID.");
            Validate(record.Intent);
            if (record.State == "Cancelled") throw new ExportRejectedException(409, "retrieval_cancelled", "Run Load from ACC again to create a new request.");
            return record;
        }
        finally { gate.Release(); }
    }
    public async Task SetSelectionAsync(Guid id, RetrievalSelection? selection, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var record = await ReadAsync(id, ct) ??
                throw new ExportRejectedException(404, "retrieval_not_found", "No retrieval request with this ID.");
            Validate(record.Intent);
            if (record.State == "Cancelled") throw new ExportRejectedException(409, "retrieval_cancelled", "This request was closed.");
            if (selection is not null && new[] { selection.ClientId, selection.UserId, selection.HubId,
                selection.ProjectId, selection.FolderId, selection.ItemId, selection.VersionId, selection.ItemName }
                .Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 2048 || x.Any(char.IsControl)))
                throw new ExportRejectedException(400, "invalid_selection", "Invalid publication selection.");
            await GuardImportMutation(id,ct);
            await SaveAsync(record with { Selection = selection, Download = null, TargetReview = null, State = selection is null ? "HandoffOnly" : "PublicationSelected" }, ct);
        }
        finally { gate.Release(); }
    }
    public async Task SetDownloadedAsync(Guid id, RetrievalSelection selection, RetrievedSource download, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var record = await ReadAsync(id,ct) ?? throw new ExportRejectedException(404,"retrieval_not_found","Request unavailable.");
            Validate(record.Intent);
            if(record.State != "PublicationSelected" || record.Selection != selection)
                throw new ExportRejectedException(409,"stale_selection","Selection changed. Select and download again.");
            await SaveAsync(record with { State="Downloaded", Download=download, TargetReview=null },ct);
        }
        finally { gate.Release(); }
    }
    // Called only by the trusted local WPF controller. No mutation/import capability exists.
    public async Task CancelAsync(Guid id, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var record = await ReadAsync(id, ct) ??
                throw new ExportRejectedException(404, "retrieval_not_found", "No retrieval request with this ID.");
            var job=await ReadJob(id,ct);
            if(job?.ClaimId is not null)
            {
                if(!Terminal(job.State))await WriteJob(job with {CancelRequested=true},ct);
                return;
            }
            await GuardImportMutation(id,ct);
            if (record.State != "Cancelled") await SaveAsync(record with { State = "Cancelled", TargetReview = null }, ct);
        }
        finally { gate.Release(); }
    }
}
