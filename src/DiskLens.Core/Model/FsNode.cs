using System.Text;

namespace DiskLens.Core.Model;

[Flags]
public enum NodeFlags : byte
{
    None = 0,
    Directory = 1,
    AccessDenied = 2,      // could not enumerate this folder (or read this file's metadata)
    ReparsePoint = 4,      // junction / symlink / mount point – not followed
    Root = 8,
    Error = 16,            // some other I/O error
    HardLinkDuplicate = 32 // extra hard link to an already-counted file (MFT scan)
}

/// <summary>
/// One file or folder in the scanned tree. Kept deliberately compact: a scan of a
/// file server can produce many millions of these.
/// For folders, Size/Allocated/FileCount/FolderCount/LastWrite are aggregates of
/// everything underneath (filled in by <see cref="TreeAggregator"/>).
/// </summary>
public sealed class FsNode
{
    public string Name;
    public FsNode? Parent;
    public List<FsNode>? Children;          // null for files

    public long Size;                        // logical size (bytes)
    public long Allocated;                   // space on disk (bytes)
    public long FileCount;                   // folders: number of files beneath
    public long FolderCount;                 // folders: number of sub-folders beneath
    public long LastWriteUtc;                // ticks; folders: newest change beneath
    public long LastAccessUtc;               // ticks; folders: newest access beneath
    public long CreatedUtc;                  // ticks (the item itself)
    public FileAttributes Attributes;
    public int OwnerId = -1;                 // index into ScanResult.Owners, -1 = unknown
    public int ErrorCount;                   // folders: errors at or below this folder
    public NodeFlags Flags;

    public FsNode(string name, FsNode? parent, bool isDirectory)
    {
        Name = name;
        Parent = parent;
        if (isDirectory)
        {
            Flags |= NodeFlags.Directory;
            Children = new List<FsNode>();
        }
    }

    public bool IsDirectory => (Flags & NodeFlags.Directory) != 0;
    public bool IsRoot => (Flags & NodeFlags.Root) != 0;
    public bool AccessDenied => (Flags & NodeFlags.AccessDenied) != 0;

    public DateTime LastWrite => LastWriteUtc == 0 ? DateTime.MinValue : new DateTime(LastWriteUtc, DateTimeKind.Utc).ToLocalTime();
    public DateTime LastAccess => LastAccessUtc == 0 ? DateTime.MinValue : new DateTime(LastAccessUtc, DateTimeKind.Utc).ToLocalTime();
    public DateTime Created => CreatedUtc == 0 ? DateTime.MinValue : new DateTime(CreatedUtc, DateTimeKind.Utc).ToLocalTime();

    /// <summary>File extension in lower case including the dot (".pdf"), or "" for none.</summary>
    public string Extension
    {
        get
        {
            if (IsDirectory) return string.Empty;
            int dot = Name.LastIndexOf('.');
            if (dot <= 0 || dot == Name.Length - 1) return string.Empty;
            return Name.Substring(dot).ToLowerInvariant();
        }
    }

    public int Depth
    {
        get { int d = 0; for (var p = Parent; p != null; p = p.Parent) d++; return d; }
    }

    /// <summary>Full path. The root node's Name holds the full scan root path.</summary>
    public string FullPath
    {
        get
        {
            if (Parent == null) return Name;
            var parts = new List<string>();
            FsNode? n = this;
            while (n != null) { parts.Add(n.Name); n = n.Parent; }
            parts.Reverse();
            var sb = new StringBuilder(parts[0]);
            char sep = parts[0].Contains('\\') || (parts[0].Length >= 2 && parts[0][1] == ':') ? '\\' : Path.DirectorySeparatorChar;
            for (int i = 1; i < parts.Count; i++)
            {
                if (sb.Length > 0 && sb[^1] != '\\' && sb[^1] != '/') sb.Append(sep);
                sb.Append(parts[i]);
            }
            return sb.ToString();
        }
    }

    public double PercentOfParent
    {
        get
        {
            if (Parent == null || Parent.Size == 0) return Parent == null ? 100.0 : 0.0;
            return Size * 100.0 / Parent.Size;
        }
    }

    /// <summary>Depth-first enumeration of this node and everything beneath (non-recursive).</summary>
    public IEnumerable<FsNode> DescendantsAndSelf()
    {
        var stack = new Stack<FsNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            if (n.Children != null)
                for (int i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
        }
    }

    /// <summary>All files beneath, counting each hard-linked file once.</summary>
    public IEnumerable<FsNode> Files() => DescendantsAndSelf().Where(n => !n.IsDirectory && (n.Flags & NodeFlags.HardLinkDuplicate) == 0);

    /// <summary>Find a descendant by a path relative to this node (case-insensitive).</summary>
    public FsNode? FindRelative(string relative)
    {
        var parts = relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        FsNode? cur = this;
        foreach (var p in parts)
        {
            if (cur?.Children == null) return null;
            cur = cur.Children.FirstOrDefault(c => string.Equals(c.Name, p, StringComparison.OrdinalIgnoreCase));
            if (cur == null) return null;
        }
        return cur;
    }

    public override string ToString() => $"{Name} ({Size:N0} bytes)";
}
