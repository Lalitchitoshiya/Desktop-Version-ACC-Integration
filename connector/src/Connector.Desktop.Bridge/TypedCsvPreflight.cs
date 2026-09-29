using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Connector.Desktop.Bridge;

public sealed record ImportRow(string Table, string Key, Dictionary<string,object?> Values);
public sealed record ImportIssue(string Code, string Table, string Field, int Rows, string Message);
public sealed record ImportPlan(string MappingVersion, string SourceSha256, string PlanSha256, string State,
    Dictionary<string,int> Counts, ImportRow[] Rows, ImportIssue[] Blockers, ImportIssue[] Exclusions,
    string UnitsPolicy, bool ImportEnabled = false);

// Source validation retains scalar candidates; Ruby matches installed destination schema before writes.
public static class TypedCsvPreflight
{
    public const string MappingVersion="wspro-structured-v3";
    public static readonly IReadOnlyDictionary<string,string[]> Fields=new Dictionary<string,string[]> {
        ["wn_node"]=["node_id","x","y","z"],
        ["wn_transfer_node"]=["node_id","x","y","z"],
        ["wn_fixed_head"]=["node_id","x","y"],
        ["wn_reservoir"]=["node_id","x","y"],
        ["wn_pipe"]=["us_node_id","ds_node_id","link_suffix","length","diameter"],
        ["wn_pst"]=["us_node_id","ds_node_id","link_suffix"],
        ["wn_pump"]=["id"],
        ["wn_valve_curve"]=["curve_id"],
        ["wn_prd_curve"]=["curve_id"]
    };
    public static bool IsNode(string table)=>table is "wn_node" or "wn_transfer_node" or "wn_fixed_head" or "wn_reservoir";
    public static bool IsLink(string table)=>table is "wn_pipe" or "wn_pst";
    public static string[] IdentityFields(string table)=>IsLink(table)?["us_node_id","ds_node_id","link_suffix"]:IsNode(table)?["node_id"]:table=="wn_pump"?["id"]:["curve_id"];
    public static ImportPlan Build(byte[] source, bool nativeUnitsAndCrsVerified=false)
    {
        if(source.Length==0 || source.Length>64*1024*1024) throw new InvalidDataException("Source must contain 1 byte to 64 MiB.");
        var hash=Convert.ToHexString(SHA256.HashData(source));
        var text=new UTF8Encoding(false,true).GetString(source).TrimStart('\uFEFF');
        var counts=new Dictionary<string,int>(StringComparer.Ordinal);
        var rows=new List<ImportRow>(); var issues=new Dictionary<(string,string,string),ImportIssue>();
        var exclusions=new Dictionary<(string,string,string),ImportIssue>();
        void Issue(string code,string table,string field,string message,bool excluded=false)
        {
            var dict=excluded?exclusions:issues; var key=(code,table,field);
            if(dict.TryGetValue(key,out var old)) dict[key]=old with {Rows=old.Rows+1};
            else if(dict.Count<2048) dict[key]=new(code,table,field,1,message);
            else throw new InvalidDataException("Too many distinct preflight issues.");
        }
        string? table=null; string[]? header=null;
        var keys=new HashSet<string>(); var nodes=new HashSet<string>(StringComparer.Ordinal);
        using var reader=new StringReader(text); string? line; int lineNo=0;
        while((line=reader.ReadLine()) is not null)
        {
            lineNo++; if(line.Length>1024*1024) throw new InvalidDataException("CSV line exceeds 1 MiB.");
            if(line.Length==0)continue;
            if(lineNo==1 && line.StartsWith(ModelContext.Prefix,StringComparison.Ordinal)) { _=ModelContext.Read(source); continue; }
            if(line.StartsWith("## table=",StringComparison.Ordinal))
            {
                if(table is not null && header is null) throw new InvalidDataException("Missing table header.");
                table=line[9..];
                if(table.Length is <1 or >128 || table.Any(x=>!char.IsAsciiLetterOrDigit(x)&&x!='_') || !counts.TryAdd(table,0))
                    throw new InvalidDataException("Invalid or duplicate table section.");
                header=null;continue;
            }
            if(table is null) throw new InvalidDataException("Rows must follow a table section.");
            var cells=line.Split(',');
            if(header is null)
            {
                if(cells.Length<2 || cells[0]!="table" || cells.Any(x=>string.IsNullOrWhiteSpace(x)||x.Length>128||x.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='_')) ||
                    cells.Distinct(StringComparer.Ordinal).Count()!=cells.Length)
                    throw new InvalidDataException("Invalid or duplicate CSV headers.");
                header=cells;continue;
            }
            if(cells.Length!=header.Length || cells[0]!=table)
                throw new InvalidDataException($"Row/header mismatch at line {lineNo}.");
            if(++counts[table]>100000 || counts.Values.Sum()>100000)throw new InvalidDataException("Preflight supports at most 100,000 rows.");
            if(!Fields.TryGetValue(table,out var supported))
            {Issue("unsupported_table",table,"","Table identity/dependency creation is not supported yet; scalar field matching cannot reconstruct its relationships.");continue;}
            var values=new Dictionary<string,object?>(StringComparer.Ordinal);
            bool valid=true;
            foreach(var field in supported)
            {
                var column=Array.IndexOf(header,field);
                if(column<0 || string.IsNullOrEmpty(cells[column]))
                {Issue("required_field",table,field,"Required mapped value is missing.");valid=false;continue;}
                var value=cells[column];
                if(field=="id" || field.EndsWith("_id",StringComparison.Ordinal) || field=="link_suffix")
                {
                    if(value.Length>128 || value.Any(char.IsControl) || value!=value.Trim())
                    {Issue("invalid_id",table,field,"Identifier must be nonempty, bounded and without surrounding whitespace.");valid=false;}
                    values[field]=value;
                }
                else
                {
                    if(!double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var number) || !double.IsFinite(number)
                        || ((field=="length" || field=="diameter") && number<=0))
                    {Issue("invalid_number",table,field,"Expected a finite native-unit number; length and diameter must be positive.");valid=false;}
                    else values[field]=number;
                }
            }
            for(int i=1;i<header.Length;i++)
            {
                if(supported.Contains(header[i]))continue;
                if(cells[i].Length!=0)
                    {
                    values[header[i]]=cells[i];
                    if(cells[i].StartsWith("#<WSStructure",StringComparison.Ordinal))
                        Issue("source_structure_missing",table,header[i],"Old export contains an object description, not structure records. Re-export the original WS Pro model with the updated script and publish a new version.");
                }
                else Issue("blank_unmapped",table,header[i],"Empty source field; excluded without discarding a populated value.",true);
            }
            var structure=table=="wn_pump"?"triplets":table=="wn_pst"?"pumps":table is "wn_valve_curve" or "wn_prd_curve"?"curve":null;
            if(structure is not null && !values.ContainsKey(structure))Issue("required_structure",table,structure,"Required structure is absent. Re-export the original model with the updated script.");
            if(!valid)continue;
            var identity=IdentityFields(table).Select(f=>values[f]).ToArray();
            var key=JsonSerializer.Serialize(identity);
            if(!keys.Add(table+key)) Issue("duplicate_id",table,"","Duplicate node or pipe endpoint/suffix identity.");
            if(IsNode(table) && !nodes.Add((string)values["node_id"]!)) Issue("duplicate_id",table,"node_id","Node ID is duplicated across node types.");
            rows.Add(new(table,key,values));
        }
        if(table is not null && header is null)throw new InvalidDataException("Missing final section header.");
        foreach(var row in rows.Where(x=>IsLink(x.Table)))
            foreach(var field in new[]{"us_node_id","ds_node_id"})
                if(!nodes.Contains((string)row.Values[field]!)) Issue("missing_endpoint",row.Table,field,"Pipe endpoint does not reference a supported source node.");
        foreach(var empty in counts.Where(x=>x.Value==0))
            Issue("empty_table",empty.Key,"","Empty section requires no row creation.",true);
        if(rows.Count==0)Issue("zero_rows","","","No supported rows are available; zero-row imports cannot succeed.");
        if(!nativeUnitsAndCrsVerified)Issue("units_crs_unverified","","","Source native units and coordinate reference have not been verified against the target; no defaults are inferred.");
        var ordered=rows.OrderBy(x=>IsLink(x.Table)?2:IsNode(x.Table)?1:0).ThenBy(x=>x.Key,StringComparer.Ordinal).ToArray();
        var policy=nativeUnitsAndCrsVerified?"Native units and CRS explicitly confirmed for this source and target":"Unverified: legacy source carries no units/CRS evidence";
        var planHash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
            MappingVersion,hash,ordered,policy,blockers=issues.Values,exclusions=exclusions.Values
        },ExportInbox.Json)));
        return new(MappingVersion,hash,planHash,issues.Count==0?"PreflightPassed":"Blocked",counts,ordered,
            issues.Values.ToArray(),exclusions.Values.ToArray(),policy);
    }
}
