using System.Runtime.Versioning;
using System.Text;
using DiskLens.Core.Model;
using DiskLens.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace DiskLens.Core.Scanning.Ntfs;

public sealed class NtfsMftScanner
{
    /// <summary>Why MFT scanning can't be used for this path, or null if it can.</summary>
    public static string? CannotUseReason(string path)
    {
        if (!OperatingSystem.IsWindows()) return "MFT scanning is Windows-only.";
        return CannotUseReasonWindows(path);
    }

    [SupportedOSPlatform("windows")]
    private static string? CannotUseReasonWindows(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return "Network paths are scanned by enumeration.";
        if (!Win32.IsElevated()) return "Not running as administrator (MFT read needs admin rights).";
        var root = Win32.GetVolumeRoot(path);
        var type = Win32.GetDriveTypeW(root);
        if (type == Win32.DRIVE_REMOTE) return "Network drive.";
        var (_, fs) = Win32.GetVolumeInfo(root);
        if (!string.Equals(fs, "NTFS", StringComparison.OrdinalIgnoreCase)) return $"File system is {fs}, not NTFS.";
        return null;
    }

    [SupportedOSPlatform("windows")]
    public ScanResult Scan(string path, ScanOptions options, ScanProgress progress, CancellationToken ct)
    {
        path = Path.GetFullPath(path);
        var volRoot = Win32.GetVolumeRoot(path);          // "C:\" or "C:\Mount\Data\"
        string device = VolumeDevicePath(volRoot);
        using SafeFileHandle h = Win32.CreateFileW(device, Win32.GENERIC_READ,
            Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE | Win32.FILE_SHARE_DELETE,
            IntPtr.Zero, Win32.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
            throw new UnauthorizedAccessException($"Cannot open volume {device} (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}).");

        var result = ScanHandle(h, volRoot, path, options, progress, ct);
        var (label, fs) = Win32.GetVolumeInfo(volRoot);
        result.VolumeLabel = label;
        result.FileSystem = fs;
        if (Win32.GetDiskFreeSpaceExW(volRoot, out _, out var t, out var f)) { result.VolumeTotalBytes = (long)t; result.VolumeFreeBytes = (long)f; }

        if (options.CollectOwners) CollectOwners(result, progress, ct);
        return result;
    }

    [SupportedOSPlatform("windows")]
    private static string VolumeDevicePath(string volRoot)
    {
        if (volRoot.Length == 3 && volRoot[1] == ':') return @"\\.\" + volRoot.Substring(0, 2);
        var sb = new StringBuilder(64);
        if (GetVolumeNameForVolumeMountPointW(volRoot, sb, sb.Capacity))
            return sb.ToString().TrimEnd('\\');                // \\?\Volume{guid}
        throw new IOException("Cannot resolve volume device for " + volRoot);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volumeName, int bufferLength);

    /// <summary>
    /// Platform-independent core: read the MFT from <paramref name="handle"/> and build the
    /// tree for <paramref name="scanPath"/>, which must live on the volume mounted at
    /// <paramref name="volumeRoot"/>. Public so the self-tests can feed it an NTFS image.
    /// </summary>
    public ScanResult ScanHandle(SafeFileHandle handle, string volumeRoot, string scanPath,
        ScanOptions options, ScanProgress progress, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var reader = new NtfsMftReader(handle);
        reader.ReadBootSector();
        progress.Phase = "Reading MFT";
        reader.Read(f => progress.Fraction = f, ct);
        progress.Phase = "Building tree";
        progress.Fraction = -1;

        int n = reader.RecordCount;
        // child lists as linked lists in int arrays (cheap for millions of records)
        var firstChild = new int[n];
        var nextSibling = new int[n];
        Array.Fill(firstChild, -1);
        Array.Fill(nextSibling, -1);
        for (int i = n - 1; i >= 0; i--)
        {
            if (i == NtfsMftReader.RootRecord || !reader.IsLinked(i)) continue;
            int p = reader.Parents[i];
            if (p == i) continue;
            nextSibling[i] = firstChild[p];
            firstChild[p] = i;
        }

        // Locate the record for the requested folder.
        string rel = scanPath.Length > volumeRoot.Length ? scanPath.Substring(volumeRoot.Length) : "";
        int start = NtfsMftReader.RootRecord;
        foreach (var part in rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int found = -1;
            for (int c = firstChild[start]; c >= 0; c = nextSibling[c])
                if (string.Equals(reader.Names[c], part, StringComparison.OrdinalIgnoreCase)) { found = c; break; }
            if (found < 0) throw new DirectoryNotFoundException($"'{part}' not found in MFT under {scanPath}");
            start = found;
        }

        var root = new FsNode(ParallelScanner.TrimTrailingSeparator(scanPath), null, true);
        root.Flags |= NodeFlags.Root;
        Fill(root, reader, start);

        // Extra hard-link names, grouped by the folder they live in.
        var extraByParent = new Dictionary<int, List<NtfsMftReader.HardLink>>();
        foreach (var l in reader.ExtraLinks)
        {
            if (l.Parent < 0 || l.Parent >= n || (reader.RecFlags[l.Parent] & NtfsMftReader.F_INUSE) == 0) continue;
            if (l.ParentSeq != 0 && reader.Seq[l.Parent] != l.ParentSeq) continue;
            if (!extraByParent.TryGetValue(l.Parent, out var list)) extraByParent[l.Parent] = list = new();
            list.Add(l);
        }

        var queue = new Stack<(FsNode node, int rec)>();
        queue.Push((root, start));
        long files = 0, folders = 0, bytes = 0;
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (node, rec) = queue.Pop();
            for (int c = firstChild[rec]; c >= 0; c = nextSibling[c])
            {
                bool isDir = (reader.RecFlags[c] & NtfsMftReader.F_DIR) != 0;
                var name = reader.Names[c]!;
                if (isDir && ParallelScanner.IsExcluded(name, options.ExcludeFolders)) continue;
                var child = new FsNode(name, node, isDir);
                Fill(child, reader, c);
                node.Children!.Add(child);
                if (isDir)
                {
                    folders++;
                    if ((child.Attributes & FileAttributes.ReparsePoint) != 0 && !options.FollowReparsePoints)
                        child.Flags |= NodeFlags.ReparsePoint; // contents (if any) belong to another volume / target
                    else
                        queue.Push((child, c));
                }
                else { files++; bytes += child.Size; }
            }
            if (extraByParent.TryGetValue(rec, out var links))
            {
                foreach (var l in links)
                {
                    if ((reader.RecFlags[l.Record] & NtfsMftReader.F_DIR) != 0) continue;
                    var child = new FsNode(l.Name, node, false);
                    Fill(child, reader, l.Record);
                    child.Flags |= NodeFlags.HardLinkDuplicate; // shown, but its bytes are counted only once
                    node.Children!.Add(child);
                    files++;
                }
            }
        }
        progress.Files = files; progress.Folders = folders; progress.Bytes = bytes;
        progress.Phase = "Calculating";
        TreeAggregator.Aggregate(root);

        return new ScanResult
        {
            Root = root,
            RootPath = scanPath,
            MethodUsed = ScanMethod.Mft,
            StartedUtc = started,
            FinishedUtc = DateTime.UtcNow,
            ClusterSize = reader.BytesPerCluster,
            VolumeTotalBytes = reader.VolumeBytes,
            FileSystem = "NTFS",
        };
    }

