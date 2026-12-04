using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using DiskLens.Core.Analysis;
using DiskLens.Core.Export;
using DiskLens.Core.Model;
using DiskLens.Core.Scanning;
using DiskLens.Core.Util;

namespace DiskLens.App.ViewModels;

public enum RightTab { Chart = 0, Details = 1, Extensions = 2, Age = 3, Owners = 4, TopFiles = 5, Duplicates = 6, Search = 7, Changes = 8, Errors = 9 }

public sealed class MainViewModel : ObservableObject
{
    public static readonly string[] Palette =
    {
        "#2B579A", "#E8833A", "#3A9D5D", "#C0392B", "#8E44AD", "#16A085", "#D4AC0D",
        "#7F8C8D", "#2C3E50", "#E84393", "#0984E3", "#6C5CE7", "#00B894", "#A0522D",
    };

    private readonly IUiServices _ui;
    private CancellationTokenSource? _scanCts, _dupCts;
    private IDisposable? _progressTimer;
    private ScanProgress? _progress;
    private readonly Stopwatch _scanWatch = new();

    public MainViewModel(IUiServices ui)
    {
        _ui = ui;
        ScanCommand = new RelayCommand(p => StartScan(p as string), _ => !IsScanning);
        StopCommand = new RelayCommand(() => _scanCts?.Cancel(), () => IsScanning);
        BrowseCommand = new RelayCommand(Browse, () => !IsScanning);
        RefreshCommand = new RelayCommand(() => StartScan(Result?.RootPath), () => !IsScanning && Result != null);
        OpenScanCommand = new RelayCommand(OpenScan, () => !IsScanning);
        SaveScanCommand = new RelayCommand(SaveScan, () => Result != null);
        CompareCommand = new RelayCommand(Compare, () => Result != null);
        ClearCompareCommand = new RelayCommand(() => SetComparison(null), () => Comparison != null);
        ExportExcelCommand = new RelayCommand(() => Export("xlsx"), () => Result != null);
        ExportHtmlCommand = new RelayCommand(() => Export("html"), () => Result != null);
        ExportCsvCommand = new RelayCommand(() => Export("csv"), () => Result != null);
        ExpandLevelCommand = new RelayCommand(p => ExpandToLevel(Convert.ToInt32(p)), _ => Root != null);
        CollapseAllCommand = new RelayCommand(() => ExpandToLevel(0), () => Root != null);
        GoUpCommand = new RelayCommand(() => { if (SelectedNode?.Parent != null) SelectedNode.Parent.IsSelected = true; }, () => SelectedNode?.Parent != null);
        RestartElevatedCommand = new RelayCommand(() => _ui.RestartElevated(ScanPath), () => !_ui.IsElevated);
        OpenItemCommand = new RelayCommand(p => WithPath(p, _ui.OpenWithShell));
        ExploreItemCommand = new RelayCommand(p => WithPath(p, _ui.ShowInExplorer));
        PropertiesCommand = new RelayCommand(p => WithPath(p, _ui.ShowProperties));
        CopyPathCommand = new RelayCommand(p => WithPath(p, _ui.SetClipboard));
        ScanFolderCommand = new RelayCommand(p => { var n = NodeOf(p); if (n != null) StartScan(n.IsDirectory ? n.FullPath : n.Parent?.FullPath); }, _ => !IsScanning);
        DeleteItemCommand = new RelayCommand(p => DeleteItem(NodeOf(p)), _ => !IsScanning);
        NavigateCommand = new RelayCommand(p => { var n = NodeOf(p); if (n != null) NavigateTo(n.IsDirectory ? n : n.Parent!); });
        FindDuplicatesCommand = new RelayCommand(FindDuplicates, () => Result != null && !IsFindingDuplicates);
        CancelDuplicatesCommand = new RelayCommand(() => _dupCts?.Cancel(), () => IsFindingDuplicates);
        SearchCommand = new RelayCommand(RunSearch, () => Result != null);

        RefreshDrives();
        if (Drives.Count > 0) ScanPath = Drives[0].Root;
        IsElevated = _ui.IsElevated;
        _theme = _ui.SavedTheme;
    }

    // ================================================================== theme

    public IReadOnlyList<AppTheme> Themes { get; } = Enum.GetValues<AppTheme>();
    private AppTheme _theme;
    public AppTheme Theme
    {
        get => _theme;
        set { if (Set(ref _theme, value)) _ui.ApplyTheme(value); }
    }

    // ================================================================== commands

