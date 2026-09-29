using System.Security.Cryptography;
using System.Text.Json;

namespace Connector.Desktop.Bridge;

public sealed record TargetIdentity(string DatabaseGuid, string NetworkType, long NetworkId);
public sealed record TargetTable(string Name, long? Rows, string? CurveFingerprint = null);
public sealed record TargetSnapshot(TargetIdentity? Identity, TargetTable[] Tables, string[] Errors, ModelContext? Context = null);
public sealed record TargetChallenge(Guid CheckId, Guid DownloadId, DateTimeOffset ExpiresAt);
public sealed record TargetReply(Guid CheckId, Guid DownloadId, TargetSnapshot Snapshot);
public sealed record TargetReview(TargetIdentity Identity, Guid DownloadId, string SourceVersionId,
    string SourceSha256, DateTimeOffset CheckedAt, DateTimeOffset ExpiresAt, bool Acknowledged, string Scope);

public sealed partial class RetrievalInbox
{
    private sealed record PendingTarget(TargetChallenge Challenge, TaskCompletionSource<TargetSnapshot> Completion);
    private readonly Dictionary<Guid,PendingTarget> pendingTargets=[];
    public static void ValidateTarget(TargetSnapshot? baseline, TargetSnapshot? current)
    {
        static void Inspect(TargetSnapshot? s)
        {
            if(s?.Identity is null || !Guid.TryParse(s.Identity.DatabaseGuid,out var guid) || guid==Guid.Empty ||
                s.Identity.NetworkId<=0 || string.IsNullOrWhiteSpace(s.Identity.NetworkType) ||
                s.Identity.NetworkType.Length>128 || s.Errors is null || s.Errors.Length!=0 || s.Tables is null ||
                s.Tables.Length is <2 or >512)
                throw new ExportRejectedException(409,"target_unverified","Cannot establish target identity or inspect every table. Run Load from ACC again and review the Ruby diagnostic.");
            var names=new HashSet<string>(StringComparer.Ordinal);
            foreach(var t in s.Tables)
                if(t is null || string.IsNullOrWhiteSpace(t.Name) || t.Name.Length>128 || !names.Add(t.Name) ||
                    t.Rows is null || t.Rows<0)
                    throw new ExportRejectedException(409,"target_unreadable","A target table is missing, duplicated or unreadable.");
            if(!names.Contains("wn_node") || !names.Contains("wn_pipe"))
                throw new ExportRejectedException(409,"unsupported_target","Open a WS Pro model network containing the expected table schema.");
        }
        Inspect(baseline); Inspect(current);
        if(baseline!.Identity != current!.Identity ||
            !baseline.Tables.Select(x=>x.Name).Order().SequenceEqual(current.Tables.Select(x=>x.Name).Order()))
            throw new ExportRejectedException(409,"target_changed","The active database, network or table schema changed. Run Load from ACC again.");
        foreach(var t in current.Tables.Where(x=>x.Rows>0 && x.Name is "wn_valve_curve" or "wn_prd_curve"))
        {
            var original=baseline.Tables.Single(x=>x.Name==t.Name);
            if(t.CurveFingerprint is null || t.CurveFingerprint.Length!=64 || !t.CurveFingerprint.All(Uri.IsHexDigit) || original.Rows!=t.Rows || original.CurveFingerprint!=t.CurveFingerprint)
                throw new ExportRejectedException(409,"target_curves_changed","Existing curve contents are unavailable or changed. Close this request and rerun Load from ACC.");
        }
        if(baseline.Tables.Any(b=>b.Rows>0 && (b.Name is "wn_valve_curve" or "wn_prd_curve") && !current.Tables.Any(t=>t.Name==b.Name && t.Rows==b.Rows && t.CurveFingerprint==b.CurveFingerprint)))
            throw new ExportRejectedException(409,"target_curves_changed","Original target curves changed. Close and rerun Load from ACC.");
        var populated=current.Tables.Where(x=>x.Rows!=0 && x.Name is not ("wn_valve_curve" or "wn_prd_curve")).Select(x=>x.Name+" ("+x.Rows+")").ToArray();
        if(populated.Length>0) throw new ExportRejectedException(409,"target_not_empty",
            "Target is not empty. Populated tables: "+string.Join(", ",populated)+". Existing network objects cannot be overwritten.");
    }
    public async Task<TargetChallenge?> PollTargetAsync(Guid id,string owner,CancellationToken ct)
    {
        _=await FindAsync(id,owner,ct);
        await gate.WaitAsync(ct);
        try {return pendingTargets.TryGetValue(id,out var p) && p.Challenge.ExpiresAt>DateTimeOffset.UtcNow ? p.Challenge : null;}
        finally {gate.Release();}
    }
    public async Task ReplyTargetAsync(Guid id,string owner,TargetReply reply,CancellationToken ct)
    {
        _=await FindAsync(id,owner,ct);
        await gate.WaitAsync(ct);
        try
        {
            if(!pendingTargets.TryGetValue(id,out var p) || p.Challenge.CheckId!=reply.CheckId ||
                p.Challenge.DownloadId!=reply.DownloadId || p.Challenge.ExpiresAt<=DateTimeOffset.UtcNow)
                throw new ExportRejectedException(409,"stale_target_check","Target check expired or belongs to another package.");
            // First answer wins; duplicates cannot replace the observed target.
            p.Completion.TrySetResult(reply.Snapshot);
        }
        finally {gate.Release();}
    }
    public async Task<TargetSnapshot> CheckTargetAsync(Guid id,RetrievalSelection selection,RetrievedSource download,CancellationToken ct)
    {
        var receipt=await GetForDesktopAsync(id,ct);
        if(receipt.Download!=download || receipt.Selection!=selection || receipt.Intent.InitialTarget is null)
            throw new ExportRejectedException(409,"stale_target","Run the updated Ruby action and download/select the source first.");
        var pending=new PendingTarget(new(Guid.NewGuid(),download.DownloadId,DateTimeOffset.UtcNow.AddSeconds(60)),
            new(TaskCreationOptions.RunContinuationsAsynchronously));
        await gate.WaitAsync(ct);
        try
        {
            if(pendingTargets.ContainsKey(id)) throw new ExportRejectedException(409,"target_busy","A target check is already active.");
            pendingTargets[id]=pending;
            await SaveAsync(receipt with { TargetReview=null },ct);
        }
        finally {gate.Release();}
        try
        {
            var snapshot=await pending.Completion.Task.WaitAsync(TimeSpan.FromSeconds(60),ct);
            var latest=await GetForDesktopAsync(id,ct);
            if(latest.Download!=download || latest.Selection!=selection)
                throw new ExportRejectedException(409,"stale_target","Source selection changed during target check.");
            ValidateTarget(receipt.Intent.InitialTarget,snapshot);
            return snapshot;
        }
        catch(TimeoutException)
        { throw new ExportRejectedException(409,"target_timeout","WS Pro did not answer within 60 seconds. Close this request and rerun the updated Load from ACC action."); }
        finally
        {
            await gate.WaitAsync(CancellationToken.None);
            try {pendingTargets.Remove(id);} finally {gate.Release();}
        }
    }
    public async Task AcknowledgeTargetAsync(Guid id,RetrievalSelection selection,RetrievedSource download,
        TargetSnapshot snapshot,CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var record=await ReadAsync(id,ct) ?? throw new ExportRejectedException(404,"retrieval_not_found","Request unavailable.");
            Validate(record.Intent);
            if(record.State!="Downloaded" || record.Selection!=selection || record.Download!=download)
                throw new ExportRejectedException(409,"stale_target","Target/source request changed.");
            ValidateTarget(record.Intent.InitialTarget,snapshot);
            var now=DateTimeOffset.UtcNow;
            var review=new TargetReview(snapshot.Identity!,download.DownloadId,download.SourceVersionId,
                download.Sha256,now,now.AddMinutes(2),true,"Target acknowledgement only; not import authorization");
            await SaveAsync(record with {TargetReview=review},ct);
        }
        finally {gate.Release();}
    }
}
