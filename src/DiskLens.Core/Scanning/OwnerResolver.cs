using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Principal;

namespace DiskLens.Core.Scanning;

/// <summary>Thread-safe owner lookup that interns owner names into small integer ids.</summary>
public sealed class OwnerResolver
{
    private readonly ConcurrentDictionary<string, int> _ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _sidNames = new();
    private readonly List<string> _names = new();
    private readonly object _lock = new();

    public List<string> Names => _names;

    public int Intern(string name)
    {
        if (_ids.TryGetValue(name, out var id)) return id;
        lock (_lock)
        {
            if (_ids.TryGetValue(name, out id)) return id;
            id = _names.Count;
            _names.Add(name);
            _ids[name] = id;
            return id;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string TranslateSid(string s)
    {
        try { return new SecurityIdentifier(s).Translate(typeof(NTAccount)).Value; }
        catch { return s; } // orphaned SID – show the raw SID like TreeSize does
    }

    public int Resolve(string path, bool isDirectory)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                FileSystemSecurity sec = isDirectory
                    ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner)
                    : new FileInfo(path).GetAccessControl(AccessControlSections.Owner);
                var sid = sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                if (sid == null) return -1;
                var name = _sidNames.GetOrAdd(sid.Value, TranslateSid);
                return Intern(name);
            }
            else
            {
                // Non-Windows (used for tests): Unix owner via stat is not exposed by the BCL;
                // group everything under the current user.
                return Intern(Environment.UserName);
            }
        }
        catch
        {
            return -1;
        }
    }
}
