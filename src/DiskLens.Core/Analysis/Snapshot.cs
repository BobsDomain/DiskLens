using System.IO.Compression;
using System.Text;
using DiskLens.Core.Model;

namespace DiskLens.Core.Analysis;

/// <summary>
/// Saves / loads a complete scan to a compact compressed file (*.dlscan), so it can be
/// reopened later without rescanning and compared against a newer scan
/// (TreeSize's "Save scan" / "Compare with saved scan").
/// </summary>
public static class Snapshot
{
    private const uint Magic = 0x4E43534C; // "LSCN"
    private const int Version = 1;

    public static void Save(ScanResult r, string file)
    {
        using var fs = File.Create(file);
        using var gz = new BrotliStream(fs, CompressionLevel.Fastest);
        using var w = new BinaryWriter(gz, Encoding.UTF8);
        w.Write(Magic);
        w.Write(Version);
        w.Write(r.RootPath);
        w.Write((int)r.MethodUsed);
        w.Write(r.StartedUtc.Ticks);
        w.Write(r.FinishedUtc.Ticks);
        w.Write(r.ClusterSize);
        w.Write(r.VolumeTotalBytes);
        w.Write(r.VolumeFreeBytes);
        w.Write(r.VolumeLabel ?? "");
        w.Write(r.FileSystem ?? "");
        w.Write(r.Owners.Count);
        foreach (var o in r.Owners) w.Write(o);
        w.Write(r.Errors.Count);
        foreach (var e in r.Errors) { w.Write(e.Path); w.Write(e.Message); }
        WriteNode(w, r.Root);
    }

    private static void WriteNode(BinaryWriter w, FsNode root)
    {
        // pre-order, iterative; each node followed by child count for folders
        var stack = new Stack<FsNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            w.Write(n.Name);
            w.Write((byte)n.Flags);
            w.Write((int)n.Attributes);
            w.Write(n.CreatedUtc);
            w.Write(n.LastWriteUtc);
            w.Write(n.LastAccessUtc);
            w.Write(n.OwnerId);
            if (n.IsDirectory)
            {
                w.Write(n.Children!.Count);
                for (int i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
            }
            else
            {
                w.Write(n.Size);
                w.Write(n.Allocated);
            }
        }
    }

    public static ScanResult Load(string file)
    {
        using var fs = File.OpenRead(file);
        using var gz = new BrotliStream(fs, CompressionMode.Decompress);
        using var r = new BinaryReader(gz, Encoding.UTF8);
        if (r.ReadUInt32() != Magic) throw new InvalidDataException("Not a DiskLens scan file.");
        int ver = r.ReadInt32();
        if (ver > Version) throw new InvalidDataException("Scan file was written by a newer version.");
        string rootPath = r.ReadString();
        var method = (ScanMethod)r.ReadInt32();
        var started = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
        var finished = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
        long cluster = r.ReadInt64(), total = r.ReadInt64(), free = r.ReadInt64();
        string label = r.ReadString(), fsName = r.ReadString();
        var owners = new List<string>();
        int oc = r.ReadInt32();
        for (int i = 0; i < oc; i++) owners.Add(r.ReadString());
        var errors = new List<ScanError>();
        int ec = r.ReadInt32();
        for (int i = 0; i < ec; i++) errors.Add(new ScanError(r.ReadString(), r.ReadString()));

        var root = ReadTree(r);
        TreeAggregator.Aggregate(root);
        return new ScanResult
        {
            Root = root, RootPath = rootPath, MethodUsed = method, StartedUtc = started, FinishedUtc = finished,
            ClusterSize = cluster, VolumeTotalBytes = total, VolumeFreeBytes = free, VolumeLabel = label,
            FileSystem = fsName, Owners = owners, Errors = errors,
        };
    }

    private static FsNode ReadTree(BinaryReader r)
    {
        FsNode? root = null;
        var stack = new Stack<(FsNode dir, int remaining)>();
        do
        {
            FsNode? parent = stack.Count > 0 ? stack.Peek().dir : null;
            string name = r.ReadString();
            var flags = (NodeFlags)r.ReadByte();
            bool isDir = (flags & NodeFlags.Directory) != 0;
            var n = new FsNode(name, parent, isDir)
            {
                Flags = flags,
                Attributes = (FileAttributes)r.ReadInt32(),
                CreatedUtc = r.ReadInt64(),
                LastWriteUtc = r.ReadInt64(),
                LastAccessUtc = r.ReadInt64(),
                OwnerId = r.ReadInt32(),
            };
            if (parent != null)
            {
                parent.Children!.Add(n);
                var top = stack.Pop();
                if (top.remaining > 1) stack.Push((top.dir, top.remaining - 1));
            }
            else root = n;

            if (isDir)
            {
                int count = r.ReadInt32();
                n.Children!.Capacity = count;
                if (count > 0) stack.Push((n, count));
            }
            else
            {
                n.Size = r.ReadInt64();
                n.Allocated = r.ReadInt64();
            }
        } while (stack.Count > 0);
        return root!;
    }
}

