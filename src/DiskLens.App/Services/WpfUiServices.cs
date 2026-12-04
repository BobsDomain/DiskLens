using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using DiskLens.App.ViewModels;
using Microsoft.Win32;

namespace DiskLens.App.Services;

public sealed class WpfUiServices : IUiServices
{
    private readonly Window _owner;
    public WpfUiServices(Window owner) => _owner = owner;

    public string? PickFolder(string? initial)
    {
        var dlg = new OpenFolderDialog { Title = "Select a drive or folder to scan" };
        if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial)) dlg.InitialDirectory = initial;
        return dlg.ShowDialog(_owner) == true ? dlg.FolderName : null;
    }

    public string? SaveFile(string filter, string defaultName)
    {
        var dlg = new SaveFileDialog { Filter = filter, FileName = defaultName, AddExtension = true };
        return dlg.ShowDialog(_owner) == true ? dlg.FileName : null;
    }

    public string? OpenFile(string filter)
    {
        var dlg = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        return dlg.ShowDialog(_owner) == true ? dlg.FileName : null;
    }

    public void OpenWithShell(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    public void ShowInExplorer(string path)
    {
        if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
        else Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    public void ShowProperties(string path)
    {
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            lpVerb = "properties",
            lpFile = path,
            nShow = 5,
            fMask = SEE_MASK_INVOKEIDLIST,
        };
        ShellExecuteEx(ref info);
    }

    public void SetClipboard(string text) => Clipboard.SetText(text);

    public bool Confirm(string message, string title)
        => MessageBox.Show(_owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public void ShowError(string message) => MessageBox.Show(_owner, message, "DiskLens", MessageBoxButton.OK, MessageBoxImage.Warning);
    public void ShowInfo(string message) => MessageBox.Show(_owner, message, "DiskLens", MessageBoxButton.OK, MessageBoxImage.Information);

    public bool DeleteToRecycleBin(string path, out string? error)
    {
        var op = new SHFILEOPSTRUCT
        {
            hwnd = new System.Windows.Interop.WindowInteropHelper(_owner).Handle,
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING,
        };
        int rc = SHFileOperation(ref op);
        if (rc != 0) { error = $"error 0x{rc:X}"; return false; }
        if (op.fAnyOperationsAborted) { error = "cancelled"; return false; }
        if (File.Exists(path) || Directory.Exists(path)) { error = "the item is still there (in use?)"; return false; }
        error = null;
        return true;
    }

    public bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public void RestartElevated(string? scanPath)
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = string.IsNullOrEmpty(scanPath) ? "" : $"\"{scanPath.TrimEnd('\\')}\"",
            };
            Process.Start(psi);
            Application.Current.Shutdown();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // user clicked "No" on the UAC prompt
        }
    }

    public AppTheme SavedTheme => ThemeManager.Current;

    public void ApplyTheme(AppTheme theme)
    {
        ThemeManager.Apply(theme);
        ThemeManager.Save(theme);
    }

    public void Post(Action action) => _owner.Dispatcher.BeginInvoke(action);

    public IDisposable StartTimer(TimeSpan interval, Action tick)
    {
        var t = new DispatcherTimer(interval, DispatcherPriority.Background, (_, _) => tick(), _owner.Dispatcher);
        t.Start();
        return new TimerHandle(t);
    }

    private sealed class TimerHandle : IDisposable
    {
        private readonly DispatcherTimer _t;
        public TimerHandle(DispatcherTimer t) => _t = t;
        public void Dispose() => _t.Stop();
    }

    // ------------------------------------------------------------------ interop

    private const uint FO_DELETE = 3;
    private const ushort FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMATION = 0x10, FOF_WANTNUKEWARNING = 0x4000;
    private const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);
}
