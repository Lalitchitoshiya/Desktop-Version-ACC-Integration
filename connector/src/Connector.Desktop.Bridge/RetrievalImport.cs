using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Connector.Desktop.Bridge;

public sealed record ImportPreflightReply(Guid JobId,string PlanHash,string SourceHash,TargetSnapshot Target,string[] Blockers);
public sealed record ImportClaimRequest(Guid JobId,string PlanHash,string SourceHash,TargetSnapshot Target);
public sealed record ImportOutcome(Guid JobId,Guid ClaimId,string State,Dictionary<string,int>? Created,Dictionary<string,int>? Verified,int Rows,string? Message,Dictionary<string,int>? Reused=null);
public sealed record ImportJob(Guid JobId,Guid RequestId,Guid DownloadId,string UserId,string ClientId,Guid BootId,
    string PlanJson,string PlanHash,string SourceHash,string SourceVersionId,TargetIdentity Target,string UnitsEvidence,string CrsEvidence,
    string State,DateTimeOffset ExpiresAt,Guid? ClaimId=null,bool CancelRequested=false,string[]? Blockers=null,ImportOutcome? Result=null);

public sealed partial class RetrievalInbox
{
    private readonly Guid importBoot=Guid.NewGuid();
    private string ImportDirectory=>Path.Combine(workspace.Root,"imports");
    private string ImportPath(Guid id)=>Path.Combine(ImportDirectory,id.ToString("D")+".json");
    private async Task<ImportJob?> ReadJob(Guid id,CancellationToken ct)
    {
        if(!File.Exists(ImportPath(id)))return null;
        var j=JsonSerializer.Deserialize<ImportJob>(await File.ReadAllTextAsync(ImportPath(id),ct),ExportInbox.Json)
            ?? throw new ExportRejectedException(409,"invalid_import_journal","Import journal unreadable; do not retry import.");
        if(j.RequestId!=id)throw new ExportRejectedException(409,"invalid_import_journal","Import journal identity mismatch.");
        return j;
    }
    private async Task WriteJob(ImportJob job,CancellationToken ct)
    {
        Directory.CreateDirectory(ImportDirectory);
        var temp=ImportPath(job.RequestId)+".partial";
        await using(var file=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,65536,FileOptions.WriteThrough))
        {
            await JsonSerializer.SerializeAsync(file,job,ExportInbox.Json,ct);
            await file.FlushAsync(ct);file.Flush(true);
        }
        File.Move(temp,ImportPath(job.RequestId),true);
    }
    private static bool Terminal(string state)=>state is "Committed" or "RolledBack" or "FailedBeforeWrite" or "OutcomeUnknown" or "Cancelled" or "Blocked";
    private static ExportRejectedException ImportError(string text)=>new(409,"import_blocked",text);
    private async Task<RetrievalReceipt> ImportReceipt(Guid id,string? owner,CancellationToken ct)
    {
        var r=await ReadAsync(id,ct) ?? throw ImportError("Retrieval request not found.");
        if(owner is not null && r.Intent.ClientInstanceId!=owner)throw new ExportRejectedException(403,"wrong_owner","Request belongs to another Ruby invocation.");
        Validate(r.Intent);
        if(r.State=="Cancelled" || r.Download is null || r.Selection is null)throw ImportError("Select and download a source first.");
        return r;
    }
    private async Task<ImportJob> ActiveJob(Guid id,Guid jobId,string owner,CancellationToken ct)
    {
        var r=await ImportReceipt(id,owner,ct);
        var j=await ReadJob(id,ct) ?? throw ImportError("No import job.");
        if(j.JobId!=jobId || j.BootId!=importBoot || j.DownloadId!=r.Download!.DownloadId ||
            j.UserId!=r.Selection!.UserId || j.ClientId!=r.Selection.ClientId || j.SourceHash!=r.Download.Sha256)
            throw ImportError("Import context changed or connector restarted. No replay is allowed.");
        return j;
    }
    public async Task<byte[]> VerifiedSourceAsync(Guid id,CancellationToken ct)
    {
        var r=await GetForDesktopAsync(id,ct);
        var source=r.Download ?? throw ImportError("Download a verified source first.");
        var path=Path.Combine(workspace.Root,"downloads",id.ToString("D"),source.DownloadId.ToString("D"),"source.csv");
        await using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length!=source.Bytes || input.Length<=0 || input.Length>64L*1024*1024)throw ImportError("Source size changed.");
        var bytes=new byte[(int)input.Length];await input.ReadExactlyAsync(bytes,ct);
        if(Convert.ToHexString(SHA256.HashData(bytes))!=source.Sha256)throw ImportError("Source checksum changed. Download again.");
        return bytes;
    }
    public async Task<ImportJob> PrepareImportAsync(Guid id,string user,string client,string units,string crs,TargetSnapshot target,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(units)||string.IsNullOrWhiteSpace(crs)||units.Length>512||crs.Length>512||
            units.Any(char.IsControl)||crs.Any(char.IsControl))throw ImportError("Provide verified native-unit and source/target CRS evidence.");
        var bytes=await VerifiedSourceAsync(id,ct);
        var plan=await Task.Run(()=>TypedCsvPreflight.Build(bytes,true),ct);
        if(plan.State!="PreflightPassed")throw ImportError("Source preflight has blockers. Resolve unsupported content before import.");
        var json=JsonSerializer.Serialize(plan,ExportInbox.Json);
        if(Encoding.UTF8.GetByteCount(json)>32*1024*1024)throw ImportError("Typed plan exceeds 32 MiB.");
        await gate.WaitAsync(ct);
        try
        {
            var r=await ImportReceipt(id,null,ct);
            if(r.Selection!.UserId!=user||r.Selection.ClientId!=client || r.Download!.Sha256!=plan.SourceSha256)throw ImportError("Account or source changed.");
            ValidateTarget(r.Intent.InitialTarget,target);
            var old=await ReadJob(id,ct);
            if(old?.ClaimId is not null)
                throw ImportError("This request has a claimed or completed import. Do not repeat it.");
            var j=new ImportJob(Guid.NewGuid(),id,r.Download!.DownloadId,user,client,importBoot,json,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))),plan.SourceSha256,r.Download.SourceVersionId,
                target.Identity!,units,crs,"Preflighting",DateTimeOffset.UtcNow.AddMinutes(2));
            await WriteJob(j,ct);return j;
        }
        finally{gate.Release();}
    }
    public async Task<ImportJob?> GetImportAsync(Guid id,string? owner,CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var receipt=await ReadAsync(id,ct)??throw ImportError("Retrieval request missing.");
            Validate(receipt.Intent);
            if(owner is not null && owner!=receipt.Intent.ClientInstanceId)throw new ExportRejectedException(403,"wrong_owner","Request belongs to another Ruby invocation.");
            var j=await ReadJob(id,ct);
            if(j is null)return null;
            if(j.BootId!=importBoot && !Terminal(j.State))
            {
                j=j with {State=j.State=="Claimed"?"OutcomeUnknown":"Cancelled",CancelRequested=true};
                await WriteJob(j,ct);
            }
            if(j.ExpiresAt<=DateTimeOffset.UtcNow && j.State is "Preflighting" or "Ready" or "Confirmed")
            {j=j with {State="Cancelled",CancelRequested=true};await WriteJob(j,ct);}
            return j;
        }
        finally{gate.Release();}
    }
    public async Task<byte[]> ImportPayloadAsync(Guid id,Guid jobId,string owner,bool plan,CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var j=await ActiveJob(id,jobId,owner,ct);
            if(j.CancelRequested || j.ExpiresAt<=DateTimeOffset.UtcNow || j.State is not ("Preflighting" or "Ready" or "Confirmed"))
                throw ImportError("Source/plan delivery is not enabled for this job.");
            if(plan)return Encoding.UTF8.GetBytes(j.PlanJson);
        }
        finally{gate.Release();}
        var bytes=await VerifiedSourceAsync(id,ct);
        await gate.WaitAsync(ct);
        try{_=await ActiveJob(id,jobId,owner,ct);return bytes;}finally{gate.Release();}
    }
    public async Task SubmitImportPreflightAsync(Guid id,string owner,ImportPreflightReply reply,CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var j=await ActiveJob(id,reply.JobId,owner,ct);
            if(j.State!="Preflighting"||j.CancelRequested||j.ExpiresAt<=DateTimeOffset.UtcNow||
                j.PlanHash!=reply.PlanHash||j.SourceHash!=reply.SourceHash||reply.Blockers is null ||
                reply.Blockers.Length>128 || reply.Blockers.Any(x=>x is null||x.Length>512))throw ImportError("Preflight context expired or changed.");
            var r=await ImportReceipt(id,owner,ct);ValidateTarget(r.Intent.InitialTarget,reply.Target);
            if(reply.Target.Identity!=j.Target)throw ImportError("Target changed.");
            await WriteJob(j with {State=reply.Blockers.Length==0?"Ready":"Blocked",Blockers=reply.Blockers,ExpiresAt=DateTimeOffset.UtcNow.AddMinutes(2)},ct);
        }
        finally{gate.Release();}
    }
    public async Task ConfirmImportAsync(Guid id,Guid jobId,string user,string client,TargetSnapshot target,CancellationToken ct)
    {
        _=await VerifiedSourceAsync(id,ct);
        await gate.WaitAsync(ct);
        try
        {
            var r=await ImportReceipt(id,null,ct);var j=await ReadJob(id,ct)??throw ImportError("Preflight missing.");
            if(j.JobId!=jobId||j.BootId!=importBoot||j.State!="Ready"||j.ExpiresAt<=DateTimeOffset.UtcNow||
                j.UserId!=user||j.ClientId!=client||r.Selection!.UserId!=user||r.Download!.DownloadId!=j.DownloadId)throw ImportError("Preflight expired or source/account changed.");
            ValidateTarget(r.Intent.InitialTarget,target);
            if(target.Identity!=j.Target)throw ImportError("Target changed.");
            await WriteJob(j with {State="Confirmed",ExpiresAt=DateTimeOffset.UtcNow.AddMinutes(2)},ct);
        }
        finally{gate.Release();}
    }
    public async Task<(bool Execute,Guid? ClaimId)> ClaimImportAsync(Guid id,string owner,ImportClaimRequest claim,CancellationToken ct)
    {
        _=await VerifiedSourceAsync(id,ct);
        await gate.WaitAsync(ct);
        try
        {
            var j=await ActiveJob(id,claim.JobId,owner,ct);
            if(j.PlanHash!=claim.PlanHash||j.SourceHash!=claim.SourceHash)throw ImportError("Plan/source binding differs.");
            if(j.ClaimId is not null)return(false,j.ClaimId); // Never issue a second execute grant.
            if(j.State!="Confirmed"||j.CancelRequested||j.ExpiresAt<=DateTimeOffset.UtcNow)throw ImportError("Import has not been confirmed or confirmation expired.");
            var r=await ImportReceipt(id,owner,ct);ValidateTarget(r.Intent.InitialTarget,claim.Target);
            if(claim.Target.Identity!=j.Target)throw ImportError("Active target changed.");
            // Hold a durable target lock across requests, including uncertain earlier outcomes.
            foreach(var path in Directory.EnumerateFiles(ImportDirectory,"*.json"))
            {
                var other=JsonSerializer.Deserialize<ImportJob>(await File.ReadAllTextAsync(path,ct),ExportInbox.Json);
                if(other is not null && other.RequestId!=id && other.Target==j.Target && other.State is "Claimed" or "OutcomeUnknown")
                    throw ImportError("Another import has an unresolved outcome for this target. Reconcile before proceeding.");
            }
            j=j with {State="Claimed",ClaimId=Guid.NewGuid()};
            await WriteJob(j,ct);return(true,j.ClaimId);
        }
        finally{gate.Release();}
    }
    public async Task SubmitImportResultAsync(Guid id,string owner,ImportOutcome result,CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            _=await ImportReceipt(id,owner,ct);
            var j=await ReadJob(id,ct)??throw ImportError("No import claim.");
            if(j.JobId!=result.JobId||j.ClaimId is null||j.ClaimId!=result.ClaimId)throw ImportError("Result does not match durable claim.");
            if(j.Result is not null)
            {
                if(JsonSerializer.Serialize(j.Result,ExportInbox.Json)!=JsonSerializer.Serialize(result,ExportInbox.Json))throw ImportError("Conflicting result rejected.");
                return;
            }
            if(j.State is not ("Claimed" or "OutcomeUnknown")||result.State is not ("Committed" or "RolledBack" or "FailedBeforeWrite" or "OutcomeUnknown") ||
                result.Message?.Length>512)throw ImportError("Invalid import outcome.");
            if(result.State=="Committed")
            {
                var p=JsonSerializer.Deserialize<ImportPlan>(j.PlanJson,ExportInbox.Json)!;
                var expected=p.Rows.GroupBy(x=>x.Table).ToDictionary(x=>x.Key,x=>x.Count());
                bool Matches(Dictionary<string,int>? actual)=>actual is not null && actual.Count==expected.Count && expected.All(x=>actual.GetValueOrDefault(x.Key)==x.Value);
                if(result.Rows!=p.Rows.Length||result.Rows<=0||!Matches(result.Verified)||result.Created is null ||
                    result.Created.Any(x=>x.Value<0 || !expected.ContainsKey(x.Key)) ||
                    (result.Reused?.Any(x=>x.Value<0 || x.Key is not ("wn_valve_curve" or "wn_prd_curve") || !expected.ContainsKey(x.Key)) ?? false) ||
                    expected.Any(x=>(long)result.Created.GetValueOrDefault(x.Key)+(result.Reused?.GetValueOrDefault(x.Key) ?? 0)!=x.Value))throw ImportError("Committed result has inconsistent verified counts.");
            }
            await WriteJob(j with {State=result.State,Result=result},ct);
        }
        finally{gate.Release();}
    }
    public async Task MarkImportUnknownAsync(Guid id,CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var j=await ReadJob(id,ct);
            if(j?.State=="Claimed")await WriteJob(j with {State="OutcomeUnknown",CancelRequested=true},ct);
        }
        finally{gate.Release();}
    }
    public async Task CancelImportAsync(Guid id,CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var j=await ReadJob(id,ct);
            if(j is not null&&!Terminal(j.State))await WriteJob(j with {CancelRequested=true,State=j.State=="Claimed"?"Claimed":"Cancelled"},ct);
        }
        finally{gate.Release();}
    }
    private async Task GuardImportMutation(Guid id,CancellationToken ct)
    {
        var j=await ReadJob(id,ct);
        if(j is null)return;
        if(j.ClaimId is not null)throw ImportError("An import was claimed for this request; do not change/retry its source.");
        if(!Terminal(j.State))await WriteJob(j with {State="Cancelled",CancelRequested=true},ct);
    }
}
