using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Connector.Desktop.Bridge;
internal static class ImportChecks
{
 public static async Task RunAsync(string evidence)
 {
  var workspace=new LocalWorkspace(Path.Combine(Path.GetFullPath(evidence),"import-"+Guid.NewGuid().ToString("N")));
  var inbox=new RetrievalInbox(workspace);int count=0;
  void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS: "+label);count++;}
  async Task Reject(Func<Task> action,string label){try{await action();throw new Exception("Accepted: "+label);}catch(ExportRejectedException){Check(true,label);}}
  var target=new TargetSnapshot(new(Guid.NewGuid().ToString(),"Model Network",1),[new("wn_node",0),new("wn_pipe",0)],[]);
  var csv=Encoding.UTF8.GetBytes("## table=wn_node\ntable,node_id,x,y,z\nwn_node,N1,0,1,2\nwn_node,N2,3,4,5\n## table=wn_pipe\ntable,us_node_id,ds_node_id,link_suffix,length,diameter\nwn_pipe,N1,N2,1,10,100\n");
  var hash=Convert.ToHexString(SHA256.HashData(csv));
  var selection=new RetrievalSelection("client","user","hub","project","folder","item","version","fixture.publication.json",1,null);
  async Task<Guid> Request(bool downloaded=true)
  {
   var id=Guid.NewGuid();
   await inbox.RegisterAsync(new(id,"owner",Environment.ProcessId,System.Diagnostics.Process.GetCurrentProcess().SessionId,"Target","invocation","fixture",target),default);
   if(downloaded){
    var d=new RetrievedSource(Guid.NewGuid(),Guid.NewGuid(),"Fixture","source","source-v1",hash,csv.Length);
    await inbox.SetSelectionAsync(id,selection,default);await inbox.SetDownloadedAsync(id,selection,d,default);
    var folder=Path.Combine(workspace.Root,"downloads",id.ToString("D"),d.DownloadId.ToString("D"));
    Directory.CreateDirectory(folder);await File.WriteAllBytesAsync(Path.Combine(folder,"source.csv"),csv);
   }
   return id;
  }
  async Task<ImportJob> Prepare(Guid id)=>await inbox.PrepareImportAsync(id,"user","client","native units checked","same CRS/datum checked",target,default);
  async Task Ready(Guid id,ImportJob j)=>await inbox.SubmitImportPreflightAsync(id,"owner",new(j.JobId,j.PlanHash,j.SourceHash,target,[]),default);
  async Task Confirm(Guid id,ImportJob j)=>await inbox.ConfirmImportAsync(id,j.JobId,"user","client",target,default);
  ImportClaimRequest Claim(ImportJob j)=>new(j.JobId,j.PlanHash,j.SourceHash,target);
  var pre=await Request(false);
  Check(await inbox.GetImportAsync(pre,"owner",default) is null,"Ruby can poll before source download");
  var id=await Request();var job=await Prepare(id);
  Check(job.State=="Preflighting","Source preparation does not grant a claim");
  Check(await inbox.ImportPayloadAsync(id,job.JobId,"owner",false,default) is {Length:>0},"Owner receives exact source");
  var plan=await inbox.ImportPayloadAsync(id,job.JobId,"owner",true,default);
  Check(Convert.ToHexString(SHA256.HashData(plan))==job.PlanHash,"Delivered plan hash matches job");
  await Reject(async()=>{await inbox.ImportPayloadAsync(id,job.JobId,"other",true,default);},"Wrong owner cannot read plan");
  await Reject(async()=>{await inbox.ClaimImportAsync(id,"owner",Claim(job),default);},"No claim before preflight and confirmation");
  await Reject(()=>inbox.SubmitImportPreflightAsync(id,"owner",new(job.JobId,"changed",hash,target,[]),default),"Changed preflight hash rejected");
  await Ready(id,job);
  await Reject(async()=>{await inbox.ClaimImportAsync(id,"owner",Claim(job),default);},"Ready is not confirmation");
  await Reject(()=>inbox.ConfirmImportAsync(id,job.JobId,"other","client",target,default),"Changed Autodesk user blocked");
  await Reject(()=>inbox.ConfirmImportAsync(id,job.JobId,"user","other",target,default),"Changed APS client blocked");
  await Reject(()=>inbox.ConfirmImportAsync(id,job.JobId,"user","client",target with {Identity=target.Identity! with {NetworkId=2}},default),"Changed target blocked");
  await Confirm(id,job);
  var claim=await inbox.ClaimImportAsync(id,"owner",Claim(job),default);
  Check(claim.Execute&&claim.ClaimId is not null,"Confirmed import receives durable claim");
  Check(!(await inbox.ClaimImportAsync(id,"owner",Claim(job),default)).Execute,"Duplicate claim never reissues execution");
  await Reject(()=>inbox.SetSelectionAsync(id,null,default),"Claimed source cannot change");
  await inbox.CancelImportAsync(id,default);
  var stopped=await inbox.GetImportAsync(id,"owner",default);
  Check(stopped!.State=="Claimed"&&stopped.CancelRequested,"Cancellation after claim preserves uncertain execution");
  var concurrent=await Request();var second=await Prepare(concurrent);await Ready(concurrent,second);await Confirm(concurrent,second);
  await Reject(async()=>{await inbox.ClaimImportAsync(concurrent,"owner",Claim(second),default);},"Unresolved target cannot be claimed by another request");
  var counts=new Dictionary<string,int>{{"wn_node",2},{"wn_pipe",1}};
  var result=new ImportOutcome(job.JobId,claim.ClaimId!.Value,"Committed",counts,counts,3,null);
  await Reject(()=>inbox.SubmitImportResultAsync(id,"owner",result with {Rows=0},default),"Zero-row commit rejected");
  await Reject(()=>inbox.SubmitImportResultAsync(id,"owner",result with {ClaimId=Guid.NewGuid()},default),"Wrong result claim rejected");
  await Reject(()=>inbox.SubmitImportResultAsync(id,"owner",result with {Reused=new Dictionary<string,int>{{"wn_node",1}}},default),"Cannot report network objects as reused curves");
  await inbox.SubmitImportResultAsync(id,"owner",result,default);
  await inbox.SubmitImportResultAsync(id,"owner",result,default);
  Check((await inbox.GetImportAsync(id,"owner",default))!.State=="Committed","Exact result retry is idempotent");
  await Reject(()=>inbox.SubmitImportResultAsync(id,"owner",result with {State="RolledBack"},default),"Conflicting result rejected");
  await inbox.CancelAsync(id,default);
  Check(JsonSerializer.Serialize((await inbox.GetImportAsync(id,"owner",default))!.Result,ExportInbox.Json)==JsonSerializer.Serialize(result,ExportInbox.Json),"Closing completed popup preserves result");
  var changed=await Request();var pending=await Prepare(changed);await Ready(changed,pending);
  await inbox.SetSelectionAsync(changed,null,default);
  Check((await inbox.GetImportAsync(changed,"owner",default))!.State=="Cancelled","Selection invalidates prepared job");
  var expired=await Request();var old=await Prepare(expired);
  var journal=Path.Combine(workspace.Root,"imports",expired.ToString("D")+".json");
  await File.WriteAllTextAsync(journal,JsonSerializer.Serialize(old with {ExpiresAt=DateTimeOffset.UtcNow.AddSeconds(-1)},ExportInbox.Json));
  Check((await inbox.GetImportAsync(expired,"owner",default))!.State=="Cancelled","Expired preflight cannot authorize import");
  var restartId=await Request();var rj=await Prepare(restartId);await Ready(restartId,rj);await Confirm(restartId,rj);
  // Same-target earlier Committed outcome is not an unresolved lock; live emptiness is still mandatory.
  await inbox.ClaimImportAsync(restartId,"owner",Claim(rj),default);
  var restarted=new RetrievalInbox(workspace);
  Check((await restarted.GetImportAsync(restartId,"owner",default))!.State=="OutcomeUnknown","Restart never replays claimed import");
  Check((await restarted.GetImportAsync(concurrent,"owner",default))!.State=="Cancelled","Restart invalidates unclaimed confirmation");
  await Reject(async()=>{await restarted.ClaimImportAsync(restartId,"owner",Claim(rj),default);},"Old boot cannot claim again");
  var tamper=await Request();var tj=await Prepare(tamper);await Ready(tamper,tj);await Confirm(tamper,tj);
  var tr=await inbox.GetForDesktopAsync(tamper,default);
  await File.WriteAllTextAsync(Path.Combine(workspace.Root,"downloads",tamper.ToString("D"),tr.Download!.DownloadId.ToString("D"),"source.csv"),"tampered");
  await Reject(async()=>{await inbox.ClaimImportAsync(tamper,"owner",Claim(tj),default);},"Changed local source blocks claim");
  await using var bridge=new DesktopBridge(workspace,new ExportInbox(workspace),inbox);await bridge.StartAsync();
  using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri(bridge.Session.Url)};
  var route="/desktop/v1/retrievals/"+pre+"/import-job";
  using(var response=await http.GetAsync(route))Check(response.StatusCode==HttpStatusCode.Unauthorized,"Import routes require session token");
  http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",bridge.Session.Token);
  using(var response=await http.GetAsync(route))Check(response.StatusCode==HttpStatusCode.Forbidden,"Import routes require owner");
  http.DefaultRequestHeaders.Add("X-Client-Instance","owner");
  using(var response=await http.GetAsync(route)) {
   Check(response.IsSuccessStatusCode,"Import job route works before download");
   Check(await response.Content.ReadAsStringAsync()=="null" && response.Content.Headers.ContentType?.MediaType=="application/json","Idle job poll returns explicit JSON null, not an empty body");
  }
  using(var response=await http.PostAsync("/desktop/v1/retrievals/"+id+"/import-result",new StringContent(new string('x',65537),Encoding.UTF8,"application/json")))
   Check(response.StatusCode==HttpStatusCode.RequestEntityTooLarge,"Oversized result rejected");
  Directory.CreateDirectory(evidence);await File.WriteAllTextAsync(Path.Combine(evidence,"import-result.txt"),count+" coordinator checks passed. Synthetic sources; no live WS Pro/ACC mutation.");
  Console.WriteLine(count+" import coordinator checks passed.");
 }
}
