using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskLens.Core.Native;

[SupportedOSPlatform("windows")]
internal static partial class Win32
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, FILE_SHARE_DELETE = 4;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    public const uint INVALID_FILE_SIZE = 0xFFFFFFFF;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetDiskFreeSpaceW(string lpRootPathName, out uint sectorsPerCluster,
        out uint bytesPerSector, out uint numberOfFreeClusters, out uint totalNumberOfClusters);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetDiskFreeSpaceExW(string lpDirectoryName, out ulong freeBytesAvailable,
        out ulong totalNumberOfBytes, out ulong totalNumberOfFreeBytes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVolumeInformationW(string rootPathName, StringBuilder? volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags,
        StringBuilder? fileSystemNameBuffer, int nFileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVolumePathNameW(string lpszFileName, StringBuilder lpszVolumePathName, int cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern uint GetDriveTypeW(string lpRootPathName);
    public const uint DRIVE_FIXED = 3, DRIVE_REMOTE = 4, DRIVE_REMOVABLE = 2;

    public static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>"C:\" for "C:\Users\rob", "\\server\share\" for UNC paths.</summary>
    public static string GetVolumeRoot(string path)
    {
        var sb = new StringBuilder(1024);
        if (GetVolumePathNameW(path, sb, sb.Capacity)) return sb.ToString();
        return Path.GetPathRoot(path) ?? path;
    }

    public static long GetClusterSize(string volumeRoot)
    {
        if (GetDiskFreeSpaceW(volumeRoot, out var spc, out var bps, out _, out _)) return (long)spc * bps;
        return 4096;
    }

    public static (string label, string fs) GetVolumeInfo(string volumeRoot)
    {
        var label = new StringBuilder(261);
        var fs = new StringBuilder(261);
        if (GetVolumeInformationW(volumeRoot, label, label.Capacity, out _, out _, out _, fs, fs.Capacity))
            return (label.ToString(), fs.ToString());
        return ("", "");
    }

    public static long GetCompressedSize(string path)
    {
        uint low = GetCompressedFileSizeW(path, out uint high);
        if (low == INVALID_FILE_SIZE && Marshal.GetLastWin32Error() != 0) return -1;
        return ((long)high << 32) | low;
    }
}
