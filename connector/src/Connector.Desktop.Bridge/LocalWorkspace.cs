using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Connector.Desktop.Bridge;

public sealed class LocalWorkspace
{
    public string Root { get; }
    public string SessionFile => Path.Combine(Root, "session.json");
    public string Exports => Path.Combine(Root, "exports");
    public string WebViewData => Path.Combine(Root, "webview");
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CCTech", "AccWaterConnectorDesktop", $"session-{Process.GetCurrentProcess().SessionId}");

    public LocalWorkspace(string? root = null)
    {
        Root = Path.GetFullPath(root ?? DefaultRoot);
        var directory = Directory.CreateDirectory(Root);
        // A local session credential, not an Autodesk token. Same-user processes
        // are inside the trust boundary; other users must not read the bootstrap.
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WindowsIdentity.GetCurrent().User!,
                     new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(acl);
        Directory.CreateDirectory(Exports);
    }
}
