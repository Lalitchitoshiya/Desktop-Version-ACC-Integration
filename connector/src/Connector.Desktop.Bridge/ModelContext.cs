using System.Text;
using System.Text.Json;
namespace Connector.Desktop.Bridge;
public sealed record ModelContext(string UnitMode,string? CoordinateSystem,string? ElevationDatum,string? ProfileRevision)
{
    public const string Prefix="## cctech-context=";
    public static ModelContext? Read(byte[] source)
    {
        using var reader=new StringReader(new UTF8Encoding(false,true).GetString(source).TrimStart('\uFEFF'));
        var first=reader.ReadLine();
        if(first is null || !first.StartsWith(Prefix,StringComparison.Ordinal))return null;
        if(first.Length>4096)throw new InvalidDataException("Model context exceeds limit.");
        try {return JsonSerializer.Deserialize<ModelContext>(Convert.FromBase64String(first[Prefix.Length..]),ExportInbox.Json)
            ?? throw new JsonException();}
        catch(Exception e) when(e is JsonException or FormatException) {throw new InvalidDataException("Invalid model context metadata.",e);}
    }
    public bool Conflicts(ModelContext? target)=>target is not null &&
        ((!string.IsNullOrWhiteSpace(UnitMode) && !string.IsNullOrWhiteSpace(target.UnitMode) && UnitMode!=target.UnitMode) ||
         (!string.IsNullOrWhiteSpace(CoordinateSystem) && !string.IsNullOrWhiteSpace(target.CoordinateSystem) && CoordinateSystem!=target.CoordinateSystem) ||
         (!string.IsNullOrWhiteSpace(ElevationDatum) && !string.IsNullOrWhiteSpace(target.ElevationDatum) && ElevationDatum!=target.ElevationDatum));
    public bool Matches(ModelContext? target)=> UnitMode=="wspro-native" && target?.UnitMode==UnitMode &&
        !string.IsNullOrWhiteSpace(CoordinateSystem) && !string.IsNullOrWhiteSpace(ElevationDatum) &&
        !string.IsNullOrWhiteSpace(ProfileRevision) && !string.IsNullOrWhiteSpace(target.ProfileRevision) &&
        CoordinateSystem==target.CoordinateSystem && ElevationDatum==target.ElevationDatum;
}
