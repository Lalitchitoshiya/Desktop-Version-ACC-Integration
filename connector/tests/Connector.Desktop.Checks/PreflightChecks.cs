using System.IO;
using System.Text;
using Connector.Desktop.Bridge;
internal static class PreflightChecks
{
 public static async Task RunAsync(string evidence)
 {
  int count=0;
  var valid="## table=wn_node\ntable,node_id,x,y,z\nwn_node,N1,0,1,2\nwn_node,N2,3,4,5\n## table=wn_pipe\ntable,us_node_id,ds_node_id,link_suffix,length,diameter\nwn_pipe,N1,N2,1,10,100\n";
  ImportPlan Plan(string csv,bool units=true)=>TypedCsvPreflight.Build(Encoding.UTF8.GetBytes(csv),units);
  void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS: "+name);count++;}
  void Block(string csv,string code,string name)=>Check(Plan(csv).Blockers.Any(x=>x.Code==code),name);
  void Malformed(string csv,string name){try{Plan(csv);throw new Exception("Accepted "+name);}catch(InvalidDataException){Check(true,name);}}
  var context=new ModelContext("wspro-native","LOCAL:D3","LOCAL:D3-height","verified-1");
  var header=ModelContext.Prefix+Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(context,ExportInbox.Json))+"\n";
  Check(Plan(header+valid).State=="PreflightPassed","Context header preserves sectioned CSV parsing");
  Check(ModelContext.Read(Encoding.UTF8.GetBytes(header+valid))!.Matches(context),"Identical configured native context matches");
  Check(!context.Matches(context with {CoordinateSystem="OTHER"}),"Different coordinate systems do not match");
  Check(!context.Matches(context with {ElevationDatum="OTHER"}),"Different elevation datums do not match");
  Check(!context.Matches(context with {UnitMode="user"}),"Display/user unit context does not match native data");
  Check(!context.Matches(context with {ProfileRevision=null}),"Unconfigured target context cannot authorize automatic matching");
  Malformed(ModelContext.Prefix+"invalid!\n"+valid,"Malformed context rejected");
  var plan=Plan(valid);
  Check(plan.State=="PreflightPassed" && plan.Rows.Length==3 && !plan.ImportEnabled,"Typed node/pipe subset passes without authorizing import");
  Check(plan.Rows[0].Table=="wn_node" && plan.Rows[2].Table=="wn_pipe","Nodes precede dependent pipes");
  Check(plan.Rows[0].Values["x"] is double && plan.Rows[0].Values["node_id"] is string,"Plan preserves numeric and identifier types");
  Check(plan.PlanSha256==Plan(valid).PlanSha256,"Deterministic plan hash");
  Check(plan.PlanSha256!=Plan(valid.Replace(",10,100",",11,100")).PlanSha256,"Changed engineering values change plan binding");
  Check(Plan(valid,false).Blockers.Any(x=>x.Code=="units_crs_unverified"),"Legacy unit/CRS context blocks import");
  Block(valid.Replace("N2,3,4,5","N1,3,4,5"),"duplicate_id","Duplicate node ID blocked");
  Block(valid+"wn_pipe,N1,N2,1,10,100\n","duplicate_id","Duplicate pipe identity blocked");
  Check(Plan(valid+"wn_pipe,N1,N2,2,10,100\n").State=="PreflightPassed","Parallel links with distinct suffix supported");
  Block(valid.Replace("wn_pipe,N1,N2","wn_pipe,N1,Missing"),"missing_endpoint","Unresolved endpoint blocked");
  foreach(var value in new[]{"NaN","Infinity","abc","1e999"})
   Block(valid.Replace("N1,0,1,2","N1,"+value+",1,2"),"invalid_number","Reject numeric value "+value);
  Block(valid.Replace(",10,100",",-1,100"),"invalid_number","Negative pipe length blocked");
  Block(valid.Replace(",10,100",",10,0"),"invalid_number","Zero diameter blocked");
  Block(valid.Replace(",x,y,z",",x,y,unknown"),"required_field","Missing required field blocked");
  foreach(var table in new[]{"wn_control","wn_unknown"})
   Block(valid+"## table="+table+"\ntable,id\n"+table+",1\n","unsupported_table","Unsupported populated "+table+" blocked");
  Block(valid+"## table=wn_pump\ntable,id,triplets\nwn_pump,P1,#<WSStructure:0x123>\n","source_structure_missing","Legacy object description requires a new export");
  Block(valid+"## table=wn_pump\ntable,id\nwn_pump,P1\n","required_structure","Missing pump curve cannot pass source checks");
  Check(Plan(valid+"## table=wn_pump\ntable,id,triplets\nwn_pump,P1,CCTECH_JSON_V1:fixture\n").Counts["wn_pump"]==1,"Pump identity retained for Ruby structure validation");
  var scalar=Plan(valid.Replace(",x,y,z",",x,y,z,x_flag,ground_level").Replace("N1,0,1,2","N1,0,1,2,0,8.5").Replace("N2,3,4,5","N2,3,4,5,#1,9.5"));
  Check(scalar.State=="PreflightPassed" && (string)scalar.Rows[0].Values["x_flag"]! =="0" && (string)scalar.Rows[0].Values["ground_level"]! =="8.5","Scalar candidates and flags retained for destination schema matching");
  var reservoir="## table=wn_reservoir\ntable,node_id,x,y\nwn_reservoir,R1,4,5\n";
  Check(Plan(valid.Replace("wn_pipe,N1,N2","wn_pipe,N1,R1")+reservoir).State=="PreflightPassed","Pipe endpoint resolves to reservoir node type");
  Block(valid+reservoir.Replace("R1","N1"),"duplicate_id","Duplicate node across tables blocked");
  var transfer="## table=wn_transfer_node\ntable,node_id,x,y,z,z_flag\nwn_transfer_node,T1,6,7,8,#I\n";
  var withTransfer=valid.Replace("wn_pipe,N1,N2","wn_pipe,T1,N2")+transfer;
  var transferPlan=Plan(withTransfer);
  Check(transferPlan.State=="PreflightPassed" && transferPlan.Rows.Single(x=>x.Table=="wn_transfer_node").Values["node_id"]!.Equals("T1"),"Transfer-node endpoint resolves across sections");
  Check(Array.FindIndex(transferPlan.Rows,x=>x.Table=="wn_transfer_node")<Array.FindIndex(transferPlan.Rows,x=>x.Table=="wn_pipe"),"Transfer node precedes connected pipe");
  Check((string)transferPlan.Rows.Single(x=>x.Table=="wn_transfer_node").Values["z_flag"]! =="#I","Transfer-node flags retained for schema validation");
  Block(valid+transfer.Replace("T1","N1"),"duplicate_id","Transfer node cannot duplicate an ordinary node identity");
  Block(withTransfer.Replace("T1,6,7,8","T1,NaN,7,8"),"invalid_number","Nonfinite transfer-node coordinate blocks");
  Block(withTransfer.Replace("T1,6,7,8","T1,6,7,"),"required_field","Missing transfer-node elevation blocks");
  Block(withTransfer.Replace("wn_pipe,T1,N2","wn_pipe,Missing,N2"),"missing_endpoint","Unknown endpoint still blocks with transfer-node support");
  var blanks=Plan(valid.Replace(",x,y,z",",x,y,z,notes").Replace("N1,0,1,2","N1,0,1,2,").Replace("N2,3,4,5","N2,3,4,5,"));
  Check(blanks.State=="PreflightPassed" && blanks.Exclusions.Single().Rows==2,"Blank unmapped fields counted as exclusions");
  var empty=Plan(valid+"## table=wn_unused\ntable,id\n");
  Check(empty.Exclusions.Any(x=>x.Code=="empty_table"),"Empty unsupported section reported");
  Malformed(valid+"## table=wn_node\ntable,node_id\n","Duplicate section rejected");
  Malformed(valid.Replace("table,node_id,x,y,z","table,node_id,x,x,z"),"Duplicate header rejected");
  Malformed(valid.Replace("wn_node,N1,0,1,2","wn_node,N1,0,1"),"Truncated row rejected");
  Malformed(valid.Replace("wn_node,N1,0,1,2","wn_pipe,N1,0,1,2"),"Wrong section row rejected");
  Block("## table=wn_node\ntable,node_id,x,y,z\n","zero_rows","Zero-row plan cannot succeed");
  Directory.CreateDirectory(evidence);
  await File.WriteAllTextAsync(Path.Combine(evidence,"preflight-result.txt"),count+" checks passed. No WS Pro writes.");
  Console.WriteLine(count+" typed preflight checks passed.");
 }
}
