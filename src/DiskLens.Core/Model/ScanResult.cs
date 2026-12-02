namespace DiskLens.Core.Model;

public enum ScanMethod
{
    Auto,          // MFT when possible (admin + local NTFS), else parallel enumeration
    Mft,           // force direct NTFS Master File Table read
    Enumeration    // parallel directory enumeration (works everywhere incl. UNC shares)
}

public sealed class ScanOptions
{
    public ScanMethod Method { get; set; } = ScanMethod.Auto;
    /// <summary>Worker threads for enumeration. 0 = auto (CPU count, more for network paths).</summary>
    public int Threads { get; set; } = 0;
    /// <summary>Follow junctions / symbolic links / mount points (off by default, like TreeSize).</summary>
    public bool FollowReparsePoints { get; set; } = false;
    /// <summary>Resolve the owner of every file (slower; needed for the Owners view).</summary>
    public bool CollectOwners { get; set; } = false;
    /// <summary>Query exact on-disk size for compressed / sparse / cloud placeholder files.</summary>
    public bool ExactAllocatedSize { get; set; } = true;
    /// <summary>Optional exclude filters (wildcards matched against folder names, e.g. "$Recycle.Bin").</summary>
    public List<string> ExcludeFolders { get; set; } = new();
}

public sealed class ScanResult
{
    public required FsNode Root { get; init; }
    public required string RootPath { get; init; }
    public ScanMethod MethodUsed { get; init; }
    public DateTime StartedUtc { get; init; }
    public DateTime FinishedUtc { get; set; }
    public TimeSpan Duration => FinishedUtc - StartedUtc;
    public long ClusterSize { get; init; } = 4096;
    public long VolumeTotalBytes { get; set; }
    public long VolumeFreeBytes { get; set; }
    public string? VolumeLabel { get; set; }
    public string? FileSystem { get; set; }
    public List<string> Owners { get; init; } = new();
    public List<ScanError> Errors { get; init; } = new();
    public bool Cancelled { get; set; }
    public string? FallbackReason { get; set; }

    public string OwnerName(int id) => id >= 0 && id < Owners.Count ? Owners[id] : "(unknown)";
}

public readonly record struct ScanError(string Path, string Message);

public sealed class ScanProgress
{
    public long Files;
    public long Folders;
    public long Bytes;
    public long Errors;
    public volatile string CurrentPath = string.Empty;
    public volatile string Phase = "Scanning";
    /// <summary>0..1 when known (MFT read), otherwise -1.</summary>
    public double Fraction = -1;
}
