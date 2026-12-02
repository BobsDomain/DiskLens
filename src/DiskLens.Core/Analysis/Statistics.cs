using DiskLens.Core.Model;

namespace DiskLens.Core.Analysis;

public sealed class GroupStat
{
    public string Key { get; init; } = "";
    public string Category { get; init; } = "";
    public long Files { get; set; }
    public long Size { get; set; }
    public long Allocated { get; set; }
    public double PercentSize { get; set; }
    public double PercentFiles { get; set; }
}

public enum DateKind { LastWrite, LastAccess, Created }

public sealed class AgeBucket
{
    public string Label { get; init; } = "";
    public TimeSpan MaxAge { get; init; }   // upper bound (TimeSpan.MaxValue for last)
}

public static class Statistics
{
    // ---------------------------------------------------------------- extensions

    public static List<GroupStat> ByExtension(FsNode root)
    {
        var map = new Dictionary<string, GroupStat>(StringComparer.OrdinalIgnoreCase);
        long totalFiles = 0, totalSize = 0;
        foreach (var f in root.Files())
        {
            var ext = f.Extension;
            if (!map.TryGetValue(ext, out var g))
                map[ext] = g = new GroupStat { Key = ext.Length == 0 ? "(none)" : ext, Category = FileCategories.Of(ext) };
            g.Files++; g.Size += f.Size; g.Allocated += f.Allocated;
            totalFiles++; totalSize += f.Size;
        }
        return Finish(map.Values, totalFiles, totalSize);
    }

    public static List<GroupStat> ByCategory(FsNode root)
    {
        var map = new Dictionary<string, GroupStat>();
        long totalFiles = 0, totalSize = 0;
        foreach (var f in root.Files())
        {
            var cat = FileCategories.Of(f.Extension);
            if (!map.TryGetValue(cat, out var g)) map[cat] = g = new GroupStat { Key = cat, Category = cat };
            g.Files++; g.Size += f.Size; g.Allocated += f.Allocated;
            totalFiles++; totalSize += f.Size;
        }
        return Finish(map.Values, totalFiles, totalSize);
    }

    // ---------------------------------------------------------------- owners

    public static List<GroupStat> ByOwner(FsNode root, ScanResult result)
    {
        var map = new Dictionary<int, GroupStat>();
        long totalFiles = 0, totalSize = 0;
        foreach (var f in root.Files())
        {
            if (!map.TryGetValue(f.OwnerId, out var g))
                map[f.OwnerId] = g = new GroupStat { Key = result.OwnerName(f.OwnerId) };
            g.Files++; g.Size += f.Size; g.Allocated += f.Allocated;
            totalFiles++; totalSize += f.Size;
        }
        return Finish(map.Values, totalFiles, totalSize);
    }

    // ---------------------------------------------------------------- age

    public static readonly AgeBucket[] DefaultAgeBuckets =
    {
        new() { Label = "Less than 1 month", MaxAge = TimeSpan.FromDays(30) },
        new() { Label = "1 – 3 months", MaxAge = TimeSpan.FromDays(91) },
        new() { Label = "3 – 6 months", MaxAge = TimeSpan.FromDays(182) },
        new() { Label = "6 – 12 months", MaxAge = TimeSpan.FromDays(365) },
        new() { Label = "1 – 2 years", MaxAge = TimeSpan.FromDays(730) },
        new() { Label = "2 – 5 years", MaxAge = TimeSpan.FromDays(1826) },
        new() { Label = "More than 5 years", MaxAge = TimeSpan.MaxValue },
    };

    public static long DateOf(FsNode f, DateKind kind) => kind switch
    {
        DateKind.LastAccess => f.LastAccessUtc,
        DateKind.Created => f.CreatedUtc,
        _ => f.LastWriteUtc,
    };

    public static List<GroupStat> ByAge(FsNode root, DateKind kind = DateKind.LastWrite, AgeBucket[]? buckets = null, DateTime? nowUtc = null)
    {
        buckets ??= DefaultAgeBuckets;
        var now = (nowUtc ?? DateTime.UtcNow).Ticks;
        var stats = buckets.Select(b => new GroupStat { Key = b.Label }).ToList();
        var unknown = new GroupStat { Key = "Unknown date" };
        long totalFiles = 0, totalSize = 0;
        foreach (var f in root.Files())
        {
            long t = DateOf(f, kind);
            GroupStat g = unknown;
            if (t > 0)
            {
                var age = TimeSpan.FromTicks(Math.Max(0, now - t));
                for (int i = 0; i < buckets.Length; i++)
                    if (age < buckets[i].MaxAge || i == buckets.Length - 1) { g = stats[i]; break; }
            }
            g.Files++; g.Size += f.Size; g.Allocated += f.Allocated;
            totalFiles++; totalSize += f.Size;
        }
        if (unknown.Files > 0) stats.Add(unknown);
        foreach (var s in stats)
        {
            s.PercentSize = totalSize == 0 ? 0 : s.Size * 100.0 / totalSize;
            s.PercentFiles = totalFiles == 0 ? 0 : s.Files * 100.0 / totalFiles;
        }
        return stats; // keep bucket order
    }

