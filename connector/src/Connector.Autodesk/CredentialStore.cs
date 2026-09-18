using System.Security.Cryptography;
using System.Text.Json;

namespace Connector.Autodesk;

public sealed record AutodeskCredential(string ClientId, string RedirectUri, string UserId, string DisplayName,
    string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, string Scopes = "data:read");
public interface ICredentialStore
{
    Task<AutodeskCredential?> LoadAsync(CancellationToken ct);
    Task SaveAsync(AutodeskCredential credential, CancellationToken ct);
    Task ClearAsync(CancellationToken ct);
}

public sealed class WindowsCredentialStore(string directory) : ICredentialStore
{
    private string PathName => Path.Combine(directory, "autodesk-session.bin");
    public async Task<AutodeskCredential?> LoadAsync(CancellationToken ct)
    {
        if (!File.Exists(PathName)) return null;
        byte[]? clear = null;
        try
        {
            clear = ProtectedData.Unprotect(await File.ReadAllBytesAsync(PathName, ct), null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<AutodeskCredential>(clear, JsonOptions.Value);
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        { throw new AutodeskException("credential_unreadable", "Saved Autodesk credentials cannot be opened by this Windows user. Disconnect locally and connect again."); }
        finally { if (clear is not null) CryptographicOperations.ZeroMemory(clear); }
    }
    public async Task SaveAsync(AutodeskCredential credential, CancellationToken ct)
    {
        var clear = JsonSerializer.SerializeToUtf8Bytes(credential, JsonOptions.Value);
        try
        {
            var encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            await File.WriteAllBytesAsync(PathName + ".tmp", encrypted, ct);
            File.Move(PathName + ".tmp", PathName, true);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    public Task ClearAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (File.Exists(PathName)) File.Delete(PathName);
        if (File.Exists(PathName + ".tmp")) File.Delete(PathName + ".tmp");
        return Task.CompletedTask;
    }
}
