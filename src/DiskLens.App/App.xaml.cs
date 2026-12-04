using System.IO;
using System.Windows;
using System.Windows.Threading;
using DiskLens.App.Services;
using DiskLens.App.ViewModels;

namespace DiskLens.App;

public partial class App : Application
{
    private bool _selfTest;
    private string _selfTestLog = "";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        // DiskLens.exe --ui-selftest <folder> [logfile]  – used by CI to prove the UI loads and every view renders
        if (e.Args.Length >= 2 && e.Args[0] == "--ui-selftest")
        {
            _selfTest = true;
            _selfTestLog = e.Args.Length >= 3 ? e.Args[2] : Path.Combine(Path.GetTempPath(), "disklens-ui-selftest.log");
            File.WriteAllText(_selfTestLog, "starting\n");
        }

        ThemeManager.Apply(ThemeManager.LoadSaved());

        MainWindow window;
        try
        {
            window = new MainWindow();
        }
        catch (Exception ex) when (_selfTest)
        {
            File.AppendAllText(_selfTestLog, "FAIL creating window: " + ex + "\n");
            Shutdown(1);
            return;
        }
        MainWindow = window;
        window.Show();

        if (_selfTest)
        {
            _ = RunSelfTest(window, e.Args[1]);
            return;
        }

        // "DiskLens.exe D:\Data" starts scanning right away (also used after "Restart as administrator")
        if (e.Args.Length > 0 && !e.Args[0].StartsWith("-"))
            window.ViewModel.StartScan(e.Args[0]);
    }

    private async Task RunSelfTest(MainWindow window, string folder)
    {
        void Log(string s) => File.AppendAllText(_selfTestLog, s + "\n");
        var vm = window.ViewModel;
        var deadline = DateTime.UtcNow.AddMinutes(3);
        try
        {
            vm.StartScan(folder);
            await Task.Delay(200);
            while (vm.IsScanning && DateTime.UtcNow < deadline) await Task.Delay(100);
            if (vm.Result == null) { Log("FAIL no scan result: " + vm.StatusText); Shutdown(2); return; }
            Log("scan ok: " + vm.StatusText);

            foreach (var mode in Enum.GetValues<ChartMode>())
            {
                vm.ChartMode = mode;
                await Settle();
                Log("chart " + mode + " ok");
            }
            for (int i = 0; i <= (int)RightTab.Errors; i++)
            {
                vm.ActiveTabIndex = i;
                await Settle();
                Log("tab " + (RightTab)i + " ok");
            }
            foreach (var theme in new[] { AppTheme.Dark, AppTheme.Light, AppTheme.System })
            {
                ThemeManager.Apply(theme);
                vm.ActiveTabIndex = (int)RightTab.Chart;
                await Settle();
                vm.ActiveTabIndex = (int)RightTab.Details;
                await Settle();
                Log("theme " + theme + " ok (dark=" + ThemeManager.IsDark + ")");
            }
            vm.ExpandLevelCommand.Execute(3);
            foreach (var d in Enum.GetValues<DisplayMode>()) { vm.DisplayMode = d; await Settle(); }
            foreach (var s in Enum.GetValues<SortMode>()) { vm.SortMode = s; await Settle(); }
            vm.ShowFilesInTree = true; await Settle();
            vm.SizeUnit = DiskLens.Core.Util.SizeUnit.MB; await Settle();
            vm.ActiveTabIndex = (int)RightTab.Search; vm.SearchPattern = "*"; vm.SearchCommand.Execute(null); await Settle();
            vm.ActiveTabIndex = (int)RightTab.Duplicates; vm.DuplicateMinSize = "1"; vm.FindDuplicatesCommand.Execute(null);
            while (vm.IsFindingDuplicates && DateTime.UtcNow < deadline) await Task.Delay(100);
            await Settle();
            Log("duplicates: " + vm.DuplicateSummary);
            Log("OK");
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Log("FAIL " + ex);
            Shutdown(1);
        }
    }

    private static async Task Settle()
    {
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(150);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (_selfTest)
        {
            File.AppendAllText(_selfTestLog, "FAIL unhandled: " + e.Exception + "\n");
            e.Handled = true;
            Shutdown(1);
            return;
        }
        MessageBox.Show(e.Exception.Message + "\n\n" + e.Exception.GetType().Name, "DiskLens – unexpected error",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
