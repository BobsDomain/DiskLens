using System.IO;
using DiskLens.Core.Analysis;
using DiskLens.Core.Model;
using DiskLens.Core.Util;

namespace DiskLens.App.ViewModels;

public enum DisplayMode { Size, Allocated, FileCount, Percent }
public enum SortMode { Size, Allocated, FileCount, Name, LastModified }
public enum ChartMode { Treemap, Pie, Bars }
public enum AppTheme { System, Light, Dark }

public static class Glyphs
{
    // Segoe MDL2 Assets / Segoe Fluent Icons code points
    public const string Folder = "";
    public const string File = "";
    public const string Warning = "";
    public const string Link = "";
    public const string Drive = "";
    public const string Network = "";
}

/// <summary>Flat row for the Details / Top files / Search grids.</summary>
public sealed class FileRow
{
    public FileRow(FsNode node, ScanResult? result, SizeUnit unit)
    {
        Node = node;
        Owner = result?.OwnerName(node.OwnerId) ?? "";
        Unit = unit;
    }

    private SizeUnit Unit { get; }
    public FsNode Node { get; }
    public string Name => Node.Name;
    public string FullPath => Node.FullPath;
    public string Folder => Node.Parent?.FullPath ?? "";
    public bool IsDirectory => Node.IsDirectory;
    public string Icon => Node.AccessDenied ? Glyphs.Warning : (Node.Flags & NodeFlags.ReparsePoint) != 0 ? Glyphs.Link : Node.IsDirectory ? Glyphs.Folder : Glyphs.File;
    public string Type => Node.IsDirectory ? "Folder" : (Node.Extension.Length > 0 ? Node.Extension.TrimStart('.').ToUpperInvariant() + " file" : "File");
    public long Size => Node.Size;
    public string SizeText => SizeFormatter.Format(Node.Size, Unit);
    public long Allocated => Node.Allocated;
    public string AllocatedText => SizeFormatter.Format(Node.Allocated, Unit);
    public double Percent => Node.PercentOfParent;
    public double Bar => Node.PercentOfParent / 100.0;
    public string PercentText => Node.PercentOfParent.ToString("0.0") + " %";
    public long Files => Node.IsDirectory ? Node.FileCount : 1;
    public string FilesText => Node.IsDirectory ? Node.FileCount.ToString("N0") : "";
    public long Folders => Node.IsDirectory ? Node.FolderCount : 0;
    public string FoldersText => Node.IsDirectory ? Node.FolderCount.ToString("N0") : "";
    public DateTime? LastWrite => Node.LastWriteUtc == 0 ? null : Node.LastWrite;
    public DateTime? LastAccess => Node.LastAccessUtc == 0 ? null : Node.LastAccess;
    public DateTime? Created => Node.CreatedUtc == 0 ? null : Node.Created;
    public string Owner { get; }
    public string Attributes => AttributeLetters(Node.Attributes);
    public string Status => Node.AccessDenied ? "Access denied" : (Node.Flags & NodeFlags.Error) != 0 ? "Error"
        : (Node.Flags & NodeFlags.ReparsePoint) != 0 ? "Junction / link (not followed)"
        : (Node.Flags & NodeFlags.HardLinkDuplicate) != 0 ? "Hard link (counted once)" : "";

    public static string AttributeLetters(FileAttributes a)
    {
        var s = "";
        if ((a & FileAttributes.ReadOnly) != 0) s += "R";
        if ((a & FileAttributes.Hidden) != 0) s += "H";
        if ((a & FileAttributes.System) != 0) s += "S";
        if ((a & FileAttributes.Archive) != 0) s += "A";
        if ((a & FileAttributes.Compressed) != 0) s += "C";
        if ((a & FileAttributes.Encrypted) != 0) s += "E";
        if ((a & FileAttributes.SparseFile) != 0) s += "P";
        if ((a & FileAttributes.Offline) != 0 || ((int)a & 0x00400000) != 0) s += "O";
        if ((a & FileAttributes.ReparsePoint) != 0) s += "L";
        return s;
    }
}

