using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Connector.Autodesk;
using Connector.Desktop.Bridge;

internal static class DownloadChecks
{
    public static async Task RunAsync(string evidence)
    {
        var root = Path.Combine(Path.GetFullPath(evidence),"download-"+Guid.NewGuid().ToString("N"));
        var workspace = new LocalWorkspace(root);
        var bytes = Encoding.UTF8.GetBytes("****wn_node\nnode_id,x,y\nN1,1,2\n");
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        string fault = ""; int count=0, sourceReads=0;
        var choice = new PublicationChoice("hub","Account","project","Project","folder","Files","record","D1.publication.json","record-v1",1,null);
        var request = new DownloadRequest(Guid.NewGuid(),"client","user",choice);
        void Check(bool ok,string name) { if(!ok)throw new Exception(name); Console.WriteLine("PASS: "+name); count++; }
        HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) {
            Content=new StringContent(JsonSerializer.Serialize(value),Encoding.UTF8,"application/json") };
        object Pair(string item,string version,string checksum) => new { itemId=item,versionId=version,sha256=checksum };
        byte[] Record() => JsonSerializer.SerializeToUtf8Bytes(new {
            schemaVersion=fault=="schema"?"2.0":"1.0", packageId=Guid.NewGuid(),requestId=Guid.NewGuid(),modelName="D1",
            target=new {hubId="hub",projectId=fault=="project"?"other":"project",folderId="folder"},
            source=Pair("source","source-v7",fault=="hash"?new string('0',64):hash),
            viewable=Pair("viewable","view-v2",hash), conversionMethod="v4"
        });
        using var aps = new HttpClient(new Handler(req => {
            if(req.Method!=HttpMethod.Get || req.RequestUri!.Host!="developer.api.autodesk.com" ||
                req.Headers.Authorization?.Parameter!="test-access")throw new Exception("Unsafe APS call");
            var path=Uri.UnescapeDataString(req.RequestUri.AbsolutePath);
            if(fault=="denied")return new(HttpStatusCode.Forbidden);
            if(path.Contains("/items/"))
            {
                var id=path.Split('/').Last();
                var name=id=="record"?"D1.publication.json":id=="source"?(fault=="inp"?"D1.source.inp":"D1.source.csv"):"D1.viewable.ifc";
                return Json(new {data=new {id,type="items",attributes=new {displayName=name},
                    relationships=new {parent=new {data=new {type="folders",id=fault=="moved"?"other":"folder"}}}}});
            }
            if(path.Contains("/versions/"))
            {
                var id=path.Split('/').Last();
                var item=id=="record-v1"?"record":id=="source-v7"?"source":id=="view-v2"?"viewable":throw new Exception("Latest version requested");
                return Json(new {data=new {id,type="versions",relationships=new {
                    item=new {data=new {id=fault=="association"?"wrong":item,type="items"}},
                    storage=new {data=new {id="urn:adsk.objects:os.object:bucket/"+item,type="objects"}}}}});
            }
            if(path.EndsWith("/signeds3download"))
            {
                string key=path.Split('/')[6];
                return Json(new {status=fault=="pending"?"pending":"complete",
                    url=(fault=="host"?"https://evil.example/":"https://bucket.s3.us-east-1.amazonaws.com/")+key});
            }
            throw new Exception("Unexpected API route "+path);
        }));
        using var storage = new HttpClient(new Handler(req => {
            if(req.Headers.Authorization != null || req.Headers.Contains("Cookie"))throw new Exception("Credential leaked to storage");
            if(fault=="redirect")return new(HttpStatusCode.Found) { Headers={Location=new Uri("https://evil.example")} };
            var key=req.RequestUri!.AbsolutePath.Trim('/');
            if(key=="source") sourceReads++;
            if(fault=="cancel")throw new OperationCanceledException();
            var payload=key=="record"?Record():bytes;
            if(fault=="malformed" && key=="record")payload=Encoding.UTF8.GetBytes("{");
            if(fault=="duplicate" && key=="record")payload=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(payload).Replace("{\"schemaVersion\":","{\"schemaVersion\":\"1.0\",\"schemaVersion\":"));
            var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(payload)};
            if(fault=="large")response.Content.Headers.ContentLength=AccSourceDownload.MaxSourceBytes+1;
            return response;
        }));
        var service=new AccSourceDownload(aps,storage,new Access(),Path.Combine(root,"downloads"));
        var result=await service.RunAsync(request,_=>{},default);
        Check(result.SourceVersionId=="source-v7" && result.Sha256==hash,"Exact source version differs from record version and checksum matches");
        var folder=Path.Combine(root,"downloads",request.RequestId.ToString("D"),result.DownloadId.ToString("D"));
        Check(File.ReadAllBytes(Path.Combine(folder,"source.csv")).SequenceEqual(bytes),"Verified source atomically staged");
        var manifest=File.ReadAllText(Path.Combine(folder,"manifest.json"));
        Check(manifest.Contains("Downloaded") && !manifest.Contains("test-access") && !manifest.Contains("amazonaws"),
            "Manifest preserves identity without tokens or signed URLs");
        Check(sourceReads==1,"Viewable association checked without downloading viewable bytes");
        foreach(var failure in new[]{"schema","project","hash","moved","association","inp","denied","host","pending","redirect","malformed","duplicate","large","cancel"})
        {
            fault=failure;
            var attempt=request with {RequestId=Guid.NewGuid()};
            try {await service.RunAsync(attempt,_=>{},default);throw new Exception("Accepted "+failure);}
            catch(Exception e) when(e is AutodeskException or OperationCanceledException)
            {
                var attemptRoot=Path.Combine(root,"downloads",attempt.RequestId.ToString("D"));
                Check(!Directory.EnumerateDirectories(attemptRoot).Any(),"Reject "+failure+" without committed or partial package");
            }
        }
        Check(!AccSourceDownload.IsSupportedStorageUrl(new Uri("https://bucket.s3.amazonaws.com.evil.example/x")) &&
            !AccSourceDownload.IsSupportedStorageUrl(new Uri("http://bucket.s3.amazonaws.com/x")) &&
            !AccSourceDownload.IsSupportedStorageUrl(new Uri("https://user@bucket.s3.amazonaws.com/x")),
            "Reject host suffix tricks, HTTP and URL credentials");
        using(var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(new MemoryStream(new byte[9]))})
        {
            response.Content.Headers.ContentLength=null;
            try {await AccSourceDownload.Copy(response,Stream.Null,8,default);throw new Exception("Overflow accepted");}
            catch(AutodeskException){Check(true,"Actual byte limit enforced without Content-Length");}
        }
        using(var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[9])})
        {
            response.Content.Headers.ContentLength=2;
            try {await AccSourceDownload.Copy(response,Stream.Null,8,default);throw new Exception("Lying length accepted");}
            catch(AutodeskException){Check(true,"Actual byte limit overrides misleading Content-Length");}
        }
        var inbox=new RetrievalInbox(workspace);
        var intent=new RetrievalIntent(request.RequestId,"owner",Environment.ProcessId,
            System.Diagnostics.Process.GetCurrentProcess().SessionId,"Target","handle","fixture");
        await inbox.RegisterAsync(intent,default);
        var selection=new RetrievalSelection("client","user","hub","project","folder","record","record-v1","D1.publication.json",1,null);
        await inbox.SetSelectionAsync(intent.RequestId,selection,default);
        await inbox.SetDownloadedAsync(intent.RequestId,selection,new(result.DownloadId,result.PackageId,result.ModelName,
            result.SourceItemId,result.SourceVersionId,result.Sha256,result.Bytes),default);
        var receipt=await inbox.GetForDesktopAsync(intent.RequestId,default);
        Check(receipt.State=="Downloaded" && !receipt.ImportEnabled && !receipt.TargetVerified,"Downloaded does not authorize import");
        await inbox.SetSelectionAsync(intent.RequestId,null,default);
        Check((await inbox.GetForDesktopAsync(intent.RequestId,default)).Download is null,"Changing selection clears download readiness");
        try {
            await inbox.SetDownloadedAsync(intent.RequestId,selection,new(result.DownloadId,result.PackageId,result.ModelName,
                result.SourceItemId,result.SourceVersionId,result.Sha256,result.Bytes),default);
            throw new Exception("Stale download accepted");
        } catch(ExportRejectedException){Check(true,"Stale completion cannot attach to changed selection");}
        Console.WriteLine(count+" download checks passed; synthetic GET-only transports, no live ACC operations.");
    }
    private sealed class Access:IAutodeskAccess {public Task<string> GetAccessTokenAsync(CancellationToken ct)=>Task.FromResult("test-access");}
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> send):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(send(request));}
}
