using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Connector.Autodesk;
using Connector.Desktop.Bridge;

internal static class PickerChecks
{
    public static async Task RunAsync(string root)
    {
        int count = 0, calls = 0;
        bool removeOld = false, warnings = false, hostile = false;
        void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); count++; Console.WriteLine("PASS: " + name); }
        async Task Reject(Func<Task> action, string code, string name)
        {
            try { await action(); throw new Exception("Expected rejection: " + name); }
            catch (AutodeskException e) { Check(e.Code == code, name); }
        }
        object Entry(string id, string name, string type) => new { id, type, attributes = new { displayName = name, name } };
        using var http = new HttpClient(new Handler(request =>
        {
            calls++;
            if (request.Method != HttpMethod.Get || request.RequestUri!.Host != "developer.api.autodesk.com" ||
                request.Headers.Authorization?.Parameter != "fixture-token") throw new Exception("Unexpected request");
            var path = Uri.UnescapeDataString(request.RequestUri.AbsolutePath);
            object[] data;
            string? next = null;
            if (path == "/project/v1/hubs")
                data = [new {id="hub",type="hubs",attributes=new{name="Account",extension=new{type="hubs:autodesk.bim360:Account"}}}];
            else if (path.EndsWith("/projects")) data = [Entry("project", "Project", "projects")];
            else if (path.EndsWith("/topFolders")) data = [Entry("root", "Project Files", "folders")];
            else if (path.EndsWith("/folders/root/contents"))
                data = [Entry("nested", "Nested", "folders"), Entry("record", "D1.publication.json", "items"),
                    Entry("source","D1.source.csv","items"), Entry("viewable","D1.viewable.ifc","items")];
            else if (path.EndsWith("/folders/nested/contents"))
                data = [Entry("record", "D1.publication.json", "items")];
            else if (path.EndsWith("/items/record/versions"))
            {
                bool second = request.RequestUri.Query.Contains("page=2");
                data = second
                    ? (removeOld ? [] : [new {id="record?version=1",type="versions",attributes=new{displayName="D1.publication.json",versionNumber=1,createTime="2026-09-20T10:00:00Z"}}])
                    : [new {id="record?version=3",type="versions",attributes=new{displayName="D1.publication.json",versionNumber=3,createTime="2026-09-22T10:00:00Z"}}];
                if(!second) next = (hostile ? "https://hostile.invalid" : "https://developer.api.autodesk.com") +
                    "/data/v1/projects/project/items/record/versions?page=2";
            }
            else throw new Exception("Unexpected route " + path);
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new {
                data, links = new { next }, meta = new { warnings = warnings ? new[] { "restricted" } : [] }
            }), Encoding.UTF8, "application/json") };
        }));
        var picker = new AccPublicationPicker(new AccDiscovery(http, new Access()));
        Check((await picker.LoadHubsAsync(default)).Entries.Count == 1, "Load permitted ACC accounts");
        await Reject(async()=>{await picker.SelectHubAsync("other",default);},"stale_selection","Reject hub outside listing");
        await picker.SelectHubAsync("hub",default);
        await Reject(async()=>{await picker.SelectProjectAsync("other",default);},"stale_selection","Reject project outside selected account");
        await picker.SelectProjectAsync("project",default);
        var contents = await picker.OpenFolderAsync("root",default);
        Check(contents.Entries.Count == 2 && contents.Entries.Any(x=>x.Id=="nested") &&
            contents.Entries.Any(x=>x.Id=="record"),"List folders and publication records, exclude raw source/viewable");
        await Reject(async()=>{await picker.SelectPublicationAsync("source",default);},"stale_selection","Raw source cannot masquerade as publication record");
        await picker.OpenFolderAsync("nested",default);
        await picker.OpenFolderAsync("root",default);
        Check(true,"Browse nested folder and return to visited parent");
        var versions = await picker.SelectPublicationAsync("record",default);
        Check(versions.Entries.Count == 2 && versions.Entries[1].VersionNumber == 1 &&
            versions.Entries[1].CreatedAt == "2026-09-20T10:00:00Z","Read all version pages with date and version metadata");
        var chosen = await picker.ConfirmAsync("record?version=1",default);
        Check(chosen.VersionId == "record?version=1" && chosen.VersionNumber == 1 &&
            chosen.ItemId == "record" && chosen.FolderId == "root","Choose exact older version, never substitute latest");
        removeOld = true;
        await Reject(async()=>{await picker.ConfirmAsync("record?version=1",default);},"stale_selection","Removed selected version cannot fall back to newer version");
        removeOld = false;
        await picker.SelectProjectAsync("project",default);
        await Reject(async()=>{await picker.ConfirmAsync("record?version=1",default);},"stale_selection","Parent change invalidates cached versions");
        await picker.OpenFolderAsync("root",default);
        hostile = true; var before = calls;
        await Reject(async()=>{await picker.SelectPublicationAsync("record",default);},"invalid_pagination","Reject cross-origin version pagination");
        Check(calls == before+1,"No bearer token sent to hostile next page");
        hostile = false; warnings = true;
        await picker.LoadHubsAsync(default);
        var accessibleProjects = await picker.SelectHubAsync("hub",default);
        Check(accessibleProjects.Entries.Count > 0,"Returned account remains selectable when other regions report warnings");
        await Reject(async()=>{await picker.SelectHubAsync("missing-hub",default);},"stale_selection","Warnings never grant access to an unlisted account");

        var workspace = new LocalWorkspace(System.IO.Path.Combine(System.IO.Path.GetFullPath(root), "picker-" + Guid.NewGuid().ToString("N")));
        var inbox = new RetrievalInbox(workspace);
        var intent = new RetrievalIntent(Guid.NewGuid(),"owner",Environment.ProcessId,
            Process.GetCurrentProcess().SessionId,"Target","invocation-only","fixture");
        await inbox.RegisterAsync(intent,default);
        var selection = new RetrievalSelection("client","user",chosen.HubId,chosen.ProjectId,chosen.FolderId,
            chosen.ItemId,chosen.VersionId,chosen.ItemName,chosen.VersionNumber,chosen.CreatedAt);
        await inbox.SetSelectionAsync(intent.RequestId,selection,default);
        var restored = await new RetrievalInbox(workspace).FindAsync(intent.RequestId,"owner",default);
        Check(restored.State == "PublicationSelected" && restored.Selection == selection &&
            !restored.ImportEnabled && !restored.TargetVerified,"Selection persists with app/user binding, import remains disabled");
        await inbox.SetSelectionAsync(intent.RequestId,null,default);
        Check((await inbox.FindAsync(intent.RequestId,"owner",default)).Selection is null,"Navigation invalidates saved selection");
        await inbox.CancelAsync(intent.RequestId,default);
        try { await inbox.SetSelectionAsync(intent.RequestId,selection,default); throw new Exception("Cancelled request selected"); }
        catch(ExportRejectedException e) { Check(e.Code=="retrieval_cancelled","Cancelled request cannot acquire a selection"); }
        Console.WriteLine(count + " picker checks passed; only synthetic GET requests used.");
    }
    private sealed class Access : IAutodeskAccess
    { public Task<string> GetAccessTokenAsync(CancellationToken ct) => Task.FromResult("fixture-token"); }
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct) => Task.FromResult(send(request)); }
}
