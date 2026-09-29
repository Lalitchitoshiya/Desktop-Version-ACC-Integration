using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Connector.Core.Metadata;

namespace Connector.Desktop.Bridge;

public sealed record PackageReport(Guid RequestId, Guid PreparationId, string State, DateTimeOffset CreatedAt,
    int Nodes, int Links, string? Directory, string? SourceSha256, string? ViewableSha256,
    IReadOnlyList<string> Warnings, IReadOnlyList<string> Blockers);
public sealed record PackageFile(string Name, string Sha256, long SizeBytes);
public sealed record PackageManifest(string SchemaVersion, Guid PreparationId, Guid RequestId,
    string NetworkName, DateTimeOffset CreatedAt, PackageFile Source, PackageFile Viewable,
    int Nodes, int Links, string ConversionMethod, IReadOnlyList<string> Warnings);

public sealed class PublicationPreparation(LocalWorkspace workspace, ExportInbox inbox)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private string Reports => Path.Combine(workspace.Root, "preparation-reports");
    private string Packages => Path.Combine(workspace.Root, "packages");
    public async Task<PackageReport?> LatestAsync(Guid id, CancellationToken ct)
    {
        var path = Path.Combine(Reports, id.ToString("D") + ".json");
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<PackageReport>(await File.ReadAllTextAsync(path, ct), ExportInbox.Json);
    }

    public async Task<PackageReport> PrepareAsync(Guid id, CancellationToken ct, Action<string>? progress = null)
    {
        if (!await gate.WaitAsync(0, ct)) throw new InvalidOperationException("Another package is being prepared.");
        string? temporary = null;
        try
        {
            var preparationId = Guid.NewGuid();
            var warnings = new List<string>();
            var blockers = new List<string>();
            progress?.Invoke("Verifying the saved source...");
            var receipt = await inbox.FindAsync(id, ct)
                ?? throw new InvalidOperationException("Select an existing inspection first.");
            ExportInbox.Validate(receipt.Intent);
            if (receipt.Intent.RequestId != id) throw new InvalidOperationException("The receipt request ID does not match.");
            if (receipt.State != "Inspected" || receipt.Metadata is null || receipt.Intent.UnreadableFieldCount != 0)
                blockers.Add("Source inspection needs attention. Correct the export and inspect it again.");
            warnings.AddRange(receipt.Metadata?.ParseWarnings ?? []);
            var sourcePath = Path.Combine(workspace.Exports, id.ToString("D") + ".source");
            byte[]? source = null;
            if (!File.Exists(sourcePath)) blockers.Add("The saved source is missing. Export the network again.");
            else
            {
                await using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length != receipt.SizeBytes || input.Length > ExportInbox.MaxBytes)
                    blockers.Add("The saved source size changed. Export the network again.");
                else
                {
                    source = new byte[checked((int)input.Length)];
                    await input.ReadExactlyAsync(source, ct);
                    if (Hash(source) != receipt.Sha256)
                        blockers.Add("The saved source checksum changed. Export the network again.");
                }
            }
            NetworkGraph? graph = null;
            if (blockers.Count == 0 && source is not null)
            {
                progress?.Invoke("Checking geometry and source coverage...");
                if (Encoding.UTF8.GetString(source).Any(c => c > 127) || receipt.Intent.NetworkName.Any(c => c > 127))
                    blockers.Add("International characters are not supported by the current viewable writer. Source bytes are retained; preparation is blocked to prevent text loss.");
                using var input = new MemoryStream(source, false);
                graph = await NetworkGraphExtractor.ExtractAsync(input, receipt.Intent.FileName, ct);
                if (graph is null) blockers.Add("The source format has no supported viewable conversion.");
                else ValidateGraph(graph, receipt, blockers);
            }
            warnings.Add("Viewable geometry uses schematic sizes and generic link types. This is not a complete hydraulic or semantic model.");
            warnings.Add("CRS and source units require engineering review; this step does not verify cloud translation or import fidelity.");
            if (receipt.Intent.FileName.EndsWith(".inp", StringComparison.OrdinalIgnoreCase))
                warnings.Add("INP metadata coverage is limited to fields supported by the inherited converter.");
            else warnings.Add("CSV complex fields and normalized text may not round-trip.");

            var now = DateTimeOffset.UtcNow;
            if (blockers.Count != 0)
            {
                var blocked = new PackageReport(id, preparationId, "Blocked", now,
                    graph?.Nodes.Count ?? 0, graph?.Links.Count ?? 0, null, null, null, warnings, blockers);
                await SaveReportAsync(blocked, ct);
                return blocked;
            }

            ct.ThrowIfCancellationRequested();
            progress?.Invoke("Generating the local viewable model...");
            var viewable = IfcWriter.Render(graph!, receipt.Intent.NetworkName)
                ?? throw new InvalidOperationException("The converter did not produce a viewable model.");
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Packages);
            temporary = Path.Combine(Packages, preparationId.ToString("D") + ".partial");
            Directory.CreateDirectory(temporary);
            var sourceName = "source" + Path.GetExtension(receipt.Intent.FileName).ToLowerInvariant();
            var viewableHash = Hash(viewable);
            var manifest = new PackageManifest("1.0", preparationId, id, receipt.Intent.NetworkName, now,
                new(sourceName, receipt.Sha256, source!.LongLength), new("network.ifc", viewableHash, viewable.LongLength),
                graph!.Nodes.Count, graph.Links.Count, "v4", warnings);
            await File.WriteAllBytesAsync(Path.Combine(temporary, sourceName), source, ct);
            await File.WriteAllBytesAsync(Path.Combine(temporary, "network.ifc"), viewable, ct);
            await File.WriteAllTextAsync(Path.Combine(temporary, "manifest.json"),
                JsonSerializer.Serialize(manifest, ExportInbox.Json), ct);
            ct.ThrowIfCancellationRequested();
            var destination = Path.Combine(Packages, preparationId.ToString("D"));
            Directory.Move(temporary, destination);
            temporary = null;
            // Commit completed. Record its result even if cancellation arrives afterwards.
            var prepared = new PackageReport(id, preparationId, "Prepared", now, graph.Nodes.Count, graph.Links.Count,
                destination, receipt.Sha256, viewableHash, warnings, []);
            await SaveReportAsync(prepared, CancellationToken.None);
            return prepared;
        }
        finally
        {
            if (temporary is not null && Directory.Exists(temporary))
            {
                // Only our known staging files, never a recursive deletion of a supplied path.
                foreach (var name in new[] { "source.csv", "source.inp", "network.ifc", "manifest.json" })
                {
                    var path = Path.Combine(temporary, name);
                    if (File.Exists(path)) File.Delete(path);
                }
                Directory.Delete(temporary, false);
            }
            gate.Release();
        }
    }

    private async Task SaveReportAsync(PackageReport report, CancellationToken ct)
    {
        Directory.CreateDirectory(Reports);
        var path = Path.Combine(Reports, report.RequestId.ToString("D") + ".json");
        await File.WriteAllTextAsync(path + ".partial", JsonSerializer.Serialize(report, ExportInbox.Json), ct);
        File.Move(path + ".partial", path, true);
    }
    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static void ValidateGraph(NetworkGraph graph, ExportReceipt receipt, List<string> blockers)
    {
        if (graph.Nodes.Count == 0) blockers.Add("No nodes with usable coordinates were found.");
        if (graph.Nodes.Count != receipt.Metadata!.Network.Nodes.Total || graph.Links.Count != receipt.Metadata.Network.Links.Total)
            blockers.Add($"Geometry coverage differs from inspection: {graph.Nodes.Count}/{receipt.Metadata.Network.Nodes.Total} nodes, {graph.Links.Count}/{receipt.Metadata.Network.Links.Total} links. Missing coordinates or unsupported elements must be resolved.");
        if (graph.Nodes.Any(n => string.IsNullOrWhiteSpace(n.Id)) || graph.Nodes.Select(n => n.Id).Distinct().Count() != graph.Nodes.Count)
            blockers.Add("Node identifiers must be present and unique.");
        if (graph.Links.Any(l => string.IsNullOrWhiteSpace(l.Id)) || graph.Links.Select(l => l.Id).Distinct().Count() != graph.Links.Count)
            blockers.Add("Link identifiers must be present and unique.");
        static bool Finite(double? value) => value is null || double.IsFinite(value.Value);
        if (graph.Nodes.Any(n => !double.IsFinite(n.X) || !double.IsFinite(n.Y) || !Finite(n.Elevation))
            || graph.Links.Any(l => !Finite(l.Length) || !Finite(l.Diameter)))
            blockers.Add("Non-finite coordinates or hydraulic measurements cannot be converted.");
        var nodes = graph.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        if (graph.Links.Any(l => !nodes.ContainsKey(l.UsId) || !nodes.ContainsKey(l.DsId)))
            blockers.Add("Some links reference missing nodes. The viewable would omit those links.");
        if (graph.Links.Any(l => nodes.TryGetValue(l.UsId, out var a) && nodes.TryGetValue(l.DsId, out var b)
            && a.X == b.X && a.Y == b.Y && (a.Elevation ?? 0) == (b.Elevation ?? 0)))
            blockers.Add("Some links have coincident endpoints and cannot form usable geometry.");
    }
}