    public RelayCommand ScanCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand BrowseCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand OpenScanCommand { get; }
    public RelayCommand SaveScanCommand { get; }
    public RelayCommand CompareCommand { get; }
    public RelayCommand ClearCompareCommand { get; }
    public RelayCommand ExportExcelCommand { get; }
    public RelayCommand ExportHtmlCommand { get; }
    public RelayCommand ExportCsvCommand { get; }
    public RelayCommand ExpandLevelCommand { get; }
    public RelayCommand CollapseAllCommand { get; }
    public RelayCommand GoUpCommand { get; }
    public RelayCommand RestartElevatedCommand { get; }
    public RelayCommand OpenItemCommand { get; }
    public RelayCommand ExploreItemCommand { get; }
    public RelayCommand PropertiesCommand { get; }
    public RelayCommand CopyPathCommand { get; }
    public RelayCommand ScanFolderCommand { get; }
    public RelayCommand DeleteItemCommand { get; }
    public RelayCommand NavigateCommand { get; }
    public RelayCommand FindDuplicatesCommand { get; }
    public RelayCommand CancelDuplicatesCommand { get; }
    public RelayCommand SearchCommand { get; }

    private IEnumerable<RelayCommand> AllCommands => new[]
    {
        ScanCommand, StopCommand, BrowseCommand, RefreshCommand, OpenScanCommand, SaveScanCommand, CompareCommand,
        ClearCompareCommand, ExportExcelCommand, ExportHtmlCommand, ExportCsvCommand, ExpandLevelCommand, CollapseAllCommand,
        GoUpCommand, RestartElevatedCommand, ScanFolderCommand, DeleteItemCommand, FindDuplicatesCommand,
        CancelDuplicatesCommand, SearchCommand,
    };

    private void UpdateCommands() { foreach (var c in AllCommands) c.RaiseCanExecuteChanged(); }

    // ================================================================== path / drives / options

    public ObservableCollection<DriveItem> Drives { get; } = new();
    public ObservableCollection<string> RecentPaths { get; } = new();

    private string _scanPath = "";
    public string ScanPath { get => _scanPath; set => Set(ref _scanPath, value); }

