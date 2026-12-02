using System.Collections.Concurrent;
using System.Security.Cryptography;
using DiskLens.Core.Model;

namespace DiskLens.Core.Analysis;

public sealed class DuplicateGroup
{
    public long FileSize { get; init; }
    public string Hash { get; init; } = "";
    public List<FsNode> Files { get; init; } = new();
    /// <summary>Space that would be freed by keeping only one copy.</summary>
    public long Wasted => FileSize * (Files.Count - 1);
}

public sealed class DuplicateOptions
{
    public long MinSize { get; set; } = 1024 * 1024;     // ignore files under 1 MB by default
    public bool MatchNameOnly { get; set; }               // fast mode: same name + same size, no hashing
    public int Threads { get; set; } = 4;
}

public sealed class DuplicateProgress
{
    public long Candidates;
    public long Hashed;
    public long BytesHashed;
    public volatile string Phase = "";
}

/// <summary>
/// Same approach as TreeSize: group by size, then hash the first 64 KB, then hash the whole
/// file only for the survivors. Never reads files that have a unique size.
/// </summary>
public static class DuplicateFinder
{
    private const int PartialBytes = 64 * 1024;

    public static Task<List<DuplicateGroup>> FindAsync(FsNode root, DuplicateOptions opt, DuplicateProgress progress, CancellationToken ct)
        => Task.Run(() => Find(root, opt, progress, ct), ct);

    public static List<DuplicateGroup> Find(FsNode root, DuplicateOptions opt, DuplicateProgress progress, CancellationToken ct)
    {
        progress.Phase = "Grouping by size";
        var bySize = root.Files()
            .Where(f => f.Size >= opt.MinSize && (f.Flags & NodeFlags.HardLinkDuplicate) == 0)
            .GroupBy(f => opt.MatchNameOnly ? f.Size + "|" + f.Name.ToLowerInvariant() : f.Size.ToString())
            .Where(g => g.Count() > 1)
            .ToList();

        if (opt.MatchNameOnly)
        {
            return bySize.Select(g => new DuplicateGroup { FileSize = g.First().Size, Hash = "(name+size)", Files = g.ToList() })
                         .OrderByDescending(g => g.Wasted).ToList();
        }

        progress.Candidates = bySize.Sum(g => (long)g.Count());
        var pathCache = new ConcurrentDictionary<FsNode, string>();
        string PathOf(FsNode n) => pathCache.GetOrAdd(n, x => x.FullPath);

        // Stage 1: partial hash
        progress.Phase = "Comparing file starts";
        var stage1 = new ConcurrentBag<List<FsNode>>();
        Parallel.ForEach(bySize, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = opt.Threads }, g =>
        {
            var groups = new Dictionary<string, List<FsNode>>();
            foreach (var f in g)
            {
                var h = HashFile(PathOf(f), PartialBytes, progress);
                Interlocked.Increment(ref progress.Hashed);
                if (h == null) continue;
                if (!groups.TryGetValue(h, out var l)) groups[h] = l = new List<FsNode>();
                l.Add(f);
            }
            foreach (var l in groups.Values) if (l.Count > 1) stage1.Add(l);
        });

        // Stage 2: full hash (skip if the file is no bigger than the partial window)
        progress.Phase = "Comparing full contents";
        progress.Hashed = 0;
        progress.Candidates = stage1.Sum(l => (long)l.Count);
        var result = new ConcurrentBag<DuplicateGroup>();
        Parallel.ForEach(stage1, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = opt.Threads }, l =>
        {
            long size = l[0].Size;
            if (size <= PartialBytes)
            {
                result.Add(new DuplicateGroup { FileSize = size, Hash = HashFile(PathOf(l[0]), PartialBytes, progress) ?? "", Files = l });
                Interlocked.Add(ref progress.Hashed, l.Count);
                return;
            }
            var groups = new Dictionary<string, List<FsNode>>();
            foreach (var f in l)
            {
                ct.ThrowIfCancellationRequested();
                var h = HashFile(PathOf(f), long.MaxValue, progress);
                Interlocked.Increment(ref progress.Hashed);
                if (h == null) continue;
                if (!groups.TryGetValue(h, out var g)) groups[h] = g = new List<FsNode>();
                g.Add(f);
            }
            foreach (var (h, g) in groups)
                if (g.Count > 1) result.Add(new DuplicateGroup { FileSize = size, Hash = h, Files = g });
        });

        progress.Phase = "Done";
        return result.OrderByDescending(g => g.Wasted).ToList();
    }

    private static string? HashFile(string path, long maxBytes, DuplicateProgress progress)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 20];
            long remaining = maxBytes;
            int read;
            while (remaining > 0 && (read = fs.Read(buf, 0, (int)Math.Min(buf.Length, remaining))) > 0)
            {
                md5.AppendData(buf, 0, read);
                remaining -= read;
                Interlocked.Add(ref progress.BytesHashed, read);
            }
            return Convert.ToHexString(md5.GetHashAndReset());
        }
        catch
        {
            return null; // locked / access denied: just leave it out
        }
    }
}
