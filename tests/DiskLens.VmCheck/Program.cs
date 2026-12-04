using DiskLens.App.ViewModels;
using DiskLens.Core.Model;

var ui = new FakeUi();
var vm = new MainViewModel(ui);
var dir = args.Length > 0 ? args[0] : "/usr/share/doc";
vm.StartScan(dir);
var sw = System.Diagnostics.Stopwatch.StartNew();
while (vm.IsScanning && sw.Elapsed.TotalSeconds < 60) { Thread.Sleep(50); ui.Pump(); }
ui.Pump();
int fail = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  PASS " : "  FAIL ") + what); if (!ok) fail++; }
Check(vm.Result != null, "scan via view model: " + vm.StatusText);
Check(vm.Root != null && vm.Root.Children.Count > 0, "root loaded with children");
Check(vm.SelectedNode == vm.Root, "root selected");
foreach (var tab in Enum.GetValues<RightTab>()) vm.ActiveTabIndex = (int)tab;
vm.ActiveTabIndex = (int)RightTab.Details; Check(vm.DetailItems.Count == vm.Result!.Root.Children!.Count, "details rows");
vm.ActiveTabIndex = (int)RightTab.Extensions; Check(vm.ExtensionItems.Count > 0, "extensions");
vm.ActiveTabIndex = (int)RightTab.Age; Check(vm.AgeItems.Sum(a => a.Files) == vm.Result.Root.FileCount, "age covers all files");
vm.ActiveTabIndex = (int)RightTab.TopFiles; Check(vm.TopFiles.Count > 0, "top files");
vm.DisplayMode = DisplayMode.Percent; Check(vm.Root!.Children[0].ValueText.EndsWith("%"), "percent display");
vm.DisplayMode = DisplayMode.FileCount; vm.SortMode = SortMode.Name; vm.ShowFilesInTree = true;
vm.ExpandLevelCommand.Execute(3);
var deep = vm.Result.Root.DescendantsAndSelf().Where(n => n.IsDirectory).OrderByDescending(n => n.Depth).First();
vm.NavigateTo(deep); Check(vm.SelectedNode?.Node == deep, "navigate to deepest folder");
vm.NavigateTo(vm.Result.Root); vm.SearchPattern = "*"; vm.SearchCommand.Execute(null); Check(vm.SearchResults.Count > 0, "search: " + vm.SearchSummary);
vm.SizeUnit = DiskLens.Core.Util.SizeUnit.MB;
// delete flow (fake recycle bin just deletes the file in a temp copy)
var victim = vm.Result.Root.Files().First();
long before = vm.Result.Root.Size;
ui.DeleteForReal = false;
vm.DeleteItemCommand.Execute(victim);
Check(vm.Result.Root.Size == before - victim.Size, "delete updates totals");
Check(vm.Theme == AppTheme.Dark, "theme starts from saved setting");
vm.Theme = AppTheme.Light; Check(ui.Applied == AppTheme.Light, "theme change applied");
Console.WriteLine(fail == 0 ? "VM OK" : "VM FAILURES: " + fail);
return fail;

sealed class FakeUi : IUiServices
{
    private readonly List<Action> _queue = new();
    private readonly List<(TimeSpan, Action)> _timers = new();
    public bool DeleteForReal;
    public string? PickFolder(string? initial) => null;
    public string? SaveFile(string filter, string defaultName) => null;
    public string? OpenFile(string filter) => null;
    public void OpenWithShell(string path) { }
    public void ShowInExplorer(string path) { }
    public void ShowProperties(string path) { }
    public void SetClipboard(string text) { }
    public bool Confirm(string message, string title) => true;
    public void ShowError(string message) => Console.WriteLine("ERROR: " + message);
    public void ShowInfo(string message) { }
    public bool DeleteToRecycleBin(string path, out string? error) { error = null; return true; }
    public void RestartElevated(string? scanPath) { }
    public bool IsElevated => false;
    public void Post(Action action) { lock (_queue) _queue.Add(action); }
    public IDisposable StartTimer(TimeSpan interval, Action tick) => new D();
    public void Pump() { }
    public AppTheme SavedTheme => AppTheme.Dark;
    public AppTheme Applied = AppTheme.System;
    public void ApplyTheme(AppTheme theme) => Applied = theme;
    sealed class D : IDisposable { public void Dispose() { } }
}