    public void RefreshDrives()
    {
        Drives.Clear();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                Drives.Add(new DriveItem
                {
                    Root = d.Name, Label = d.VolumeLabel, Total = d.TotalSize, Free = d.TotalFreeSpace,
                    IsNetwork = d.DriveType == DriveType.Network,
                });
            }
            catch { /* drive vanished / not accessible */ }
        }
    }

    public bool IsElevated { get; }
    public IReadOnlyList<ScanMethod> Methods { get; } = new[] { ScanMethod.Auto, ScanMethod.Mft, ScanMethod.Enumeration };

    private ScanMethod _method = ScanMethod.Auto;
    public ScanMethod Method { get => _method; set => Set(ref _method, value); }

    private bool _collectOwners;
    public bool CollectOwners { get => _collectOwners; set => Set(ref _collectOwners, value); }

    private bool _followReparse;
    public bool FollowReparsePoints { get => _followReparse; set => Set(ref _followReparse, value); }

    private string _excludeText = "";
    /// <summary>Semicolon-separated folder name patterns to skip, e.g. "$Recycle.Bin;node_modules".</summary>
    public string ExcludeText { get => _excludeText; set => Set(ref _excludeText, value); }

    private bool _showFilesInTree;
    public bool ShowFilesInTree
    {
        get => _showFilesInTree;
        set { if (Set(ref _showFilesInTree, value)) Root?.Reload(); }
    }

    public IReadOnlyList<DisplayMode> DisplayModes { get; } = Enum.GetValues<DisplayMode>();
    private DisplayMode _displayMode = DisplayMode.Size;
    public DisplayMode DisplayMode
    {
        get => _displayMode;
        set
        {
            if (!Set(ref _displayMode, value)) return;
            if (value == DisplayMode.Allocated && SortMode == SortMode.Size) SortMode = SortMode.Allocated;
            else if (value == DisplayMode.FileCount) SortMode = SortMode.FileCount;
            else if (value == DisplayMode.Size && SortMode is SortMode.Allocated or SortMode.FileCount) SortMode = SortMode.Size;
            Root?.RefreshDisplay();
        }
    }

    public IReadOnlyList<SizeUnit> SizeUnits { get; } = Enum.GetValues<SizeUnit>();
    private SizeUnit _sizeUnit = SizeUnit.Auto;
    public SizeUnit SizeUnit
    {
        get => _sizeUnit;
        set { if (Set(ref _sizeUnit, value)) { Root?.RefreshDisplay(); RefreshActiveTab(force: true); OnPropertyChanged(nameof(SummaryText)); } }
    }

    public IReadOnlyList<SortMode> SortModes { get; } = Enum.GetValues<SortMode>();
    private SortMode _sortMode = SortMode.Size;
    public SortMode SortMode
    {
        get => _sortMode;
        set { if (Set(ref _sortMode, value)) Root?.Reload(); }
    }

    public IEnumerable<FsNode> SortChildren(List<FsNode> children) => SortMode switch
    {
        SortMode.Allocated => children.OrderByDescending(c => c.Allocated),
        SortMode.FileCount => children.OrderByDescending(c => c.IsDirectory ? c.FileCount : 1),
        SortMode.Name => children.OrderByDescending(c => c.IsDirectory).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase),
        SortMode.LastModified => children.OrderByDescending(c => c.LastWriteUtc),
        _ => children.OrderByDescending(c => c.Size),
    };

    // ================================================================== scan state

    private bool _isScanning;
    public bool IsScanning
    {
        get => _isScanning;
        private set { if (Set(ref _isScanning, value)) UpdateCommands(); }
    }

    private string _status = "Ready. Pick a drive or folder and press Scan.";
    public string StatusText { get => _status; private set => Set(ref _status, value); }

    private double _progressValue;
    public double ProgressValue { get => _progressValue; private set => Set(ref _progressValue, value); }

    private bool _progressIndeterminate;
    public bool ProgressIndeterminate { get => _progressIndeterminate; private set => Set(ref _progressIndeterminate, value); }

    private ScanResult? _result;
    public ScanResult? Result
    {
        get => _result;
        private set
        {
            if (!Set(ref _result, value)) return;
            OnPropertyChanged(nameof(HasResult));
            OnPropertyChanged(nameof(HasOwners));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(MethodText));
            OnPropertyChanged(nameof(VolumeUsedFraction));
            OnPropertyChanged(nameof(VolumeText));
            UpdateCommands();
        }
    }

    public bool HasResult => Result != null;
    public bool HasOwners => Result?.Owners.Count > 0;

    public ObservableCollection<NodeViewModel> RootItems { get; } = new();
    public NodeViewModel? Root => RootItems.FirstOrDefault();

    public string MethodText => Result == null ? "" :
        (Result.MethodUsed == ScanMethod.Mft ? "MFT scan" : "Enumeration scan") +
        $" · {Result.Duration.TotalSeconds:0.0}s" + (Result.FallbackReason != null ? " · " + Result.FallbackReason : "") +
        (Result.Cancelled ? " · CANCELLED (partial result)" : "");

    public string SummaryText
    {
        get
        {
            var n = SelectedNode?.Node ?? Result?.Root;
            if (n == null) return "";
            return $"{SizeFormatter.Format(n.Size, SizeUnit)}  ·  allocated {SizeFormatter.Format(n.Allocated, SizeUnit)}  ·  " +
                   $"{n.FileCount:N0} files  ·  {n.FolderCount:N0} folders" + (n.ErrorCount > 0 ? $"  ·  {n.ErrorCount:N0} errors" : "");
        }
    }

    public double VolumeUsedFraction => Result == null || Result.VolumeTotalBytes <= 0 ? 0
        : 1.0 - (double)Result.VolumeFreeBytes / Result.VolumeTotalBytes;

    public string VolumeText => Result == null || Result.VolumeTotalBytes <= 0 ? ""
        : $"{Result.VolumeLabel} ({Result.FileSystem}) · {SizeFormatter.Format(Result.VolumeFreeBytes)} free of {SizeFormatter.Format(Result.VolumeTotalBytes)} · cluster {SizeFormatter.Format(Result.ClusterSize)}";

    private void Browse()
    {
        var p = _ui.PickFolder(ScanPath);
        if (p != null) { ScanPath = p; StartScan(p); }
    }

    public async void StartScan(string? path)
    {
        path = string.IsNullOrWhiteSpace(path) ? ScanPath : path;
        if (string.IsNullOrWhiteSpace(path) || IsScanning) return;
        path = path.Trim().Trim('"');
        if (path.Length == 2 && path[1] == ':') path += "\\";
        if (!Directory.Exists(path)) { _ui.ShowError($"Folder not found:\n{path}"); return; }
        ScanPath = path;
        if (!RecentPaths.Contains(path, StringComparer.OrdinalIgnoreCase)) RecentPaths.Insert(0, path);
        while (RecentPaths.Count > 15) RecentPaths.RemoveAt(RecentPaths.Count - 1);

        var options = new ScanOptions
        {
            Method = Method,
            CollectOwners = CollectOwners,
            FollowReparsePoints = FollowReparsePoints,
            ExcludeFolders = ExcludeText.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        };

        _scanCts = new CancellationTokenSource();
        _progress = new ScanProgress();
        IsScanning = true;
        ProgressIndeterminate = true;
        _scanWatch.Restart();
        _progressTimer = _ui.StartTimer(TimeSpan.FromMilliseconds(250), UpdateProgress);
        try
        {
            var r = await DiskScanner.ScanAsync(path, options, _progress, _scanCts.Token);
            LoadResult(r);
            StatusText = $"Scanned {r.Root.FileCount:N0} files in {r.Root.FolderCount:N0} folders ({SizeFormatter.Format(r.Root.Size)}) in {r.Duration.TotalSeconds:0.0}s" +
                         (r.Errors.Count > 0 ? $" · {r.Errors.Count:N0} folders could not be read" : "");
        }
        catch (OperationCanceledException)
        {
            StatusText = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            StatusText = "Scan failed: " + ex.Message;
            _ui.ShowError(ex.Message);
        }
        finally
        {
            _progressTimer?.Dispose();
            _progressTimer = null;
            IsScanning = false;
            ProgressIndeterminate = false;
            ProgressValue = 0;
        }
    }

    private void UpdateProgress()
    {
        var p = _progress;
        if (p == null) return;
        if (p.Fraction >= 0) { ProgressIndeterminate = false; ProgressValue = p.Fraction * 100; }
        else ProgressIndeterminate = true;
        var cur = p.CurrentPath;
        if (cur.Length > 90) cur = "…" + cur[^89..];
        StatusText = p.Phase == "Reading MFT"
            ? $"Reading MFT… {Math.Max(0, p.Fraction) * 100:0}%  ({_scanWatch.Elapsed:mm\\:ss})"
            : $"{p.Phase}… {Interlocked.Read(ref p.Files):N0} files · {Interlocked.Read(ref p.Folders):N0} folders · {SizeFormatter.Format(Interlocked.Read(ref p.Bytes))} · {_scanWatch.Elapsed:mm\\:ss}   {cur}";
    }

    private void LoadResult(ScanResult r)
    {
        Comparison = null;
        OnPropertyChanged(nameof(HasComparison));
        Result = r;
        RootItems.Clear();
        var root = new NodeViewModel(r.Root, null, this);
        RootItems.Add(root);
        OnPropertyChanged(nameof(Root));
        root.IsExpanded = true;
        root.IsSelected = true;
        ErrorItems = r.Errors.Select(e => new ErrorRow { Path = e.Path, Message = e.Message }).ToList();
        DuplicateRows = new List<DuplicateRow>();
        DuplicateSummary = "";
        SearchResults = new List<FileRow>();
        ChangeItems = new List<ChangeRow>();
        RefreshActiveTab(force: true);
    }

    // ================================================================== tree navigation

    private NodeViewModel? _selected;
    public NodeViewModel? SelectedNode
    {
        get => _selected;
        set
        {
            var old = _selected;
            if (!Set(ref _selected, value)) return;
            if (old != null && old.IsSelected) old.IsSelected = false;
            OnPropertyChanged(nameof(SelectedFolder));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(SelectedPath));
            GoUpCommand.RaiseCanExecuteChanged();
            RefreshActiveTab(force: true);
        }
    }

    /// <summary>The folder the right-hand views are showing (selected item, or its folder for files).</summary>
    public FsNode? SelectedFolder => SelectedNode == null ? null : SelectedNode.Node.IsDirectory ? SelectedNode.Node : SelectedNode.Node.Parent;
    public string SelectedPath => SelectedNode?.Node.FullPath ?? "";

    public void NavigateTo(FsNode target)
    {
        var root = Root;
        if (root == null) return;
        var chain = new List<FsNode>();
        for (var n = target; n != null; n = n.Parent) chain.Add(n);
        chain.Reverse();
        if (!ReferenceEquals(chain[0], root.Node)) return;
        var vm = root;
        for (int i = 1; i < chain.Count; i++)
        {
            vm.IsExpanded = true;
            var next = vm.FindChild(chain[i]);
            if (next == null) break;
            vm = next;
        }
        vm.IsSelected = true;
    }

    private void ExpandToLevel(int level)
    {
        var root = Root;
        if (root == null) return;
        void Walk(NodeViewModel n, int depth)
        {
            if (n.IsPlaceholder || !n.IsDirectory) return;
            bool expand = depth < level || depth == 0 && level > 0;
            n.IsExpanded = expand;
            if (!expand) return;
            foreach (var c in n.Children.ToList()) Walk(c, depth + 1);
        }
        Walk(root, 0);
        if (level == 0) root.IsExpanded = true;
    }

    // ================================================================== right-hand tabs

    private RightTab _activeTab = RightTab.Chart;
    public int ActiveTabIndex
    {
        get => (int)_activeTab;
        set { if (value >= 0 && Set(ref _activeTab, (RightTab)value)) RefreshActiveTab(force: false); }
    }

    private readonly Dictionary<RightTab, FsNode?> _tabState = new();

    private void RefreshActiveTab(bool force)
    {
        var folder = SelectedFolder;
        if (force) _tabState.Clear();
        if (_tabState.TryGetValue(_activeTab, out var shown) && ReferenceEquals(shown, folder)) return;
        _tabState[_activeTab] = folder;
        switch (_activeTab)
        {
            case RightTab.Chart: OnPropertyChanged(nameof(ChartRoot)); break;
            case RightTab.Details: BuildDetails(folder); break;
            case RightTab.Extensions: BuildExtensions(folder); break;
            case RightTab.Age: BuildAge(folder); break;
            case RightTab.Owners: BuildOwners(folder); break;
            case RightTab.TopFiles: BuildTopFiles(folder); break;
        }
    }

    // ---- Chart
    public FsNode? ChartRoot => SelectedFolder;

    public IReadOnlyList<ChartMode> ChartModes { get; } = Enum.GetValues<ChartMode>();
    private ChartMode _chartMode = ChartMode.Treemap;
    public ChartMode ChartMode { get => _chartMode; set => Set(ref _chartMode, value); }

    private int _treemapDepth = 4;
    public int TreemapDepth { get => _treemapDepth; set => Set(ref _treemapDepth, Math.Clamp(value, 1, 12)); }

    // ---- Details
    private List<FileRow> _details = new();
    public List<FileRow> DetailItems { get => _details; private set => Set(ref _details, value); }

    private void BuildDetails(FsNode? folder)
    {
        DetailItems = folder?.Children == null ? new() : folder.Children.Select(c => new FileRow(c, Result, SizeUnit)).ToList();
    }

    // ---- Extensions
    private List<GroupRow> _ext = new(), _cats = new();
    public List<GroupRow> ExtensionItems { get => _ext; private set => Set(ref _ext, value); }
    public List<GroupRow> CategoryItems { get => _cats; private set => Set(ref _cats, value); }

    private void BuildExtensions(FsNode? folder)
    {
        if (folder == null) { ExtensionItems = new(); CategoryItems = new(); return; }
        ExtensionItems = Statistics.ByExtension(folder).Select((s, i) => new GroupRow(s, SizeUnit, Palette[i % Palette.Length])).ToList();
        CategoryItems = Statistics.ByCategory(folder).Select((s, i) => new GroupRow(s, SizeUnit, Palette[i % Palette.Length])).ToList();
    }

    // ---- Age
    public IReadOnlyList<DateKind> DateKinds { get; } = Enum.GetValues<DateKind>();
    private DateKind _ageKind = DateKind.LastWrite;
    public DateKind AgeDateKind
    {
        get => _ageKind;
        set { if (Set(ref _ageKind, value)) BuildAge(SelectedFolder); }
    }
    private List<GroupRow> _age = new();
    public List<GroupRow> AgeItems { get => _age; private set => Set(ref _age, value); }

    private void BuildAge(FsNode? folder)
    {
        AgeItems = folder == null ? new() : Statistics.ByAge(folder, AgeDateKind).Select((s, i) => new GroupRow(s, SizeUnit, Palette[i % Palette.Length])).ToList();
    }

    // ---- Owners
    private List<GroupRow> _owners = new();
    public List<GroupRow> OwnerItems { get => _owners; private set => Set(ref _owners, value); }

    private void BuildOwners(FsNode? folder)
    {
        OwnerItems = folder == null || Result == null || !HasOwners ? new()
            : Statistics.ByOwner(folder, Result).Select((s, i) => new GroupRow(s, SizeUnit, Palette[i % Palette.Length])).ToList();
    }

    // ---- Top files
    public IReadOnlyList<int> TopCounts { get; } = new[] { 100, 250, 500, 1000, 5000 };
    private int _topCount = 100;
    public int TopCount { get => _topCount; set { if (Set(ref _topCount, value)) BuildTopFiles(SelectedFolder); } }

    private bool _topOldest;
    /// <summary>false = largest files, true = oldest files.</summary>
    public bool TopOldest { get => _topOldest; set { if (Set(ref _topOldest, value)) BuildTopFiles(SelectedFolder); } }

    private List<FileRow> _top = new();
    public List<FileRow> TopFiles { get => _top; private set => Set(ref _top, value); }

    private void BuildTopFiles(FsNode? folder)
    {
        if (folder == null) { TopFiles = new(); return; }
        var list = TopOldest ? Statistics.OldestFiles(folder, TopCount) : Statistics.TopFiles(folder, TopCount);
        TopFiles = list.Select(f => new FileRow(f, Result, SizeUnit)).ToList();
    }

    // ---- Duplicates
    private string _dupMin = "1 MB";
    public string DuplicateMinSize { get => _dupMin; set => Set(ref _dupMin, value); }
    private bool _dupNameOnly;
    public bool DuplicateNameOnly { get => _dupNameOnly; set => Set(ref _dupNameOnly, value); }
    private bool _findingDups;
    public bool IsFindingDuplicates { get => _findingDups; private set { if (Set(ref _findingDups, value)) UpdateCommands(); } }
    private List<DuplicateRow> _dupRows = new();
    public List<DuplicateRow> DuplicateRows { get => _dupRows; private set => Set(ref _dupRows, value); }
    private string _dupSummary = "";
    public string DuplicateSummary { get => _dupSummary; private set => Set(ref _dupSummary, value); }

    private async void FindDuplicates()
    {
        var folder = SelectedFolder ?? Result?.Root;
        if (folder == null) return;
        if (!SizeFormatter.TryParse(DuplicateMinSize, out var min)) { _ui.ShowError("Minimum size not understood. Use e.g. 500 KB, 10 MB, 1 GB."); return; }
        _dupCts = new CancellationTokenSource();
        var prog = new DuplicateProgress();
        IsFindingDuplicates = true;
        using var timer = _ui.StartTimer(TimeSpan.FromMilliseconds(300), () =>
            DuplicateSummary = $"{prog.Phase}… {prog.Hashed:N0} / {prog.Candidates:N0} files · {SizeFormatter.Format(Interlocked.Read(ref prog.BytesHashed))} read");
        try
        {
            var groups = await DuplicateFinder.FindAsync(folder, new DuplicateOptions { MinSize = min, MatchNameOnly = DuplicateNameOnly, Threads = 4 }, prog, _dupCts.Token);
            var rows = new List<DuplicateRow>();
            int gi = 1;
            foreach (var g in groups)
            {
                foreach (var f in g.Files) rows.Add(new DuplicateRow(gi, g, f, SizeUnit));
                gi++;
            }
            DuplicateRows = rows;
            DuplicateSummary = groups.Count == 0
                ? $"No duplicates ≥ {SizeFormatter.Format(min)} found in {folder.FullPath}."
                : $"{groups.Count:N0} groups · {rows.Count:N0} files · {SizeFormatter.Format(groups.Sum(g => g.Wasted))} could be freed by keeping one copy of each.";
        }
        catch (OperationCanceledException) { DuplicateSummary = "Cancelled."; }
        catch (Exception ex) { DuplicateSummary = "Failed: " + ex.Message; }
        finally { IsFindingDuplicates = false; }
    }

    // ---- Search
    private string _searchPattern = "*.iso;*.vhdx;*.bak";
    public string SearchPattern { get => _searchPattern; set => Set(ref _searchPattern, value); }
    private string _searchMin = "";
    public string SearchMinSize { get => _searchMin; set => Set(ref _searchMin, value); }
    private string _searchOlderDays = "";
    public string SearchOlderThanDays { get => _searchOlderDays; set => Set(ref _searchOlderDays, value); }
    private bool _searchFolders;
    public bool SearchIncludeFolders { get => _searchFolders; set => Set(ref _searchFolders, value); }
    private List<FileRow> _searchResults = new();
    public List<FileRow> SearchResults { get => _searchResults; private set => Set(ref _searchResults, value); }
    private string _searchSummary = "";
    public string SearchSummary { get => _searchSummary; private set => Set(ref _searchSummary, value); }

    private void RunSearch()
    {
        var folder = SelectedFolder ?? Result?.Root;
        if (folder == null) return;
        var c = new Statistics.SearchCriteria { NamePattern = SearchPattern, IncludeFolders = SearchIncludeFolders };
        if (!string.IsNullOrWhiteSpace(SearchMinSize))
        {
            if (!SizeFormatter.TryParse(SearchMinSize, out var min)) { _ui.ShowError("Minimum size not understood."); return; }
            c.MinSize = min;
        }
        if (!string.IsNullOrWhiteSpace(SearchOlderThanDays))
        {
            if (!int.TryParse(SearchOlderThanDays, out var days)) { _ui.ShowError("'Older than' must be a number of days."); return; }
            c.OlderThan = DateTime.Now.AddDays(-days);
        }
        var res = Statistics.Search(folder, c);
        SearchResults = res.Select(n => new FileRow(n, Result, SizeUnit)).ToList();
        SearchSummary = $"{res.Count:N0} items · {SizeFormatter.Format(res.Where(r => !r.IsDirectory).Sum(r => r.Size))} in {folder.FullPath}" +
                        (res.Count >= c.MaxResults ? " (result limit reached)" : "");
    }

    // ---- Changes (compare with saved scan)
    private SnapshotComparison? _comparison;
    public SnapshotComparison? Comparison { get => _comparison; private set => Set(ref _comparison, value); }
    public bool HasComparison => Comparison != null;
    private List<ChangeRow> _changes = new();
    public List<ChangeRow> ChangeItems { get => _changes; private set => Set(ref _changes, value); }
    private bool _changesIncludeFiles;
    public bool ChangesIncludeFiles
    {
        get => _changesIncludeFiles;
        set { if (Set(ref _changesIncludeFiles, value)) BuildChanges(); }
    }
    private string _changesSummary = "";
    public string ChangesSummary { get => _changesSummary; private set => Set(ref _changesSummary, value); }

    private void Compare()
    {
        if (Result == null) return;
        var file = _ui.OpenFile("DiskLens scan (*.dlscan)|*.dlscan");
        if (file == null) return;
        try
        {
            var old = Snapshot.Load(file);
            if (!string.Equals(Path.GetFullPath(old.RootPath).TrimEnd('\\'), Path.GetFullPath(Result.RootPath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && !_ui.Confirm($"The saved scan is of\n{old.RootPath}\nbut the current scan is of\n{Result.RootPath}.\n\nCompare anyway?", "Different folders"))
                return;
            SetComparison(new SnapshotComparison(old, Result));
            ActiveTabIndex = (int)RightTab.Changes;
        }
        catch (Exception ex) { _ui.ShowError("Could not load scan: " + ex.Message); }
    }

    private void SetComparison(SnapshotComparison? c)
    {
        Comparison = c;
        OnPropertyChanged(nameof(HasComparison));
        BuildChanges();
        Root?.RefreshDisplay();
        UpdateCommands();
    }

    private void BuildChanges()
    {
        if (Comparison == null) { ChangeItems = new(); ChangesSummary = ""; return; }
        var list = Comparison.Changes(ChangesIncludeFiles);
        ChangeItems = list.Take(20000).Select(c => new ChangeRow(c, SizeUnit)).ToList();
        long delta = Comparison.NewRoot.Size - Comparison.OldRoot.Size;
        ChangesSummary = $"Compared with scan from {Comparison.OldScanUtc.ToLocalTime():yyyy-MM-dd HH:mm}: total {(delta >= 0 ? "+" : "−")}{SizeFormatter.Format(Math.Abs(delta))} · {list.Count:N0} changed items";
    }

    // ---- Errors
    private List<ErrorRow> _errors = new();
    public List<ErrorRow> ErrorItems { get => _errors; private set => Set(ref _errors, value); }

    // ================================================================== files: open / save / export

    private void OpenScan()
    {
        var f = _ui.OpenFile("DiskLens scan (*.dlscan)|*.dlscan");
        if (f == null) return;
        try
        {
            var r = Snapshot.Load(f);
            LoadResult(r);
            ScanPath = r.RootPath;
            StatusText = $"Opened saved scan of {r.RootPath} from {r.FinishedUtc.ToLocalTime():yyyy-MM-dd HH:mm}.";
        }
        catch (Exception ex) { _ui.ShowError("Could not open scan: " + ex.Message); }
    }

    private void SaveScan()
    {
        if (Result == null) return;
        var f = _ui.SaveFile("DiskLens scan (*.dlscan)|*.dlscan", SafeName(Result.RootPath) + $"_{DateTime.Now:yyyyMMdd_HHmm}.dlscan");
        if (f == null) return;
        try { Snapshot.Save(Result, f); StatusText = "Scan saved to " + f; }
        catch (Exception ex) { _ui.ShowError("Could not save: " + ex.Message); }
    }

    private int _exportDepth = 3;
    public int ExportDepth { get => _exportDepth; set => Set(ref _exportDepth, value); }
    private bool _exportFiles;
    public bool ExportIncludeFiles { get => _exportFiles; set => Set(ref _exportFiles, value); }

    private void Export(string kind)
    {
        if (Result == null) return;
        var node = SelectedFolder ?? Result.Root;
        string filter = kind switch
        {
            "xlsx" => "Excel workbook (*.xlsx)|*.xlsx",
            "html" => "HTML report (*.html)|*.html",
            _ => "CSV file (*.csv)|*.csv",
        };
        var f = _ui.SaveFile(filter, $"DiskLens_{SafeName(node.FullPath)}_{DateTime.Now:yyyyMMdd_HHmm}.{kind}");
        if (f == null) return;
        var o = new ExportOptions { MaxDepth = ExportDepth, IncludeFiles = ExportIncludeFiles, AgeDate = AgeDateKind };
        try
        {
            switch (kind)
            {
                case "xlsx": ReportExporter.ExportXlsx(Result, node, f, o); break;
                case "html": ReportExporter.ExportHtml(Result, node, f, o); break;
                default: ReportExporter.ExportCsv(Result, node, f, o); break;
            }
            StatusText = "Exported to " + f;
            _ui.OpenWithShell(f);
        }
        catch (Exception ex) { _ui.ShowError("Export failed: " + ex.Message); }
    }

    private static string SafeName(string p)
    {
        var s = new string(p.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
        return s.Length == 0 ? "scan" : s.Length > 60 ? s[..60] : s;
    }

    // ================================================================== item actions

    private static FsNode? NodeOf(object? p) => p switch
    {
        FsNode n => n,
        NodeViewModel vm => vm.Node,
        FileRow r => r.Node,
        DuplicateRow d => d.Node,
        _ => null,
    };

    private void WithPath(object? p, Action<string> action)
    {
        string? path = p switch
        {
            ChangeRow c => Result == null ? null : Path.Combine(Result.RootPath, c.Path == "(root)" ? "" : c.Path),
            ErrorRow e => e.Path,
            string s => s,
            _ => NodeOf(p)?.FullPath,
        };
        if (path == null) return;
        try { action(path); } catch (Exception ex) { _ui.ShowError(ex.Message); }
    }

    private void DeleteItem(FsNode? node)
    {
        if (node == null || node.Parent == null) return;
        var path = node.FullPath;
        var what = node.IsDirectory ? $"the folder\n{path}\n({SizeFormatter.Format(node.Size)}, {node.FileCount:N0} files)" : $"the file\n{path}\n({SizeFormatter.Format(node.Size)})";
        if (!_ui.Confirm($"Move {what}\nto the Recycle Bin?", "Delete")) return;
        if (!_ui.DeleteToRecycleBin(path, out var err)) { _ui.ShowError("Delete failed: " + err); return; }

        var parent = node.Parent;
        TreeAggregator.RemoveNode(node);
        // update the tree view model
        var parentVm = FindVm(parent);
        parentVm?.Reload();
        for (var p = parentVm; p != null; p = p.Parent) p.RefreshAll();
        DuplicateRows = DuplicateRows.Where(d => !ReferenceEquals(d.Node, node)).ToList();
        SearchResults = SearchResults.Where(d => !ReferenceEquals(d.Node, node)).ToList();
        RefreshActiveTab(force: true);
        OnPropertyChanged(nameof(SummaryText));
        StatusText = $"Moved to Recycle Bin: {path}";
    }

    private NodeViewModel? FindVm(FsNode node)
    {
        var root = Root;
        if (root == null) return null;
        var chain = new List<FsNode>();
        for (var n = node; n != null; n = n.Parent) chain.Add(n);
        chain.Reverse();
        var vm = root;
        for (int i = 1; i < chain.Count; i++)
        {
            var next = vm.Children.FirstOrDefault(c => ReferenceEquals(c.Node, chain[i]));
            if (next == null) return null;
            vm = next;
        }
        return vm;
    }
}
