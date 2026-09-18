using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Connector.Autodesk;

public sealed record AccountStatus(bool Connected, string? DisplayName, string? UserId, string Message, bool CanPublish = false);
public interface IAutodeskAccess
{
    Task<string> GetAccessTokenAsync(CancellationToken ct);
}

public sealed class AutodeskSession(HttpClient http, ICredentialStore store, BrowserAuthorization browser) : IAutodeskAccess
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private AutodeskCredential? credential;
    private bool loaded;
    public AccountStatus Status => credential is null
        ? new(false, null, null, "Not connected to Autodesk.")
        : new(true, credential.DisplayName, credential.UserId, "Saved Autodesk session. Browse to verify current ACC access.", credential.Scopes.Split(' ').Contains("data:write") && credential.Scopes.Split(' ').Contains("data:create"));

    public async Task RestoreAsync(AutodeskSettings settings, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (loaded) return;
            credential = await store.LoadAsync(ct);
            if (credential is not null && (credential.ClientId != settings.ClientId || credential.RedirectUri != settings.RedirectUri))
            {
                await store.ClearAsync(ct);
                credential = null;
            }
            loaded = true;
        }
        finally { gate.Release(); }
    }

    public async Task ConnectAsync(AutodeskSettings settings, CancellationToken ct, Action<string>? progress = null)
    {
        settings.Validate();
        await gate.WaitAsync(ct);
        try
        {
            // No silent account fallback. A new connection starts with no old identity.
            credential = null;
            loaded = true;
            await store.ClearAsync(ct);
            progress?.Invoke("Waiting for Autodesk sign-in in your browser...");
            var authorization = await browser.AuthorizeAsync(settings, ct);
            progress?.Invoke("Sign-in response received. Exchanging authorization code...");
            var token = await TokenAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = settings.ClientId,
                ["redirect_uri"] = settings.RedirectUri, ["code"] = authorization.Code,
                ["code_verifier"] = authorization.Verifier
            }, ct);
            progress?.Invoke("Authorization accepted. Verifying Autodesk account...");
            var account = await ProfileAsync(token.Access, ct);
            var next = new AutodeskCredential(settings.ClientId, settings.RedirectUri, account.Id, account.Name,
                token.Access, token.Refresh, DateTimeOffset.UtcNow.AddSeconds(token.Expires), token.Scopes ?? settings.RequestedScopes);
            progress?.Invoke("Account verified. Saving encrypted session...");
            await store.SaveAsync(next, ct);
            credential = next;
        }
        finally { gate.Release(); }
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { credential = null; loaded = true; await store.ClearAsync(ct); }
        finally { gate.Release(); }
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (credential is null) throw new AutodeskException("sign_in_required", "Connect your Autodesk account first.");
            if (credential.ExpiresAt > DateTimeOffset.UtcNow.AddSeconds(60)) return credential.AccessToken;
            var current = credential;
            (string Access, string Refresh, int Expires, string? Scopes) token;
            try
            {
                token = await TokenAsync(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token", ["client_id"] = current.ClientId,
                    ["refresh_token"] = current.RefreshToken, ["scope"] = current.Scopes
                }, ct);
            }
            catch (AutodeskException e) when (e.Code == "sign_in_required")
            {
                credential = null;
                await store.ClearAsync(CancellationToken.None);
                throw;
            }
            // Persist a rotated refresh token immediately, before another network call.
            var next = current with { AccessToken = token.Access, RefreshToken = token.Refresh,
                ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(token.Expires), Scopes = token.Scopes ?? current.Scopes };
            try { await store.SaveAsync(next, CancellationToken.None); }
            catch
            {
                credential = null;
                await store.ClearAsync(CancellationToken.None);
                throw new AutodeskException("credential_save_failed", "Authorization changed but could not be saved. Connect Autodesk again.");
            }
            credential = next;
            return next.AccessToken;
        }
        finally { gate.Release(); }
    }

    private async Task<(string Access, string Refresh, int Expires, string? Scopes)> TokenAsync(Dictionary<string, string> values, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://developer.api.autodesk.com/authentication/v2/token")
        { Content = new FormUrlEncodedContent(values) };
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new AutodeskException(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized ? "sign_in_required" : "autodesk_unavailable",
                $"Autodesk token request failed (HTTP {(int)response.StatusCode}). Check public-client registration and reconnect. No server-secret fallback is used.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = json.RootElement;
        if (!root.TryGetProperty("access_token", out var access) || string.IsNullOrWhiteSpace(access.GetString())
            || !root.TryGetProperty("refresh_token", out var refresh) || string.IsNullOrWhiteSpace(refresh.GetString())
            || !root.TryGetProperty("expires_in", out var expiry) || !expiry.TryGetInt32(out var seconds) || seconds <= 0)
            throw new AutodeskException("invalid_token_response", "Autodesk returned an incomplete token response. Reconnect before continuing.");
        return (access.GetString()!, refresh.GetString()!, seconds, root.TryGetProperty("scope", out var scopes) ? scopes.GetString() : null);
    }

    private async Task<(string Id, string Name)> ProfileAsync(string access, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.userprofile.autodesk.com/userinfo");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new AutodeskException("profile_unavailable", $"Could not verify the Autodesk account (HTTP {(int)response.StatusCode}). Connect again after checking access.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = json.RootElement;
        if (!root.TryGetProperty("sub", out var id) || string.IsNullOrWhiteSpace(id.GetString()))
            throw new AutodeskException("profile_unavailable", "Autodesk did not return an account identifier.");
        var name = root.TryGetProperty("name", out var username) ? username.GetString() : id.GetString();
        return (id.GetString()!, name ?? id.GetString()!);
    }
}
