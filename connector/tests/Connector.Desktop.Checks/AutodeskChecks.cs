using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Connector.Autodesk;
using Connector.Desktop.Bridge;
using Microsoft.AspNetCore.WebUtilities;

internal static class AutodeskChecks
{
    public static async Task RunAsync(string root)
    {
        var evidence = Path.Combine(Path.GetFullPath(root), "autodesk-" + Guid.NewGuid().ToString("N"));
        var workspace = new LocalWorkspace(evidence);
        var checks = 0;
        void Check(bool value, string name)
        {
            if (!value) throw new Exception("FAIL: " + name);
            checks++;
            Console.WriteLine("PASS: " + name);
        }
        async Task Reject(Func<Task> action, string code, string name)
        {
            try { await action(); throw new Exception("Expected rejection: " + name); }
            catch (AutodeskException e) { Check(e.Code == code, name); }
        }
        foreach (var callback in new[] { "https://external.example/cb", "http://0.0.0.0:49157/cb",
                     "http://localhost:49157/cb?extra=1", "http://localhost:49157/" })
        {
            await Reject(() => { new AutodeskSettings("fixture-client", callback).Validate(); return Task.CompletedTask; },
                "invalid_callback", "Reject unsafe callback " + callback);
        }
        await Reject(() => { new AutodeskSettings("", "http://localhost:49157/cb").Validate(); return Task.CompletedTask; },
            "invalid_client", "Require public-client ID");
        var pkce = PkceChallenge.Create();
        Check(pkce.Verifier.Length == 43 && pkce.State.Length == 43 &&
            pkce.Challenge == PkceChallenge.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(pkce.Verifier))), "PKCE S256 challenge matches verifier");
        Check(pkce.State != PkceChallenge.Create().State && pkce.Verifier != PkceChallenge.Create().Verifier, "PKCE and state are fresh per sign-in");

        int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port;
        }
        var settings = new AutodeskSettings("fixture-client", $"http://127.0.0.1:{FreePort()}/oauth/callback");
        var queries = QueryHelpers.ParseQuery(pkce.AuthorizeUri(settings).Query);
        Check(queries["scope"] == "data:read" && queries["code_challenge_method"] == "S256" &&
            !queries.ContainsKey("client_secret"), "Authorize URL uses read scope and no client secret");
        bool invalidStateRejected = false;
        var browser = new BrowserAuthorization(async uri =>
        {
            var query = QueryHelpers.ParseQuery(uri.Query);
            using var callbackClient = new HttpClient(new HttpClientHandler { UseProxy = false });
            var callback = query["redirect_uri"].ToString();
            using var wrong = await callbackClient.GetAsync(QueryHelpers.AddQueryString(callback,
                new Dictionary<string, string?> { ["state"] = "wrong", ["code"] = "fake-code" }));
            invalidStateRejected = wrong.StatusCode == HttpStatusCode.BadRequest;
            using var correct = await callbackClient.GetAsync(QueryHelpers.AddQueryString(callback,
                new Dictionary<string, string?> { ["state"] = query["state"], ["code"] = "fixture-code" }));
            correct.EnsureSuccessStatusCode();
        });
        var authorization = await browser.AuthorizeAsync(settings, default);
        Check(invalidStateRejected && authorization.Code == "fixture-code", "Actual loopback callback rejects mismatched state then accepts matching code");
        var denied = new BrowserAuthorization(async uri =>
        {
            var q = QueryHelpers.ParseQuery(uri.Query);
            using var local = new HttpClient(new HttpClientHandler { UseProxy = false });
            using var response = await local.GetAsync(QueryHelpers.AddQueryString(q["redirect_uri"].ToString(),
                new Dictionary<string, string?> { ["state"] = q["state"], ["error"] = "access_denied" }));
        });
        await Reject(async () => { await denied.AuthorizeAsync(settings, default); }, "authorization_denied", "User denial does not create authorization");
        await Reject(async () => { await new BrowserAuthorization(_ => Task.CompletedTask).AuthorizeAsync(settings, default, TimeSpan.FromMilliseconds(120)); },
            "authorization_timeout", "Timeout closes pending authorization");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { await new BrowserAuthorization(_ => Task.CompletedTask).AuthorizeAsync(settings, cancelled.Token); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { Check(true, "Cancellation stops authorization"); }
        }

        var store = new WindowsCredentialStore(workspace.Root);
        var credential = new AutodeskCredential(settings.ClientId, settings.RedirectUri, "fixture-user", "Fixture User",
            "fixture-access-private", "fixture-refresh-private", DateTimeOffset.UtcNow.AddHours(1));
        await store.SaveAsync(credential, default);
        var saved = await store.LoadAsync(default);
        var ciphertext = await File.ReadAllBytesAsync(Path.Combine(workspace.Root, "autodesk-session.bin"));
        Check(saved == credential && !Encoding.UTF8.GetString(ciphertext).Contains("fixture-refresh-private"),
            "Windows user-scoped encryption round-trips without plaintext credential file");
        await store.ClearAsync(default);
        Check(await store.LoadAsync(default) is null, "Local disconnect removes credential file");

        int refreshCalls = 0, exchangeCalls = 0, profileCalls = 0;
        bool noSecrets = true, pkceSent = false;
        using var authHttp = new HttpClient(new FixtureHandler(async request =>
        {
            if (request.RequestUri!.AbsolutePath == "/authentication/v2/token")
            {
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync());
                noSecrets &= !form.ContainsKey("client_secret") && request.Headers.Authorization is null;
                if (form["grant_type"] == "authorization_code")
                {
                    exchangeCalls++; pkceSent = form["code_verifier"].ToString().Length == 43 && form["code"] == "fixture-code";
                    return Json(new { access_token = "access-first", refresh_token = "refresh-first", expires_in = 1 });
                }
                refreshCalls++;
                await Task.Delay(30);
                return Json(new { access_token = "access-refreshed", refresh_token = "refresh-rotated", expires_in = 3600 });
            }
            if (request.RequestUri.AbsoluteUri == "https://api.userprofile.autodesk.com/userinfo")
            { profileCalls++; return Json(new { sub = "fixture-user", name = "Fixture User" }); }
            throw new Exception("Unexpected auth endpoint");
        }));
        var session = new AutodeskSession(authHttp, store, browser);
        await session.ConnectAsync(settings, default);
        Check(session.Status.Connected && exchangeCalls == 1 && profileCalls == 1 && pkceSent && noSecrets,
            "Code exchange uses PKCE without secret and verifies account identity");
        Check(session.Status.UserId == "fixture-user" && session.Status.DisplayName == "Fixture User", "OIDC subject and display name map to the connected account");
        var tokens = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => session.GetAccessTokenAsync(default)));
        Check(refreshCalls == 1 && tokens.All(x => x == "access-refreshed"), "Concurrent requests serialize token refresh");
        Check((await store.LoadAsync(default))?.RefreshToken == "refresh-rotated", "Rotated refresh credential is saved");
        await session.DisconnectAsync(default);
        await Reject(async () => { await session.GetAccessTokenAsync(default); }, "sign_in_required", "Disconnect prevents stale token reuse");

        using var missingSubjectHttp = new HttpClient(new FixtureHandler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/authentication/v2/token"
                ? Json(new { access_token = "fixture-access", refresh_token = "fixture-refresh", expires_in = 3600 })
                : Json(new { name = "No subject" }))));
        var missingSubject = new AutodeskSession(missingSubjectHttp, store, browser);
        await Reject(() => missingSubject.ConnectAsync(settings, default), "profile_unavailable", "UserInfo without subject is rejected");
        Check(!missingSubject.Status.Connected && await store.LoadAsync(default) is null,
            "Invalid UserInfo cannot create a saved connected session");
        await store.SaveAsync(credential, default);
        var otherClient = new AutodeskSession(authHttp, store, browser);
        await otherClient.RestoreAsync(settings with { ClientId = "different-client" }, default);
        Check(!otherClient.Status.Connected && await store.LoadAsync(default) is null, "Changing app settings clears incompatible saved credentials");
        await store.SaveAsync(credential with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) }, default);
        using var revokedHttp = new HttpClient(new FixtureHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        { Content = new StringContent("Sensitive provider detail must not reach the UI") })));
        var revoked = new AutodeskSession(revokedHttp, store, browser);
        await revoked.RestoreAsync(settings, default);
        await Reject(async () => { await revoked.GetAccessTokenAsync(default); }, "sign_in_required", "Revoked refresh requires reconnection");
        Check(!revoked.Status.Connected && await store.LoadAsync(default) is null, "Revoked credentials are cleared");

        var requested = new List<string>();
        using var discoveryHttp = new HttpClient(new FixtureHandler(request =>
        {
            requested.Add(request.RequestUri!.AbsoluteUri);
            Check(request.Headers.Authorization?.Parameter == "fixture-token", "Read request carries user token");
            var isSecond = request.RequestUri.Query.Contains("page=2");
            return Task.FromResult(Json(new {
                data = new[] { new { id = isSecond ? "b.two" : "b.one", type = "hubs",
                    attributes = new { name = isSecond ? "Second" : "First", extension = new { type = "hubs:autodesk.bim360:Account" } } } },
                links = isSecond ? new { next = (string?)null } : new { next = (string?)"https://developer.api.autodesk.com/project/v1/hubs?page=2" },
                meta = new { warnings = new[] { new { Title = "Partial regional access" } } }
            }));
        }));
        var listing = await new AccDiscovery(discoveryHttp, new FixedAccess()).HubsAsync(default);
        Check(listing.Entries.Count == 2 && requested.Count == 2 && listing.Warnings.Count == 1,
            "Discovery follows pagination and surfaces access warnings");

        int maliciousCalls = 0;
        using var maliciousHttp = new HttpClient(new FixtureHandler(_ =>
        {
            maliciousCalls++;
            return Task.FromResult(Json(new { data = Array.Empty<object>(),
                links = new { next = "https://external.invalid/project/v1/hubs?page=2" } }));
        }));
        await Reject(async () => { await new AccDiscovery(maliciousHttp, new FixedAccess()).HubsAsync(default); },
            "invalid_pagination", "Reject cross-origin pagination before forwarding credentials");
        Check(maliciousCalls == 1, "No HTTP request to hostile pagination destination");
        using var deniedHttp = new HttpClient(new FixtureHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        { Content = new StringContent("SECRET_RAW_BODY") })));
        try { await new AccDiscovery(deniedHttp, new FixedAccess()).HubsAsync(default); throw new Exception("403 not rejected"); }
        catch (AutodeskException e) { Check(e.Code == "discovery_failed" && !e.Message.Contains("SECRET_RAW_BODY"),
            "Access denied is explicit and raw provider details stay out of errors"); }

        var publishSettings = settings with { EnablePublishing = true };
        var publishQuery = QueryHelpers.ParseQuery(PkceChallenge.Create().AuthorizeUri(publishSettings).Query);
        Check(publishQuery["scope"] == "data:read data:write data:create", "Write scopes require explicit publishing authorization");
        var publishing = new AutodeskSession(authHttp, store, browser);
        await publishing.ConnectAsync(publishSettings, default);
        Check(publishing.Status.CanPublish, "Publication consent enables the publishing capability");
        await publishing.GetAccessTokenAsync(default);
        var persisted = await store.LoadAsync(default);
        Check(persisted?.Scopes == publishSettings.RequestedScopes, "Publication scopes survive token refresh and encrypted persistence");
        await publishing.DisconnectAsync(default);
        Check(!publishing.Status.CanPublish, "Disconnect removes publishing capability");
        Console.WriteLine($"{checks} Autodesk checks passed using synthetic endpoints; no live Autodesk requests. Evidence: {evidence}");
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    private sealed class FixtureHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
    private sealed class FixedAccess : IAutodeskAccess
    {
        public Task<string> GetAccessTokenAsync(CancellationToken ct) => Task.FromResult("fixture-token");
    }
}