public sealed class ChangeEntry
{
    public string Path { get; init; } = "";
    public bool IsDirectory { get; init; }
    public long OldSize { get; init; }
    public long NewSize { get; init; }
    public long Delta => NewSize - OldSize;
    public string Status => OldSize < 0 ? "New" : NewSize < 0 ? "Deleted" : Delta > 0 ? "Grown" : Delta < 0 ? "Shrunk" : "Unchanged";
}

/// <summary>Compares a current scan with an older one (folders, and optionally files).</summary>
public sealed class SnapshotComparison
{
    private readonly Dictionary<string, long> _old = new(StringComparer.OrdinalIgnoreCase);
    public FsNode OldRoot { get; }
    public FsNode NewRoot { get; }
    public DateTime OldScanUtc { get; }

    public SnapshotComparison(ScanResult oldScan, ScanResult newScan)
    {
        OldRoot = oldScan.Root;
        NewRoot = newScan.Root;
        OldScanUtc = oldScan.FinishedUtc;
        Index(OldRoot, "", _old);
    }

    private static void Index(FsNode root, string prefix, Dictionary<string, long> map)
    {
        var stack = new Stack<(FsNode, string)>();
        stack.Push((root, ""));
        while (stack.Count > 0)
        {
            var (n, rel) = stack.Pop();
            map[rel] = n.Size;
            if (n.Children != null)
                foreach (var c in n.Children) stack.Push((c, rel.Length == 0 ? c.Name : rel + "\\" + c.Name));
        }
    }

    public static string RelativePath(FsNode node)
    {
        var parts = new List<string>();
        for (var n = node; n?.Parent != null; n = n.Parent) parts.Add(n.Name);
        parts.Reverse();
        return string.Join("\\", parts);
    }

    /// <summary>Size of the same item in the old scan, or -1 if it didn't exist.</summary>
    public long PreviousSize(FsNode node) => _old.TryGetValue(RelativePath(node), out var s) ? s : -1;

    public List<ChangeEntry> Changes(bool includeFiles = false, long minDelta = 1)
    {
        var current = new Dictionary<string, (long size, bool dir)>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<(FsNode, string)>();
        stack.Push((NewRoot, ""));
        while (stack.Count > 0)
        {
            var (n, rel) = stack.Pop();
            if (n.IsDirectory || includeFiles) current[rel] = (n.Size, n.IsDirectory);
            if (n.Children != null)
                foreach (var c in n.Children) stack.Push((c, rel.Length == 0 ? c.Name : rel + "\\" + c.Name));
        }
        var list = new List<ChangeEntry>();
        foreach (var (rel, (size, dir)) in current)
        {
            long old = _old.TryGetValue(rel, out var o) ? o : -1;
            if (old >= 0 && Math.Abs(size - old) < minDelta) continue;
            list.Add(new ChangeEntry { Path = rel.Length == 0 ? "(root)" : rel, IsDirectory = dir, OldSize = old, NewSize = size });
        }
        var oldDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var st2 = new Stack<(FsNode, string)>();
        st2.Push((OldRoot, ""));
        while (st2.Count > 0)
        {
            var (n, rel) = st2.Pop();
            if ((n.IsDirectory || includeFiles) && !current.ContainsKey(rel) && n.Size >= minDelta)
                list.Add(new ChangeEntry { Path = rel, IsDirectory = n.IsDirectory, OldSize = n.Size, NewSize = -1 });
            if (n.Children != null && current.ContainsKey(rel))
                foreach (var c in n.Children) st2.Push((c, rel.Length == 0 ? c.Name : rel + "\\" + c.Name));
        }
        return list.OrderByDescending(c => Math.Abs((c.NewSize < 0 ? 0 : c.NewSize) - (c.OldSize < 0 ? 0 : c.OldSize))).ToList();
    }
}