    private static void Fill(FsNode node, NtfsMftReader r, int rec)
    {
        node.Attributes = (FileAttributes)r.Attrs[rec];
        if (node.IsDirectory) node.Attributes |= FileAttributes.Directory;
        node.CreatedUtc = r.Created[rec];
        node.LastWriteUtc = r.Modified[rec];
        node.LastAccessUtc = r.Accessed[rec];
        if (!node.IsDirectory)
        {
            node.Size = r.Sizes[rec];
            node.Allocated = r.Allocs[rec];
        }
    }

    [SupportedOSPlatform("windows")]
    private static void CollectOwners(ScanResult result, ScanProgress progress, CancellationToken ct)
    {
        progress.Phase = "Reading owners";
        var resolver = new OwnerResolver();
        var items = new List<(FsNode node, string path)>();
        var stack = new Stack<(FsNode, string)>();
        stack.Push((result.Root, result.Root.Name));
        while (stack.Count > 0)
        {
            var (n, p) = stack.Pop();
            items.Add((n, p));
            if (n.Children != null)
                foreach (var c in n.Children) stack.Push((c, Path.Combine(p, c.Name)));
        }
        Parallel.ForEach(items, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount * 2 },
            it => it.node.OwnerId = resolver.Resolve(it.path, it.node.IsDirectory));
        result.Owners.AddRange(resolver.Names);
    }
}
