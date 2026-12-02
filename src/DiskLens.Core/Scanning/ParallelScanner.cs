using System.Collections.Concurrent;
using System.IO.Enumeration;
using DiskLens.Core.Model;
using DiskLens.Core.Native;

namespace DiskLens.Core.Scanning;

/// <summary>
/// Multi-threaded directory enumeration. Uses .NET's FileSystemEnumerable, which on Windows
/// sits directly on NtQueryDirectoryFile with a large buffer, so each directory is read in a
/// handful of kernel calls and file sizes/times/attributes come straight from the listing
/// (no per-file stat). Works on local disks, mapped drives and UNC shares.
/// </summary>
public sealed class ParallelScanner
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private const FileAttributes NeedsExactSize =
        FileAttributes.Compressed | FileAttributes.SparseFile | FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess;

    public ScanResult Scan(string path, ScanOptions options, ScanProgress progress, CancellationToken ct)
    {
        path = Path.GetFullPath(path);
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException(path);

        var started = DateTime.UtcNow;
        var di = new DirectoryInfo(path);
        var root = new FsNode(TrimTrailingSeparator(path), null, true)
        {
            Attributes = di.Attributes,
            CreatedUtc = di.CreationTimeUtc.Ticks,
            LastWriteUtc = di.LastWriteTimeUtc.Ticks,
            LastAccessUtc = di.LastAccessTimeUtc.Ticks,
        };
        root.Flags |= NodeFlags.Root;

        bool isWindows = OperatingSystem.IsWindows();
        long cluster = 4096;
        string? label = null, fs = null;
        long total = 0, free = 0;
        bool remote = path.StartsWith(@"\\", StringComparison.Ordinal);
        if (isWindows)
        {
            var volRoot = Win32.GetVolumeRoot(path);
            cluster = Win32.GetClusterSize(volRoot);
            (label, fs) = Win32.GetVolumeInfo(volRoot);
            if (Win32.GetDiskFreeSpaceExW(path, out _, out var t, out var f)) { total = (long)t; free = (long)f; }
            remote |= Win32.GetDriveTypeW(volRoot) == Win32.DRIVE_REMOTE;
        }
        else
        {
            try { var d = new DriveInfo(path); total = d.TotalSize; free = d.TotalFreeSpace; fs = d.DriveFormat; } catch { }
        }

        var owners = new OwnerResolver();
        var errors = new ConcurrentBag<ScanError>();
        if (options.CollectOwners) root.OwnerId = owners.Resolve(path, true);

        int threads = options.Threads > 0
            ? options.Threads
            : remote ? Math.Max(16, Environment.ProcessorCount * 2) : Math.Max(4, Environment.ProcessorCount);

        // LIFO work stack -> roughly depth-first, keeps the pending set small.
        using var work = new BlockingCollection<(FsNode node, string path)>(new ConcurrentStack<(FsNode, string)>());
        int pending = 1;
        work.Add((root, path));

        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
            BufferSize = remote ? 256 * 1024 : 64 * 1024,
        };

        bool cancelled = false;

        void Worker()
        {
            try
            {
                foreach (var (dir, dirPath) in work.GetConsumingEnumerable(ct))
                {
                    try
                    {
                        ProcessDirectory(dir, dirPath);
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref pending) == 0) work.CompleteAdding();
                    }
                }
            }
            catch (OperationCanceledException) { cancelled = true; }
        }

        void ProcessDirectory(FsNode dir, string dirPath)
        {
            progress.CurrentPath = dirPath;
            var subdirs = new List<(FsNode, string)>();
            try
            {
                var en = new FileSystemEnumerable<FsNode?>(dirPath, (ref FileSystemEntry e) =>
                {
                    bool isDir = e.IsDirectory;
                    var attrs = e.Attributes;
                    var node = new FsNode(e.FileName.ToString(), dir, isDir)
                    {
                        Attributes = attrs,
                        CreatedUtc = e.CreationTimeUtc.UtcTicks,
                        LastWriteUtc = e.LastWriteTimeUtc.UtcTicks,
                        LastAccessUtc = e.LastAccessTimeUtc.UtcTicks,
                    };
                    if (!isDir)
                    {
                        long len = e.Length;
                        node.Size = len;
                        node.Allocated = RoundUp(len, cluster);
                        if (isWindows && options.ExactAllocatedSize && (attrs & NeedsExactSize) != 0)
                        {
                            long c = Win32.GetCompressedSize(e.ToFullPath());
                            if (c >= 0) node.Allocated = RoundUp(c, cluster);
                        }
                    }
                    return node;
                }, enumOptions);

                foreach (var node in en)
                {
                    if (node == null) continue;
                    if (node.IsDirectory)
                    {
                        string childPath = Path.Combine(dirPath, node.Name);
                        if ((node.Attributes & FileAttributes.ReparsePoint) != 0 && !options.FollowReparsePoints)
                        {
                            node.Flags |= NodeFlags.ReparsePoint;
                            dir.Children!.Add(node);
                            continue;
                        }
                        if (IsExcluded(node.Name, options.ExcludeFolders)) continue;
                        dir.Children!.Add(node);
                        Interlocked.Increment(ref progress.Folders);
                        if (options.CollectOwners) node.OwnerId = owners.Resolve(childPath, true);
                        subdirs.Add((node, childPath));
                    }
                    else
                    {
                        dir.Children!.Add(node);
                        Interlocked.Increment(ref progress.Files);
                        Interlocked.Add(ref progress.Bytes, node.Size);
                        if (options.CollectOwners) node.OwnerId = owners.Resolve(Path.Combine(dirPath, node.Name), false);
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                dir.Flags |= NodeFlags.AccessDenied;
                errors.Add(new ScanError(dirPath, ex.Message));
                Interlocked.Increment(ref progress.Errors);
            }
            catch (Exception ex) when (ex is IOException or System.Security.SecurityException)
            {
                dir.Flags |= NodeFlags.Error;
                errors.Add(new ScanError(dirPath, ex.Message));
                Interlocked.Increment(ref progress.Errors);
            }

            foreach (var sd in subdirs)
            {
                Interlocked.Increment(ref pending);
                work.Add(sd);
            }
        }

        var workers = new Thread[threads];
        for (int i = 0; i < threads; i++)
        {
            workers[i] = new Thread(Worker) { IsBackground = true, Name = "DiskLens scan " + i };
            workers[i].Start();
        }
        foreach (var t in workers) t.Join();

        progress.Phase = "Calculating";
        TreeAggregator.Aggregate(root);

        return new ScanResult
        {
            Root = root,
            RootPath = path,
            MethodUsed = ScanMethod.Enumeration,
            StartedUtc = started,
            FinishedUtc = DateTime.UtcNow,
            ClusterSize = cluster,
            VolumeTotalBytes = total,
            VolumeFreeBytes = free,
            VolumeLabel = label,
            FileSystem = fs,
            Owners = owners.Names,
            Errors = errors.ToList(),
            Cancelled = cancelled || ct.IsCancellationRequested,
        };
    }

    internal static long RoundUp(long len, long cluster) => len <= 0 ? 0 : (len + cluster - 1) / cluster * cluster;

    internal static bool IsExcluded(string name, List<string> patterns)
    {
        foreach (var p in patterns)
            if (FileSystemName.MatchesSimpleExpression(p, name, ignoreCase: true)) return true;
        return false;
    }

    internal static string TrimTrailingSeparator(string p)
    {
        if (p.Length > 3 && (p.EndsWith('\\') || p.EndsWith('/'))) return p.TrimEnd('\\', '/');
        return p;
    }
}
