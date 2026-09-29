using Connector.Desktop.Bridge;
using System.IO;
internal static class ModelContextChecks
{
    public static async Task RunAsync(string evidence)
    {
        var root=Path.Combine(evidence,"contexts-"+Guid.NewGuid().ToString("N"));
        var store=new ModelContextStore(root);var target=new TargetIdentity(Guid.NewGuid().ToString(),"Geometry",8);
        var native=new ModelContext("wspro-native",null,null,null);var known=new ModelContext("wspro-native","local-grid-A","local-elevation-A","1");
        int count=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS: "+label);count++;}
        string Bind(string hash,TargetIdentity t,ModelContext? source,ModelContext? destination,string user="user",string client="client")=>ModelContextStore.Binding(hash,t,source,destination,user,client);
        var hash=new string('A',64);var key=Bind(hash,target,native,native);
        Check(await store.ReadAsync(key,default) is null,"Missing context never auto-confirms");
        var item=new ModelContextConfirmation(key,"Verified matching native units","Verified shared local grid and elevation reference",DateTimeOffset.UtcNow);
        await store.SaveAsync(item,default);
        Check(await new ModelContextStore(root).ReadAsync(key,default)==item,"Explicit context survives connector restart");
        foreach(var other in new[]{Bind(new string('B',64),target,native,native),Bind(hash,target with {NetworkId=9},native,native),Bind(hash,target with {DatabaseGuid=Guid.NewGuid().ToString()},native,native),Bind(hash,target,known,native),Bind(hash,target,native,known),Bind(hash,target,native,native,"other"),Bind(hash,target,native,native,"user","other")})
            Check(await store.ReadAsync(other,default) is null,"Changed source, target, metadata or account requires fresh confirmation");
        Check(known.Conflicts(known with {CoordinateSystem="grid-B"}),"Known CRS mismatch cannot be overridden by attestation");
        Check(known.Conflicts(known with {ElevationDatum="datum-B"}),"Known elevation mismatch blocks");
        Check(!native.Matches(native),"Absent metadata never becomes measured matching context");
        store.Forget(key);Check(await store.ReadAsync(key,default) is null,"Verify settings again clears saved confirmation");
        bool rejected=false;try{await store.SaveAsync(item with {UnitsEvidence=""},default);}catch(InvalidDataException){rejected=true;}
        Check(rejected,"Blank confirmation cannot be persisted");
        await store.SaveAsync(item,default);await File.WriteAllTextAsync(Path.Combine(root,"model-context-confirmations",key+".json"),"{}");
        rejected=false;try{await store.ReadAsync(key,default);}catch(InvalidDataException){rejected=true;}
        Check(rejected,"Corrupt confirmation does not authorize import");
        Console.WriteLine(count+" model context checks passed.");
    }
}
