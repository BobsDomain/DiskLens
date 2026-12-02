namespace DiskLens.Core.Model;

public static class TreeAggregator
{
    /// <summary>Detach a node (after it was deleted on disk) and update every ancestor's totals.</summary>
    public static void RemoveNode(FsNode node)
    {
        var parent = node.Parent;
        if (parent == null) return;
        parent.Children!.Remove(node);
        bool counted = (node.Flags & NodeFlags.HardLinkDuplicate) == 0;
        long size = counted ? node.Size : 0, alloc = counted ? node.Allocated : 0;
        long files = node.IsDirectory ? node.FileCount : 1;
        long folders = node.IsDirectory ? node.FolderCount + 1 : 0;
        for (var p = parent; p != null; p = p.Parent)
        {
            p.Size -= size;
            p.Allocated -= alloc;
            p.FileCount -= files;
            p.FolderCount -= folders;
        }
        node.Parent = null;
    }

    /// <summary>
    /// Post-order pass: fills Size, Allocated, FileCount, FolderCount, LastWrite/LastAccess
    /// and ErrorCount on every folder, then sorts children by size (descending).
    /// Iterative so very deep trees can't overflow the stack.
    /// </summary>
    public static void Aggregate(FsNode root, bool sortBySize = true)
    {
        var stack = new Stack<(FsNode node, bool visited)>();
        stack.Push((root, false));
        while (stack.Count > 0)
        {
            var (n, visited) = stack.Pop();
            if (!n.IsDirectory) continue;
            if (!visited)
            {
                stack.Push((n, true));
                foreach (var c in n.Children!)
                    if (c.IsDirectory) stack.Push((c, false));
                continue;
            }

            long size = 0, alloc = 0, files = 0, folders = 0, lw = n.LastWriteUtc, la = n.LastAccessUtc;
            int errors = (n.Flags & (NodeFlags.AccessDenied | NodeFlags.Error)) != 0 ? 1 : 0;
            foreach (var c in n.Children!)
            {
                if ((c.Flags & NodeFlags.HardLinkDuplicate) == 0)
                {
                    size += c.Size;
                    alloc += c.Allocated;
                }
                if (c.IsDirectory)
                {
                    files += c.FileCount;
                    folders += c.FolderCount + 1;
                    errors += c.ErrorCount;
                }
                else
                {
                    files++;
                    if ((c.Flags & (NodeFlags.AccessDenied | NodeFlags.Error)) != 0) errors++;
                }
                if (c.LastWriteUtc > lw) lw = c.LastWriteUtc;
                if (c.LastAccessUtc > la) la = c.LastAccessUtc;
            }
            n.Size = size;
            n.Allocated = alloc;
            n.FileCount = files;
            n.FolderCount = folders;
            n.LastWriteUtc = lw;
            n.LastAccessUtc = la;
            n.ErrorCount = errors;
            if (sortBySize)
                n.Children.Sort(static (a, b) => b.Size.CompareTo(a.Size));
            n.Children.TrimExcess();
        }
    }
}
