using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Connector.Autodesk;

public sealed class AutodeskException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
public sealed record AutodeskSettings(string ClientId, string RedirectUri, bool EnablePublishing = false)
{
    public static AutodeskSettings Empty => new("", "http://localhost:49157/oauth/callback");
    // Read-only feasibility stage. Request write scopes only when publication is implemented.
    public const string Scopes = "data:read";
    public string RequestedScopes => EnablePublishing ? "data:read data:write data:create" : Scopes;
    public Uri Validate()
    {
        if (string.IsNullOrWhiteSpace(ClientId) || ClientId.Length > 256 ||
            ClientId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            throw new AutodeskException("invalid_client", "Enter the Client ID of an APS desktop/public-client application.");
        if (!Uri.TryCreate(RedirectUri, UriKind.Absolute, out var uri) || uri.Scheme != "http"
            || (uri.Host != "localhost" && uri.Host != "127.0.0.1")
            || uri.Port < 1024 || uri.Port > 65535 || uri.Query.Length != 0
            || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0 || uri.AbsolutePath == "/")
            throw new AutodeskException("invalid_callback",
                "Use a registered HTTP callback on localhost or 127.0.0.1, an explicit port above 1023, and a callback path. No query or fragment.");
        return uri;
    }
}

public sealed class AutodeskSettingsStore(string directory)
{
    public async Task<AutodeskSettings> LoadAsync(CancellationToken ct = default)
    {
        var path = Path.Combine(directory, "aps-settings.json");
        if (!File.Exists(path)) return AutodeskSettings.Empty;
        try { return JsonSerializer.Deserialize<AutodeskSettings>(await File.ReadAllTextAsync(path, ct), JsonOptions.Value) ?? AutodeskSettings.Empty; }
        catch (JsonException) { throw new AutodeskException("invalid_settings", "Saved APS settings are unreadable. Save the Client ID and callback again."); }
    }
    public async Task SaveAsync(AutodeskSettings settings, CancellationToken ct)
    {
        settings.Validate();
        var path = Path.Combine(directory, "aps-settings.json");
        await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(settings, JsonOptions.Value), ct);
        File.Move(path + ".tmp", path, true);
    }
}

public static class JsonOptions
{
    public static readonly JsonSerializerOptions Value = new(JsonSerializerDefaults.Web);
}

public sealed record PkceChallenge(string Verifier, string Challenge, string State)
{
    public static PkceChallenge Create()
    {
        var verifier = Encode(RandomNumberGenerator.GetBytes(32));
        return new(verifier, Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), Encode(RandomNumberGenerator.GetBytes(32)));
    }
    public static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public Uri AuthorizeUri(AutodeskSettings settings)
    {
        settings.Validate();
        var values = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = settings.ClientId, ["redirect_uri"] = settings.RedirectUri,
            ["scope"] = settings.RequestedScopes, ["state"] = State, ["code_challenge"] = Challenge,
            ["code_challenge_method"] = "S256", ["prompt"] = "login"
        };
        return new Uri("https://developer.api.autodesk.com/authentication/v2/authorize?" +
            string.Join("&", values.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value))));
    }
}
