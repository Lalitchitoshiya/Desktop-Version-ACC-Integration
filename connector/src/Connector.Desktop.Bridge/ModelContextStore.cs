using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Connector.Desktop.Bridge;

public sealed record ModelContextConfirmation(string Binding, string UnitsEvidence, string CrsEvidence, DateTimeOffset ConfirmedAt);
// Local user attestation, not a measured CRS or an instruction to transform coordinates.
public sealed class ModelContextStore(string root)
{
    private string DirectoryPath => Path.Combine(root,"model-context-confirmations");
    public static string Binding(string sourceHash, TargetIdentity target, ModelContext? source, ModelContext? destination, string user, string client)
    {
        if(sourceHash.Length!=64 || !sourceHash.All(Uri.IsHexDigit) || !Guid.TryParse(target.DatabaseGuid,out _) || target.NetworkId<=0)
            throw new InvalidDataException("Invalid model context identity.");
        var payload=JsonSerializer.Serialize(new {schema=1,sourceHash=sourceHash.ToUpperInvariant(),target,source,destination,user,client},ExportInbox.Json);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }
    private string FilePath(string binding)
    {
        if(binding.Length!=64 || !binding.All(Uri.IsHexDigit))throw new InvalidDataException("Invalid context binding.");
        return Path.Combine(DirectoryPath,binding+".json");
    }
    public async Task<ModelContextConfirmation?> ReadAsync(string binding,CancellationToken ct)
    {
        var path=FilePath(binding);if(!File.Exists(path))return null;
        if(new FileInfo(path).Length>8192)throw new InvalidDataException("Saved model confirmation is invalid. Verify settings again.");
        var value=JsonSerializer.Deserialize<ModelContextConfirmation>(await File.ReadAllTextAsync(path,ct),ExportInbox.Json);
        if(value is null || value.Binding!=binding || !Valid(value.UnitsEvidence) || !Valid(value.CrsEvidence))
            throw new InvalidDataException("Saved model confirmation is invalid. Verify settings again.");
        return value;
    }
    private static bool Valid(string? text)=>!string.IsNullOrWhiteSpace(text) && text.Length<=512 && !text.Any(char.IsControl);
    public async Task SaveAsync(ModelContextConfirmation value,CancellationToken ct)
    {
        if(!Valid(value.UnitsEvidence)||!Valid(value.CrsEvidence))throw new InvalidDataException("Confirm compatible units and coordinate reference first.");
        var path=FilePath(value.Binding);Directory.CreateDirectory(DirectoryPath);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(value,ExportInbox.Json),ct);File.Move(temp,path,true);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public void Forget(string binding){var path=FilePath(binding);if(File.Exists(path))File.Delete(path);}
}
