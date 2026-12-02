using DiskLens.Core.Model;
using DiskLens.Core.Scanning.Ntfs;

namespace DiskLens.Core.Scanning;

/// <summary>Entry point: picks MFT or enumeration and runs the scan on a background thread.</summary>
public static class DiskScanner
{
    public static Task<ScanResult> ScanAsync(string path, ScanOptions options, ScanProgress progress, CancellationToken ct = default)
        => Task.Factory.StartNew(() => Scan(path, options, progress, ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public static ScanResult Scan(string path, ScanOptions options, ScanProgress progress, CancellationToken ct = default)
    {
        string? fallback = null;
        if (options.Method != ScanMethod.Enumeration && OperatingSystem.IsWindows())
        {
            var reason = NtfsMftScanner.CannotUseReason(path);
            if (reason == null)
            {
                try
                {
                    return new NtfsMftScanner().Scan(path, options, progress, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    if (options.Method == ScanMethod.Mft) throw;
                    fallback = "MFT read failed: " + ex.Message;
                }
            }
            else
            {
                if (options.Method == ScanMethod.Mft) throw new InvalidOperationException(reason);
                fallback = reason;
            }
        }
        else if (options.Method == ScanMethod.Mft)
        {
            throw new PlatformNotSupportedException("MFT scanning is only available on Windows.");
        }

        progress.Files = progress.Folders = progress.Bytes = progress.Errors = 0;
        var r = new ParallelScanner().Scan(path, options, progress, ct);
        r.FallbackReason = fallback;
        return r;
    }
}