    // ---------------------------------------------------------------- top lists

    public static List<FsNode> TopFiles(FsNode root, int count = 100) => TopBy(root.Files(), count, f => f.Size);

    public static List<FsNode> OldestFiles(FsNode root, int count = 100, DateKind kind = DateKind.LastWrite)
        => TopBy(root.Files().Where(f => DateOf(f, kind) > 0), count, f => -DateOf(f, kind));

    public static List<FsNode> NewestFiles(FsNode root, int count = 100, DateKind kind = DateKind.LastWrite)
        => TopBy(root.Files(), count, f => DateOf(f, kind));

    /// <summary>Largest folders by their own direct file content (not counting sub-folders).</summary>
    public static List<(FsNode folder, long ownSize)> TopFoldersByOwnFiles(FsNode root, int count = 100)
    {
        var list = new List<(FsNode, long)>();
        foreach (var d in root.DescendantsAndSelf())
            if (d.IsDirectory)
                list.Add((d, d.Children!.Where(c => !c.IsDirectory).Sum(c => c.Size)));
        return list.OrderByDescending(x => x.Item2).Take(count).ToList();
    }

    private static List<FsNode> TopBy(IEnumerable<FsNode> items, int count, Func<FsNode, long> key)
    {
        var pq = new PriorityQueue<FsNode, long>(count + 1);
        foreach (var f in items)
        {
            long k = key(f);
            if (pq.Count < count) pq.Enqueue(f, k);
            else if (pq.TryPeek(out _, out var min) && k > min) { pq.Dequeue(); pq.Enqueue(f, k); }
        }
        var result = new List<FsNode>(pq.Count);
        while (pq.Count > 0) result.Add(pq.Dequeue());
        result.Reverse();
        return result;
    }

    // ---------------------------------------------------------------- search

    public sealed class SearchCriteria
    {
        public string? NamePattern { get; set; }        // wildcards, ';' separated: "*.iso;*.vhdx"
        public long MinSize { get; set; }
        public long MaxSize { get; set; } = long.MaxValue;
        public DateTime? OlderThan { get; set; }         // local time
        public DateTime? NewerThan { get; set; }
        public DateKind DateKind { get; set; } = DateKind.LastWrite;
        public bool IncludeFolders { get; set; }
        public int MaxResults { get; set; } = 100_000;
    }

    public static List<FsNode> Search(FsNode root, SearchCriteria c)
    {
        var patterns = (c.NamePattern ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        long older = c.OlderThan?.ToUniversalTime().Ticks ?? long.MaxValue;
        long newer = c.NewerThan?.ToUniversalTime().Ticks ?? long.MinValue;
        var results = new List<FsNode>();
        foreach (var n in root.DescendantsAndSelf())
        {
            if (n == root) continue;
            if (n.IsDirectory && !c.IncludeFolders) continue;
            if (n.Size < c.MinSize || n.Size > c.MaxSize) continue;
            long t = DateOf(n, c.DateKind);
            if (c.OlderThan.HasValue && (t == 0 || t >= older)) continue;
            if (c.NewerThan.HasValue && t <= newer) continue;
            if (patterns.Length > 0 && !patterns.Any(p => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p, n.Name, true)))
                continue;
            results.Add(n);
            if (results.Count >= c.MaxResults) break;
        }
        results.Sort((a, b) => b.Size.CompareTo(a.Size));
        return results;
    }

    private static List<GroupStat> Finish(IEnumerable<GroupStat> groups, long totalFiles, long totalSize)
    {
        var list = groups.OrderByDescending(g => g.Size).ToList();
        foreach (var g in list)
        {
            g.PercentSize = totalSize == 0 ? 0 : g.Size * 100.0 / totalSize;
            g.PercentFiles = totalFiles == 0 ? 0 : g.Files * 100.0 / totalFiles;
        }
        return list;
    }
}
