using System.Collections.ObjectModel;
using DiskLens.Core.Model;
using DiskLens.Core.Util;

namespace DiskLens.App.ViewModels;

/// <summary>One row of the folder tree. Children are created lazily on first expand.</summary>
public sealed class NodeViewModel : ObservableObject
{
    private static readonly NodeViewModel Placeholder = new();

    private readonly MainViewModel? _main;
    private bool _isExpanded, _isSelected, _loaded;

    private NodeViewModel() { Node = new FsNode("…", null, false); }

    public NodeViewModel(FsNode node, NodeViewModel? parent, MainViewModel main)
    {
        Node = node;
        Parent = parent;
        _main = main;
        if (HasVisibleChildren()) Children.Add(Placeholder);
    }

    public FsNode Node { get; }
    public NodeViewModel? Parent { get; }
    public ObservableCollection<NodeViewModel> Children { get; } = new();
    public bool IsPlaceholder => ReferenceEquals(this, Placeholder);

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!Set(ref _isExpanded, value)) return;
            if (value) EnsureLoaded();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (Set(ref _isSelected, value) && value && _main != null) _main.SelectedNode = this;
        }
    }

    private bool HasVisibleChildren()
    {
        if (Node.Children == null || Node.Children.Count == 0) return false;
        if (_main?.ShowFilesInTree == true) return true;
        foreach (var c in Node.Children) if (c.IsDirectory) return true;
        return false;
    }

    public void EnsureLoaded()
    {
        if (_loaded || _main == null) return;
        _loaded = true;
        Children.Clear();
        foreach (var c in _main.SortChildren(Node.Children!))
        {
            if (!c.IsDirectory && !_main.ShowFilesInTree) continue;
            Children.Add(new NodeViewModel(c, this, _main));
        }
    }

    /// <summary>Re-sorts / re-filters already loaded children (after option changes or a delete).</summary>
    public void Reload()
    {
        if (!_loaded) { if (!IsPlaceholder && Children.Count == 0 && HasVisibleChildren()) Children.Add(Placeholder); return; }
        var expanded = Children.Where(c => c._loaded || c.IsExpanded).ToDictionary(c => c.Node);
        _loaded = false;
        EnsureLoaded();
        for (int i = 0; i < Children.Count; i++)
        {
            if (expanded.TryGetValue(Children[i].Node, out var old))
            {
                Children[i] = old;
                old.Reload();
            }
        }
        RefreshAll();
    }

    public NodeViewModel? FindChild(FsNode node)
    {
        EnsureLoaded();
        return Children.FirstOrDefault(c => ReferenceEquals(c.Node, node));
    }

    // ---- display

    public string Name => Node.IsRoot ? Node.FullPath : Node.Name;
    public string Icon => Node.AccessDenied ? Glyphs.Warning
        : (Node.Flags & NodeFlags.ReparsePoint) != 0 ? Glyphs.Link
        : Node.IsDirectory ? Glyphs.Folder : Glyphs.File;
    public bool IsDirectory => Node.IsDirectory;
    public bool HasError => Node.ErrorCount > 0 || Node.AccessDenied;

    public double Fraction
    {
        get
        {
            var p = Node.Parent;
            if (p == null) return 1.0;
            return (_main?.DisplayMode ?? DisplayMode.Size) switch
            {
                DisplayMode.Allocated => p.Allocated == 0 ? 0 : (double)Node.Allocated / p.Allocated,
                DisplayMode.FileCount => p.FileCount == 0 ? 0 : (double)(Node.IsDirectory ? Node.FileCount : 1) / p.FileCount,
                _ => p.Size == 0 ? 0 : (double)Node.Size / p.Size,
            };
        }
    }

    /// <summary>Width of the percentage bar in pixels (0–60).</summary>
    public double BarWidth => Math.Max(0, Math.Min(1, Fraction)) * 60.0;

    public string ValueText
    {
        get
        {
            var unit = _main?.SizeUnit ?? SizeUnit.Auto;
            return (_main?.DisplayMode ?? DisplayMode.Size) switch
            {
                DisplayMode.Allocated => SizeFormatter.Format(Node.Allocated, unit),
                DisplayMode.FileCount => (Node.IsDirectory ? Node.FileCount : 1).ToString("N0") + " files",
                DisplayMode.Percent => (Fraction * 100).ToString("0.0") + " %",
                _ => SizeFormatter.Format(Node.Size, unit),
            };
        }
    }

    public string Tooltip =>
        $"{Node.FullPath}\nSize: {SizeFormatter.Format(Node.Size)} ({Node.Size:N0} bytes)\n" +
        $"Allocated: {SizeFormatter.Format(Node.Allocated)}\n" +
        (Node.IsDirectory ? $"Files: {Node.FileCount:N0}   Folders: {Node.FolderCount:N0}\n" : "") +
        $"Last modified: {(Node.LastWriteUtc == 0 ? "-" : Node.LastWrite.ToString("g"))}" +
        (Node.ErrorCount > 0 ? $"\nErrors below: {Node.ErrorCount:N0}" : "");

    /// <summary>Change vs. a compared scan, e.g. "+1.2 GB"; empty when not comparing.</summary>
    public string DeltaText
    {
        get
        {
            var cmp = _main?.Comparison;
            if (cmp == null) return "";
            long prev = cmp.PreviousSize(Node);
            if (prev < 0) return "new";
            long d = Node.Size - prev;
            if (d == 0) return "";
            return (d > 0 ? "+" : "−") + SizeFormatter.Format(Math.Abs(d), _main!.SizeUnit);
        }
    }

    public bool DeltaPositive => DeltaText.StartsWith("+") || DeltaText == "new";

    /// <summary>Refresh display text of this node and all loaded descendants.</summary>
    public void RefreshDisplay()
    {
        RefreshAll();
        foreach (var c in Children) if (!c.IsPlaceholder) c.RefreshDisplay();
    }
}
