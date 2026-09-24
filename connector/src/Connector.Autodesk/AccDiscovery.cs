using System.Net.Http.Headers;
using System.Text.Json;

namespace Connector.Autodesk;

public sealed record CloudEntry(string Id, string Name, string Type, int? VersionNumber = null, string? CreatedAt = null);
public sealed record CloudListing(IReadOnlyList<CloudEntry> Entries, IReadOnlyList<string> Warnings);

public sealed class AccDiscovery(HttpClient http, IAutodeskAccess access)
{
    private static readonly Uri Origin = new("https://developer.api.autodesk.com");
    public Task<CloudListing> HubsAsync(CancellationToken ct) => ListAsync("/project/v1/hubs", true, ct);
    public Task<CloudListing> ProjectsAsync(string hub, CancellationToken ct) => ListAsync($"/project/v1/hubs/{Id(hub)}/projects", false, ct);
    public Task<CloudListing> TopFoldersAsync(string hub, string project, CancellationToken ct) =>
        ListAsync($"/project/v1/hubs/{Id(hub)}/projects/{Id(project)}/topFolders", false, ct);
    public Task<CloudListing> ContentsAsync(string project, string folder, CancellationToken ct) =>
        ListAsync($"/data/v1/projects/{Id(project)}/folders/{Id(folder)}/contents", false, ct);

    public Task<CloudListing> VersionsAsync(string project, string item, CancellationToken ct) =>
        ListAsync($"/data/v1/projects/{Id(project)}/items/{Id(item)}/versions", false, ct);

    private static string Id(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 1024)
            throw new AutodeskException("invalid_selection", "Select an accessible ACC entry first.");
        return Uri.EscapeDataString(id);
    }

    private async Task<CloudListing> ListAsync(string path, bool accOnly, CancellationToken ct)
    {
        var entries = new List<CloudEntry>();
        var warnings = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        Uri? next = new(Origin, path);
        var collectionPath = next.AbsolutePath;
        while (next is not null)
        {
            // Never forward a bearer token to API-provided third-party pagination URLs.
            if (next.Scheme != "https" || next.Host != Origin.Host || next.Port != 443
                || next.UserInfo.Length != 0 || next.Fragment.Length != 0 || next.AbsolutePath != collectionPath)
                throw new AutodeskException("invalid_pagination", "Autodesk returned an unexpected pagination destination.");
            if (!visited.Add(next.AbsoluteUri) || visited.Count > 1000)
                throw new AutodeskException("incomplete_listing", "The listing could not be completed. Refresh before selecting a destination.");
            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await access.GetAccessTokenAsync(ct));
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var message = (int)response.StatusCode switch
                {
                    401 => "Autodesk authorization is no longer valid. Disconnect locally and reconnect.",
                    403 => "Access denied. Check ACC membership and app provisioning for this account.",
                    429 => "Autodesk is limiting requests. Wait and refresh.",
                    _ => "Autodesk could not complete this listing. Check connectivity and refresh."
                };
                throw new AutodeskException("discovery_failed", message + $" (HTTP {(int)response.StatusCode})");
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = json.RootElement;
            if (root.TryGetProperty("meta", out var meta) && meta.TryGetProperty("warnings", out var apiWarnings)
                && apiWarnings.ValueKind == JsonValueKind.Array && apiWarnings.GetArrayLength() > 0)
                warnings.Add("Autodesk reported access warnings; some projects or regions may be missing. Verify account membership and app provisioning.");
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new AutodeskException("invalid_listing", "Autodesk returned an unexpected list response.");
            foreach (var item in data.EnumerateArray())
            {
                var attributes = item.GetProperty("attributes");
                if (accOnly && (!attributes.TryGetProperty("extension", out var extension) ||
                    extension.GetProperty("type").GetString() != "hubs:autodesk.bim360:Account")) continue;
                var id = item.GetProperty("id").GetString()!;
                var type = item.GetProperty("type").GetString()!;
                var name = attributes.TryGetProperty("displayName", out var display) ? display.GetString()
                    : attributes.TryGetProperty("name", out var named) ? named.GetString() : id;
                int? versionNumber = attributes.TryGetProperty("versionNumber", out var number) &&
                    number.TryGetInt32(out var n) ? n : null;
                var createdAt = attributes.TryGetProperty("createTime", out var created) &&
                    created.ValueKind == JsonValueKind.String ? created.GetString() : null;
                if (ids.Add(id)) entries.Add(new CloudEntry(id, name ?? id, type, versionNumber, createdAt));
            }
            next = null;
            if (root.TryGetProperty("links", out var links) && links.TryGetProperty("next", out var nextLink))
            {
                var href = nextLink.ValueKind == JsonValueKind.String ? nextLink.GetString()
                    : nextLink.ValueKind == JsonValueKind.Object && nextLink.TryGetProperty("href", out var h) ? h.GetString() : null;
                if (!string.IsNullOrWhiteSpace(href)) next = new Uri(Origin, href);
            }
        }
        return new(entries, warnings.Distinct().ToArray());
    }
}