public sealed class GroupRow
{
    public GroupRow(GroupStat s, SizeUnit unit, string color)
    {
        Stat = s; Unit = unit; Color = color;
    }
    private SizeUnit Unit { get; }
    public GroupStat Stat { get; }
    public string Color { get; }
    public string Key => Stat.Key;
    public string Category => Stat.Category;
    public long Size => Stat.Size;
    public string SizeText => SizeFormatter.Format(Stat.Size, Unit);
    public long Allocated => Stat.Allocated;
    public string AllocatedText => SizeFormatter.Format(Stat.Allocated, Unit);
    public long Files => Stat.Files;
    public string FilesText => Stat.Files.ToString("N0");
    public double PercentSize => Stat.PercentSize;
    public string PercentSizeText => Stat.PercentSize.ToString("0.0") + " %";
    public double PercentFiles => Stat.PercentFiles;
    public string PercentFilesText => Stat.PercentFiles.ToString("0.0") + " %";
    /// <summary>0..1 for in-cell bars.</summary>
    public double Bar => Stat.PercentSize / 100.0;
}

public sealed class DuplicateRow
{
    public DuplicateRow(int group, DuplicateGroup g, FsNode file, SizeUnit unit)
    {
        GroupNumber = group; Group = g; Node = file;
        GroupLabel = $"Group {group}: {g.Files.Count} copies of {SizeFormatter.Format(g.FileSize, unit)} – {SizeFormatter.Format(g.Wasted, unit)} wasted";
        SizeText = SizeFormatter.Format(file.Size, unit);
    }
    public int GroupNumber { get; }
    public bool OddGroup => GroupNumber % 2 == 1;
    public string GroupLabel { get; }
    public DuplicateGroup Group { get; }
    public FsNode Node { get; }
    public string Name => Node.Name;
    public string Folder => Node.Parent?.FullPath ?? "";
    public string FullPath => Node.FullPath;
    public long Size => Node.Size;
    public string SizeText { get; }
    public DateTime? LastWrite => Node.LastWriteUtc == 0 ? null : Node.LastWrite;
    public string Hash => Group.Hash.Length > 16 ? Group.Hash[..16] + "…" : Group.Hash;
}

public sealed class ChangeRow
{
    public ChangeRow(ChangeEntry c, SizeUnit unit)
    {
        Change = c;
        OldText = c.OldSize < 0 ? "–" : SizeFormatter.Format(c.OldSize, unit);
        NewText = c.NewSize < 0 ? "–" : SizeFormatter.Format(c.NewSize, unit);
        long d = (c.NewSize < 0 ? 0 : c.NewSize) - (c.OldSize < 0 ? 0 : c.OldSize);
        Delta = d;
        DeltaText = (d > 0 ? "+" : d < 0 ? "−" : "") + SizeFormatter.Format(Math.Abs(d), unit);
    }
    public ChangeEntry Change { get; }
    public string Path => Change.Path;
    public string Kind => Change.IsDirectory ? "Folder" : "File";
    public string Status => Change.Status;
    public long OldSize => Change.OldSize;
    public string OldText { get; }
    public long NewSize => Change.NewSize;
    public string NewText { get; }
    public long Delta { get; }
    public string DeltaText { get; }
    public bool Grew => Delta > 0;
}

public sealed class DriveItem
{
    public string Root { get; init; } = "";
    public string Label { get; init; } = "";
    public long Total { get; init; }
    public long Free { get; init; }
    public bool IsNetwork { get; init; }
    public double UsedFraction => Total > 0 ? 1.0 - (double)Free / Total : 0;
    public string Icon => IsNetwork ? Glyphs.Network : Glyphs.Drive;
    public string Display => Total > 0
        ? $"{Root}  {Label}  —  {SizeFormatter.Format(Free)} free of {SizeFormatter.Format(Total)}"
        : $"{Root}  {Label}";
    public override string ToString() => Root;
}

public sealed class ErrorRow
{
    public string Path { get; init; } = "";
    public string Message { get; init; } = "";
}
