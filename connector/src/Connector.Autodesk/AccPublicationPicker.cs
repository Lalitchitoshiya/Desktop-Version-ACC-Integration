namespace Connector.Autodesk;

public sealed record PublicationChoice(string HubId, string HubName, string ProjectId, string ProjectName,
    string FolderId, string FolderName, string ItemId, string ItemName, string VersionId,
    int? VersionNumber, string? CreatedAt);

// A per-request, per-account browsing context. Only entries returned by prior reads
// can be selected. A candidate filename is not proof of a valid publication package.
public sealed class AccPublicationPicker(AccDiscovery discovery)
{
    private CloudListing hubs = Empty(), projects = Empty(), roots = Empty(), contents = Empty(), versions = Empty();
    private readonly Dictionary<string, CloudEntry> visitedFolders = [];
    private CloudEntry? hub, project, folder, item;
    private static CloudListing Empty() => new([], []);
    public static bool IsPublication(CloudEntry entry) =>
        entry.Type == "items" && entry.Name.EndsWith(".publication.json", StringComparison.OrdinalIgnoreCase);
    private static CloudEntry Require(CloudListing list, string id, string type, bool allowWarnings = false)
    {
        if (list.Warnings.Count != 0 && !allowWarnings) throw new AutodeskException("incomplete_listing", "Resolve listing access warnings before selecting an entry.");
        return list.Entries.SingleOrDefault(x => x.Id == id && x.Type == type)
            ?? throw new AutodeskException("stale_selection", "This selection is no longer in the current listing. Refresh and select again.");
    }
    private void ClearProject()
    {
        project = folder = item = null;
        roots = contents = versions = Empty();
        visitedFolders.Clear();
    }
    public async Task<CloudListing> LoadHubsAsync(CancellationToken ct)
    {
        hubs = projects = Empty(); hub = null; ClearProject();
        return hubs = await discovery.HubsAsync(ct);
    }
    public async Task<CloudListing> SelectHubAsync(string id, CancellationToken ct)
    {
        var selected = Require(hubs, id, "hubs", allowWarnings: true);
        projects = Empty(); hub = selected; ClearProject();
        return projects = await discovery.ProjectsAsync(id, ct);
    }
    public async Task<CloudListing> SelectProjectAsync(string id, CancellationToken ct)
    {
        var selected = Require(projects, id, "projects");
        ClearProject(); project = selected;
        roots = await discovery.TopFoldersAsync(hub!.Id, id, ct);
        return roots;
    }
    public async Task<CloudListing> OpenFolderAsync(string id, CancellationToken ct)
    {
        if (project is null) throw new AutodeskException("stale_selection", "Select a project first.");
        CloudEntry selected;
        if (roots.Entries.Any(x => x.Id == id)) selected = Require(roots, id, "folders");
        else if (contents.Entries.Any(x => x.Id == id)) selected = Require(contents, id, "folders");
        else if (visitedFolders.TryGetValue(id, out var visited)) selected = visited;
        else throw new AutodeskException("stale_selection", "Select a folder from this project's listing.");
        contents = versions = Empty(); folder = selected; item = null;
        var listing = await discovery.ContentsAsync(project.Id, id, ct);
        contents = new(listing.Entries.Where(x => x.Type == "folders" || IsPublication(x)).ToArray(), listing.Warnings);
        if (contents.Warnings.Count == 0) visitedFolders[id] = selected;
        return contents;
    }
    public async Task<CloudListing> SelectPublicationAsync(string id, CancellationToken ct)
    {
        var selected = Require(contents, id, "items");
        if (!IsPublication(selected)) throw new AutodeskException("unsupported_publication", "Select a connector publication record.");
        item = selected; versions = Empty();
        return versions = await discovery.VersionsAsync(project!.Id, id, ct);
    }
    public async Task<PublicationChoice> ConfirmAsync(string versionId, CancellationToken ct)
    {
        _ = Require(versions, versionId, "versions");
        if (hub is null || project is null || folder is null || item is null)
            throw new AutodeskException("stale_selection", "Select a publication and version first.");
        // Recheck that the record remains in the selected folder and exact version exists.
        var currentFolder = await discovery.ContentsAsync(project.Id, folder.Id, ct);
        var currentItem = Require(currentFolder, item.Id, "items");
        if (!IsPublication(currentItem)) throw new AutodeskException("stale_selection", "The publication record changed. Refresh the folder.");
        var currentVersions = await discovery.VersionsAsync(project.Id, item.Id, ct);
        var version = Require(currentVersions, versionId, "versions");
        return new(hub.Id, hub.Name, project.Id, project.Name, folder.Id, folder.Name,
            currentItem.Id, currentItem.Name, version.Id, version.VersionNumber, version.CreatedAt);
    }
}
