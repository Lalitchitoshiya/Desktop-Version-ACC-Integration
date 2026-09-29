using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Connector.Desktop.Bridge;

internal static class TargetChecks
{
    public static async Task RunAsync(string evidence)
    {
        var workspace=new LocalWorkspace(Path.Combine(Path.GetFullPath(evidence),"target-"+Guid.NewGuid().ToString("N")));
        var inbox=new RetrievalInbox(workspace); int checks=0;
        var identity=new TargetIdentity(Guid.NewGuid().ToString("D"),"Model Network",12);
        var baseline=new TargetSnapshot(identity,new[]{new TargetTable("wn_node",0),new TargetTable("wn_pipe",0),
            new TargetTable("wn_reservoir",0),new TargetTable("wn_valve",0),new TargetTable("wn_pst",0),
            new TargetTable("wn_curve",0),new TargetTable("wn_control",0)},[]);
        void Check(bool valid,string label){if(!valid)throw new Exception(label);Console.WriteLine("PASS: "+label);checks++;}
        void Reject(TargetSnapshot s,string label)
        {try{RetrievalInbox.ValidateTarget(baseline,s);throw new Exception("Accepted "+label);}catch(ExportRejectedException){Check(true,label);}}
        RetrievalInbox.ValidateTarget(baseline,baseline); Check(true,"Complete empty target accepted");
        foreach(var name in baseline.Tables.Select(x=>x.Name))
            Reject(baseline with {Tables=baseline.Tables.Select(x=>x with {Rows=x.Name==name?1:0}).ToArray()},"Reject nonempty "+name);
        Reject(baseline with {Identity=identity with {NetworkId=13}},"Reject active network change");
        Reject(baseline with {Identity=identity with {DatabaseGuid=Guid.NewGuid().ToString()}},"Reject database change");
        Reject(baseline with {Errors=["Unreadable"]},"Inspection failure cannot pass emptiness");
        Reject(baseline with {Tables=baseline.Tables.Select(x=>x with {Rows=x.Name=="wn_curve"?null:0}).ToArray()},"Unknown table count blocks");
        Reject(baseline with {Tables=baseline.Tables.Skip(1).ToArray()},"Missing schema table blocks");
        Reject(baseline with {Identity=null},"No stable identity blocks");
        var curves=baseline with {Tables=[..baseline.Tables,new TargetTable("wn_valve_curve",6,new string('A',64)),new TargetTable("wn_prd_curve",8,new string('B',64))]};
        RetrievalInbox.ValidateTarget(curves,curves);Check(true,"D5-shaped curve baseline allowed for Ruby content comparison");
        foreach(var changedCurve in new[]{curves with {Tables=curves.Tables.Select(t=>t.Name=="wn_valve_curve"?t with {CurveFingerprint=new string('C',64)}:t).ToArray()},curves with {Tables=curves.Tables.Select(t=>t.Name=="wn_prd_curve"?t with {Rows=0}:t).ToArray()},curves with {Tables=curves.Tables.Select(t=>t.Name=="wn_prd_curve"?t with {CurveFingerprint=null}:t).ToArray()}})
        {try{RetrievalInbox.ValidateTarget(curves,changedCurve);throw new Exception("Curve mutation accepted");}catch(ExportRejectedException){Check(true,"Changed or unverified curve baseline blocks");}}
        var intent=new RetrievalIntent(Guid.NewGuid(),"owner",Environment.ProcessId,
            System.Diagnostics.Process.GetCurrentProcess().SessionId,"Target","temporary","fixture",baseline);
        await inbox.RegisterAsync(intent,default);
        var reconstructed=JsonSerializer.Deserialize<RetrievalIntent>(JsonSerializer.Serialize(intent,ExportInbox.Json),ExportInbox.Json)!;
        Check((await inbox.RegisterAsync(reconstructed,default)).Intent.RequestId==intent.RequestId,"Structured intent retry remains idempotent");
        var selection=new RetrievalSelection("client","user","hub","project","folder","record","version","D1.publication.json",1,null);
        var source=new RetrievedSource(Guid.NewGuid(),Guid.NewGuid(),"D1","item","source-v2",new string('A',64),42);
        await inbox.SetSelectionAsync(intent.RequestId,selection,default);
        await inbox.SetDownloadedAsync(intent.RequestId,selection,source,default);
        await using var bridge=new DesktopBridge(workspace,new ExportInbox(workspace),inbox);
        await bridge.StartAsync();
        using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri(bridge.Session.Url)};
        http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",bridge.Session.Token);
        var route="/desktop/v1/retrievals/"+intent.RequestId+"/target-check";
        using(var denied=await http.GetAsync(route))Check(denied.StatusCode==HttpStatusCode.Forbidden,"Wrong owner cannot poll target challenge");
        http.DefaultRequestHeaders.Add("X-Client-Instance","owner");
        var waiting=inbox.CheckTargetAsync(intent.RequestId,selection,source,default);
        TargetChallenge? challenge=null;
        for(int n=0;n<100 && challenge is null;n++){challenge=await inbox.PollTargetAsync(intent.RequestId,"owner",default);if(challenge is null)await Task.Delay(10);}
        Check(challenge is not null,"Fresh challenge issued for exact downloaded package");
        async Task<HttpStatusCode> Post(TargetReply reply)
        {using var response=await http.PostAsync(route,new StringContent(JsonSerializer.Serialize(reply,ExportInbox.Json),Encoding.UTF8,"application/json"));return response.StatusCode;}
        Check(await Post(new(Guid.NewGuid(),source.DownloadId,baseline))==HttpStatusCode.Conflict,"Wrong nonce rejected");
        Check(await Post(new(challenge!.CheckId,Guid.NewGuid(),baseline))==HttpStatusCode.Conflict,"Wrong download binding rejected");
        Check(await Post(new(challenge.CheckId,source.DownloadId,baseline))==HttpStatusCode.OK,"Owner report accepted");
        var checkedTarget=await waiting;
        await inbox.AcknowledgeTargetAsync(intent.RequestId,selection,source,checkedTarget,default);
        var receipt=await inbox.GetForDesktopAsync(intent.RequestId,default);
        Check(receipt.TargetReview?.Acknowledged==true && !receipt.ImportEnabled && !receipt.TargetVerified,
            "Acknowledgement persists but never authorizes import");
        Check(receipt.TargetReview!.SourceSha256==source.Sha256 && receipt.TargetReview.ExpiresAt>receipt.TargetReview.CheckedAt,
            "Acknowledgement binds source checksum and expiration");
        Check(await inbox.PollTargetAsync(intent.RequestId,"owner",default) is null,"Completed challenge is not replayed");
        await inbox.SetSelectionAsync(intent.RequestId,selection,default);
        Check((await inbox.GetForDesktopAsync(intent.RequestId,default)).TargetReview is null,"Selection change invalidates target acknowledgement");
        await inbox.SetDownloadedAsync(intent.RequestId,selection,source,default);
        using var stop=new CancellationTokenSource();
        var cancelled=inbox.CheckTargetAsync(intent.RequestId,selection,source,stop.Token);
        await Task.Delay(30);stop.Cancel();
        try{await cancelled;throw new Exception("Cancellation ignored");}catch(OperationCanceledException){Check(true,"Cancelled target wait ends without authorization");}
        Check(await inbox.PollTargetAsync(intent.RequestId,"owner",default) is null,"Cancellation removes challenge");
        using(var oversized=await http.PostAsync(route,new StringContent(new string('x',65537),Encoding.UTF8,"application/json")))
            Check(oversized.StatusCode==HttpStatusCode.RequestEntityTooLarge,"Oversized target report rejected");
        var changed=inbox.CheckTargetAsync(intent.RequestId,selection,source,default);
        challenge=null;
        for(int n=0;n<100 && challenge is null;n++){challenge=await inbox.PollTargetAsync(intent.RequestId,"owner",default);if(challenge is null)await Task.Delay(10);}
        await inbox.CancelAsync(intent.RequestId,default);
        await Post(new(challenge!.CheckId,source.DownloadId,baseline));
        try{await changed;throw new Exception("Closed target accepted");}catch(ExportRejectedException){Check(true,"Closed request cannot pass target check");}
        Console.WriteLine(checks+" target checks passed; no WS Pro writes or live cloud calls.");
    }
}
