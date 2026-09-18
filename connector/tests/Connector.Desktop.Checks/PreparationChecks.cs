using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Connector.Desktop.Bridge;

internal static class PreparationChecks
{
    public static async Task RunAsync(string evidenceRoot)
    {
        var workspace = new LocalWorkspace(Path.Combine(Path.GetFullPath(evidenceRoot), "preparation-" + Guid.NewGuid().ToString("N")));
        var inbox = new ExportInbox(workspace);
        var service = new PublicationPreparation(workspace, inbox);
        int count = 0;
        void Check(bool ok, string title) { if (!ok) throw new Exception("FAIL: " + title); count++; Console.WriteLine("PASS: " + title); }
        const string csv = "## table=wn_node\ntable,node_id,x,y,z,custom_field\nwn_node,N1,0,0,1,RetainedValue\nwn_node,N2,10,20,2,\n## table=wn_pipe\ntable,us_node_id,ds_node_id,length,diameter\nwn_pipe,N1,N2,22,100\n";
        async Task<ExportReceipt> Inspect(string text, string filename = "network.csv", int unreadable = 0)
        {
            using var source = new MemoryStream(Encoding.UTF8.GetBytes(text));
            return await inbox.ReceiveAsync(new(Guid.NewGuid(), "Test Network", "fixture", "tests", filename, unreadable), source, default);
        }
        var receipt = await Inspect(csv);
        var report = await service.PrepareAsync(receipt.Intent.RequestId, default);
        Check(report.State == "Prepared" && report.Nodes == 2 && report.Links == 1, "Valid CSV creates a local package");
        var manifest = JsonSerializer.Deserialize<PackageManifest>(await File.ReadAllTextAsync(Path.Combine(report.Directory!, "manifest.json")), ExportInbox.Json)!;
        Check(manifest.RequestId == receipt.Intent.RequestId && manifest.ConversionMethod == "v4", "Manifest associates source request and translation method");
        var sourceBytes = await File.ReadAllBytesAsync(Path.Combine(report.Directory!, manifest.Source.Name));
        Check(sourceBytes.SequenceEqual(Encoding.UTF8.GetBytes(csv)) && Convert.ToHexString(SHA256.HashData(sourceBytes)) == receipt.Sha256, "Packaged source exactly matches the inspected bytes");
        var viewable = await File.ReadAllBytesAsync(Path.Combine(report.Directory!, manifest.Viewable.Name));
        Check(Convert.ToHexString(SHA256.HashData(viewable)) == manifest.Viewable.Sha256, "Viewable checksum matches the manifest");
        var text = Encoding.ASCII.GetString(viewable);
        Check(text.Contains("RetainedValue") && text.Split("=IFCPIPESEGMENT(").Length - 1 == 1 && text.Split("=IFCFLOWFITTING(").Length - 1 == 2, "Supported property and all fixture elements reach the viewable");
        Check((await new PublicationPreparation(workspace, inbox).LatestAsync(receipt.Intent.RequestId, default))?.PreparationId == report.PreparationId, "Preparation report survives service restart");
        await File.WriteAllTextAsync(Path.Combine(workspace.Exports, receipt.Intent.RequestId + ".source"), csv.Replace("N1", "X1"));
        var changed = await service.PrepareAsync(receipt.Intent.RequestId, default);
        Check(changed.State == "Blocked" && changed.Blockers.Any(b => b.Contains("checksum")), "Same-size source tampering is blocked");
        Check(File.Exists(Path.Combine(report.Directory!, "manifest.json")), "Blocked retry preserves the previously committed package");
        var missing = await Inspect(csv);
        File.Delete(Path.Combine(workspace.Exports, missing.Intent.RequestId + ".source"));
        Check((await service.PrepareAsync(missing.Intent.RequestId, default)).State == "Blocked", "Missing source is blocked");
        var unreadable = await Inspect(csv, unreadable: 1);
        Check((await service.PrepareAsync(unreadable.Intent.RequestId, default)).State == "Blocked", "Unreadable source fields block preparation");
        foreach (var sample in new[] {
            (csv.Replace("N2,10,20", "N2,,20"), "coordinates"),
            (csv.Replace("wn_pipe,N1,N2", "wn_pipe,N1,N9"), "endpoint"),
            (csv.Replace("N2,10,20", "N1,10,20"), "duplicate"),
            (csv.Replace("N2,10,20,2", "N2,0,0,1"), "coincident"),
            (csv.Replace("RetainedValue", "Réseau"), "international text")
        })
        {
            var item = await Inspect(sample.Item1);
            Check((await service.PrepareAsync(item.Intent.RequestId, default)).State == "Blocked", "Block incomplete viewable: " + sample.Item2);
        }
        const string inp = "[JUNCTIONS]\nN1 1 0\nN2 2 0\n[PIPES]\nP1 N1 N2 22 100 100 0 Open\n[COORDINATES]\nN1 0 0\nN2 10 20\n[OPTIONS]\nUNITS LPS\n[END]\n";
        var inpReceipt = await Inspect(inp, "network.inp");
        Check((await service.PrepareAsync(inpReceipt.Intent.RequestId, default)).State == "Prepared", "Supported INP creates a package with warnings");
        const string pumpDefinition = "## table=wn_pump\ntable,id,nominal_flow,nominal_speed,triplets\nwn_pump,Curve1,20,1500,curve-data\n";
        const string station = "## table=wn_pst\ntable,us_node_id,ds_node_id,link_suffix,pumps\nwn_pst,N1,N2,2,Curve1\n";
        var stationCsv = csv + station + pumpDefinition;
        var stationReceipt = await Inspect(stationCsv);
        Check(stationReceipt.Metadata!.Network.Links.Total == 2 &&
            stationReceipt.Metadata.NamedElementIndex.Links.Count == 2 &&
            stationReceipt.Metadata.Network.Links.ByType.GetValueOrDefault("pst") == 1,
            "Pump curves do not add spatial links; pipe and pump station count once each");
        Check(stationReceipt.Metadata.AttributeSummary.Pump.Count == 1 &&
            stationReceipt.Metadata.AttributeSummary.Valve.Count == 0,
            "Pump stations contribute to pump rather than valve summary");
        var stationReport = await service.PrepareAsync(stationReceipt.Intent.RequestId, default);
        Check(stationReport.State == "Prepared" && stationReport.Links == 2,
            "Station and reusable pump definition prepare without a false coverage blocker");
        Check(await File.ReadAllTextAsync(Path.Combine(stationReport.Directory!, "source.csv")) == stationCsv,
            "Pump definition is retained byte-for-byte in packaged source");
        var curveReceipt = await Inspect(csv + pumpDefinition);
        Check(curveReceipt.Metadata!.Network.Links.Total == 1 &&
            (await service.PrepareAsync(curveReceipt.Intent.RequestId, default)).State == "Prepared",
            "Unused pump curve does not create a phantom link");
        var badStation = await Inspect(csv + station.Replace("N1,N2,2", "N1,,2") + pumpDefinition);
        Check((await service.PrepareAsync(badStation.Intent.RequestId, default)).State == "Blocked",
            "Missing pump station endpoint still blocks publication");
        var inpPump = await Inspect(inp.Replace("[PIPES]\nP1 N1 N2 22 100 100 0 Open", "[PUMPS]\nP1 N1 N2 POWER 10"), "pump.inp");
        var inpPumpReport = await service.PrepareAsync(inpPump.Intent.RequestId, default);
        Check(inpPump.Metadata!.Network.Links.Total == 1 && inpPumpReport.State == "Prepared" && inpPumpReport.Links == 1,
            "EPANET pumps remain spatial links");
        var cancelReceipt = await Inspect(csv);
        var packages = Directory.GetDirectories(Path.Combine(workspace.Root, "packages")).Length;
        using var cancellation = new CancellationTokenSource();
        try
        {
            await service.PrepareAsync(cancelReceipt.Intent.RequestId, cancellation.Token, _ => cancellation.Cancel());
            throw new Exception("Cancellation was ignored");
        }
        catch (OperationCanceledException) { Check(true, "Cancellation interrupts preparation"); }
        Check(Directory.GetDirectories(Path.Combine(workspace.Root, "packages")).Length == packages, "Cancellation does not commit a package");
        Console.WriteLine(count + " preparation checks passed. Evidence: " + workspace.Root);
    }
}
