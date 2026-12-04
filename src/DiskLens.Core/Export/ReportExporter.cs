using System.Globalization;
using System.Net;
using System.Text;
using DiskLens.Core.Analysis;
using DiskLens.Core.Model;
using DiskLens.Core.Util;

namespace DiskLens.Core.Export;

public sealed class ExportOptions
{
    /// <summary>Folder levels below the root to include in the folder list (0 = root only, -1 = all).</summary>
    public int MaxDepth { get; set; } = 3;
    /// <summary>Include individual files in the folder list.</summary>
    public bool IncludeFiles { get; set; }
    public int TopFilesCount { get; set; } = 100;
    public DateKind AgeDate { get; set; } = DateKind.LastWrite;
    public string Title { get; set; } = "DiskLens Report";
    public string? CompanyName { get; set; }
}

public static class ReportExporter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static IEnumerable<FsNode> ListNodes(FsNode root, ExportOptions o)
    {
        var stack = new Stack<(FsNode, int)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (n, d) = stack.Pop();
            if (!n.IsDirectory && !o.IncludeFiles) continue;
            yield return n;
            if (n.Children == null || (o.MaxDepth >= 0 && d >= o.MaxDepth)) continue;
            for (int i = n.Children.Count - 1; i >= 0; i--) stack.Push((n.Children[i], d + 1));
        }
    }

    // ------------------------------------------------------------------ CSV

    public static void ExportCsv(ScanResult r, FsNode root, string file, ExportOptions o)
    {
        using var w = new StreamWriter(file, false, new UTF8Encoding(true));
        w.WriteLine("Full Path,Name,Type,Level,Size (Bytes),Allocated (Bytes),% of Parent,Files,Folders,Last Modified,Last Accessed,Created,Owner,Attributes,Errors");
        int baseDepth = root.Depth;
        foreach (var n in ListNodes(root, o))
        {
            w.WriteLine(string.Join(",",
                Csv(n.FullPath), Csv(n.Name), n.IsDirectory ? "Folder" : "File", (n.Depth - baseDepth).ToString(Inv),
                n.Size.ToString(Inv), n.Allocated.ToString(Inv), n.PercentOfParent.ToString("0.00", Inv),
                n.IsDirectory ? n.FileCount.ToString(Inv) : "", n.IsDirectory ? n.FolderCount.ToString(Inv) : "",
                Date(n.LastWrite), Date(n.LastAccess), Date(n.Created), Csv(r.OwnerName(n.OwnerId)),
                Csv(n.Attributes.ToString()), n.ErrorCount.ToString(Inv)));
        }
    }

    private static string Csv(string s) => s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    private static string Date(DateTime d) => d == DateTime.MinValue ? "" : d.ToString("yyyy-MM-dd HH:mm:ss", Inv);

    // ------------------------------------------------------------------ Excel

    public static void ExportXlsx(ScanResult r, FsNode root, string file, ExportOptions o)
    {
        var x = new XlsxWriter();
        var S = XlsxWriter.CellStyle.Default;
        var I = XlsxWriter.CellStyle.Integer;
        var P = XlsxWriter.CellStyle.Decimal;

        var sum = x.AddSheet("Summary");
        sum.ColumnWidths = new double[] { 28, 70 };
        foreach (var (k, v) in SummaryPairs(r, root)) sum.AddRow(new object?[] { k, v });

        var folders = x.AddSheet(o.IncludeFiles ? "Folders & Files" : "Folders");
        folders.AddHeader("Full Path", "Name", "Type", "Level", "Size (Bytes)", "Size (GB)", "Allocated (Bytes)", "% of Parent", "Files", "Folders", "Last Modified", "Last Accessed", "Created", "Owner", "Errors");
        folders.ColumnWidths = new double[] { 70, 30, 8, 6, 16, 10, 16, 10, 10, 10, 17, 17, 17, 24, 7 };
        int baseDepth = root.Depth;
        foreach (var n in ListNodes(root, o))
        {
            folders.AddRow(new object?[]
            {
                n.FullPath, n.Name, n.IsDirectory ? "Folder" : "File", n.Depth - baseDepth, n.Size, Math.Round(n.Size / 1073741824.0, 3),
                n.Allocated, Math.Round(n.PercentOfParent, 2), n.IsDirectory ? n.FileCount : null, n.IsDirectory ? n.FolderCount : null,
                n.LastWrite, n.LastAccess, n.Created, r.OwnerName(n.OwnerId), n.ErrorCount,
            }, new[] { S, S, S, I, I, P, I, P, I, I, S, S, S, S, I });
        }

        AddGroupSheet(x, "Extensions", "Extension", Statistics.ByExtension(root), withCategory: true);
        AddGroupSheet(x, "File Types", "Category", Statistics.ByCategory(root), withCategory: false);
        AddGroupSheet(x, "Age of Files", "Age (" + o.AgeDate + ")", Statistics.ByAge(root, o.AgeDate), withCategory: false);
        if (r.Owners.Count > 0) AddGroupSheet(x, "Owners", "Owner", Statistics.ByOwner(root, r), withCategory: false);

        var top = x.AddSheet($"Top {o.TopFilesCount} Files");
        top.AddHeader("#", "Name", "Full Path", "Size (Bytes)", "Size", "Allocated (Bytes)", "Last Modified", "Owner");
        top.ColumnWidths = new double[] { 5, 36, 80, 16, 12, 16, 17, 24 };
        int i = 1;
        foreach (var f in Statistics.TopFiles(root, o.TopFilesCount))
            top.AddRow(new object?[] { i++, f.Name, f.FullPath, f.Size, SizeFormatter.Format(f.Size), f.Allocated, f.LastWrite, r.OwnerName(f.OwnerId) },
                new[] { I, S, S, I, S, I, S, S });

        if (r.Errors.Count > 0)
        {
            var err = x.AddSheet("Errors");
            err.AddHeader("Path", "Error");
            err.ColumnWidths = new double[] { 80, 60 };
            foreach (var e in r.Errors) err.AddRow(new object?[] { e.Path, e.Message });
        }
        x.Save(file);
    }

    private static void AddGroupSheet(XlsxWriter x, string name, string keyHeader, List<GroupStat> stats, bool withCategory)
    {
        var s = x.AddSheet(name);
        var I = XlsxWriter.CellStyle.Integer;
        var P = XlsxWriter.CellStyle.Decimal;
        var S = XlsxWriter.CellStyle.Default;
        if (withCategory)
        {
            s.AddHeader(keyHeader, "Category", "Size (Bytes)", "Size", "Allocated (Bytes)", "% of Size", "Files", "% of Files");
            s.ColumnWidths = new double[] { 20, 18, 16, 12, 16, 10, 12, 10 };
            foreach (var g in stats)
                s.AddRow(new object?[] { g.Key, g.Category, g.Size, SizeFormatter.Format(g.Size), g.Allocated, Math.Round(g.PercentSize, 2), g.Files, Math.Round(g.PercentFiles, 2) },
                    new[] { S, S, I, S, I, P, I, P });
        }
        else
        {
            s.AddHeader(keyHeader, "Size (Bytes)", "Size", "Allocated (Bytes)", "% of Size", "Files", "% of Files");
            s.ColumnWidths = new double[] { 28, 16, 12, 16, 10, 12, 10 };
            foreach (var g in stats)
                s.AddRow(new object?[] { g.Key, g.Size, SizeFormatter.Format(g.Size), g.Allocated, Math.Round(g.PercentSize, 2), g.Files, Math.Round(g.PercentFiles, 2) },
                    new[] { S, I, S, I, P, I, P });
        }
    }

    public static List<(string, string)> SummaryPairs(ScanResult r, FsNode root)
    {
        var list = new List<(string, string)>
        {
            ("Path", root.FullPath),
            ("Scanned", r.FinishedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv)),
            ("Scan method", r.MethodUsed == ScanMethod.Mft ? "NTFS MFT (direct)" : "Parallel enumeration"),
            ("Scan duration", r.Duration.TotalSeconds.ToString("0.0", Inv) + " s"),
            ("Total size", SizeFormatter.Format(root.Size) + $" ({root.Size:N0} bytes)"),
            ("Allocated on disk", SizeFormatter.Format(root.Allocated) + $" ({root.Allocated:N0} bytes)"),
            ("Files", root.FileCount.ToString("N0")),
            ("Folders", root.FolderCount.ToString("N0")),
            ("Cluster size", SizeFormatter.Format(r.ClusterSize)),
        };
        if (r.VolumeTotalBytes > 0)
        {
            list.Add(("Volume", $"{r.VolumeLabel} ({r.FileSystem})".Trim()));
            list.Add(("Volume capacity", SizeFormatter.Format(r.VolumeTotalBytes)));
            list.Add(("Volume free", SizeFormatter.Format(r.VolumeFreeBytes) + $" ({(r.VolumeFreeBytes * 100.0 / r.VolumeTotalBytes).ToString("0.0", Inv)}%)"));
        }
        list.Add(("Errors (access denied etc.)", r.Errors.Count.ToString("N0")));
        if (r.FallbackReason != null) list.Add(("Note", r.FallbackReason));
        return list;
    }

    // ------------------------------------------------------------------ HTML

    private static readonly string[] Palette = { "#2b579a", "#e8833a", "#3a9d5d", "#c0392b", "#8e44ad", "#16a085", "#d4ac0d", "#7f8c8d", "#2c3e50", "#e84393", "#0984e3", "#6c5ce7" };

    public static void ExportHtml(ScanResult r, FsNode root, string file, ExportOptions o)
    {
        File.WriteAllText(file, BuildHtml(r, root, o), new UTF8Encoding(false));
    }

    public static string BuildHtml(ScanResult r, FsNode root, ExportOptions o)
    {
        string E(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append($"<title>{E(o.Title)} – {E(root.FullPath)}</title><style>");
        sb.Append(@"
:root{--accent:#2b579a;--bg:#f4f6f9;--card:#fff;--text:#1f2933;--muted:#667085;--line:#e4e7ec}
@media (prefers-color-scheme:dark){:root{--accent:#4c7fd9;--bg:#16181c;--card:#1f2227;--text:#e6e8eb;--muted:#9aa4b2;--line:#33383f}.bar{background:#33383f!important}header{background:#24477f!important}}
*{box-sizing:border-box}body{margin:0;font-family:'Segoe UI',system-ui,sans-serif;background:var(--bg);color:var(--text);font-size:14px}
header{background:var(--accent);color:#fff;padding:22px 32px}header h1{margin:0;font-size:22px;font-weight:600}header p{margin:4px 0 0;opacity:.85}
main{padding:24px 32px;max-width:1400px;margin:auto}
.cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:14px;margin-bottom:22px}
.card{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:14px 16px}.card .k{color:var(--muted);font-size:12px;text-transform:uppercase;letter-spacing:.04em}.card .v{font-size:22px;font-weight:600;margin-top:4px}
section{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:18px 20px;margin-bottom:22px}
section h2{margin:0 0 12px;font-size:16px}
table{width:100%;border-collapse:collapse;font-size:13px}th{text-align:left;color:var(--muted);font-weight:600;border-bottom:2px solid var(--line);padding:6px 8px;position:sticky;top:0;background:var(--card)}
td{border-bottom:1px solid var(--line);padding:5px 8px;vertical-align:middle}td.n{text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}
.bar{height:10px;background:#e9edf5;border-radius:5px;min-width:80px;overflow:hidden}.bar i{display:block;height:100%;background:var(--accent)}
.grid2{display:grid;grid-template-columns:1fr 1fr;gap:22px}@media(max-width:900px){.grid2{grid-template-columns:1fr}}
.pie{display:flex;gap:18px;align-items:center}.legend div{display:flex;align-items:center;gap:6px;margin:3px 0;font-size:13px}.legend span{width:12px;height:12px;border-radius:2px;display:inline-block}
.tm{position:relative;width:100%;height:420px;border-radius:6px;overflow:hidden}.tm div{position:absolute;border:1px solid var(--card);color:#fff;font-size:11px;padding:2px 4px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis}
.path{color:var(--muted);font-size:12px;word-break:break-all}footer{color:var(--muted);text-align:center;padding:10px 0 30px;font-size:12px}
");
        sb.Append("</style></head><body>");
        sb.Append($"<header><h1>{E(o.Title)}</h1><p>{E(root.FullPath)} · scanned {r.FinishedUtc.ToLocalTime():yyyy-MM-dd HH:mm}{(o.CompanyName != null ? " · " + E(o.CompanyName) : "")}</p></header><main>");

        // cards
        sb.Append("<div class=\"cards\">");
        void Card(string k, string v) => sb.Append($"<div class=\"card\"><div class=\"k\">{E(k)}</div><div class=\"v\">{E(v)}</div></div>");
        Card("Total size", SizeFormatter.Format(root.Size));
        Card("Allocated", SizeFormatter.Format(root.Allocated));
        Card("Files", root.FileCount.ToString("N0"));
        Card("Folders", root.FolderCount.ToString("N0"));
        if (r.VolumeTotalBytes > 0) Card("Volume free", SizeFormatter.Format(r.VolumeFreeBytes) + " / " + SizeFormatter.Format(r.VolumeTotalBytes));
        Card("Errors", r.Errors.Count.ToString("N0"));
        sb.Append("</div>");

        // treemap of top two levels
        sb.Append("<section><h2>Treemap</h2><div class=\"tm\">");
        var items = TreemapLayout.Layout(root, new RectD(0, 0, 1000, 420), new TreemapLayout.Options { MaxDepth = 2, HeaderHeight = 15, MinSize = 5, MaxItems = 5000 });
        var topIndex = new Dictionary<FsNode, int>();
        int ci = 0;
        foreach (var c in root.Children!) topIndex[c] = ci++ % Palette.Length;
        foreach (var it in items)
        {
            if (it.Depth == 0) continue;
            var top = it.Node; while (top.Parent != null && top.Parent != root) top = top.Parent;
            var color = Palette[topIndex.TryGetValue(top, out var idx) ? idx : 0];
            double op = it.Depth == 1 ? 1 : 0.75;
            sb.Append($"<div style=\"left:{it.Rect.X / 10:0.###}%;top:{it.Rect.Y:0.#}px;width:{it.Rect.W / 10:0.###}%;height:{it.Rect.H:0.#}px;background:{color};opacity:{op.ToString(Inv)}\" title=\"{E(it.Node.Name)} – {E(SizeFormatter.Format(it.Node.Size))}\">{(it.Rect.W > 40 && it.Rect.H > 14 ? E(it.Node.Name) : "")}</div>");
        }
        sb.Append("</div></section>");

        // top folders table
        sb.Append("<section><h2>Largest folders</h2><table><tr><th>Name</th><th style=\"width:30%\">% of parent</th><th class=n>Size</th><th class=n>Allocated</th><th class=n>Files</th><th class=n>Folders</th><th>Last change</th></tr>");
        int baseDepth = root.Depth;
        foreach (var n in ListNodes(root, new ExportOptions { MaxDepth = Math.Min(o.MaxDepth < 0 ? 2 : o.MaxDepth, 2) }).Take(400))
        {
            int lvl = n.Depth - baseDepth;
            sb.Append($"<tr><td style=\"padding-left:{8 + lvl * 18}px\">{(n.IsDirectory ? "📁 " : "")}{E(lvl == 0 ? n.FullPath : n.Name)}</td>");
            sb.Append($"<td><div class=\"bar\"><i style=\"width:{n.PercentOfParent.ToString("0.#", Inv)}%\"></i></div></td>");
            sb.Append($"<td class=n>{E(SizeFormatter.Format(n.Size))}</td><td class=n>{E(SizeFormatter.Format(n.Allocated))}</td><td class=n>{n.FileCount:N0}</td><td class=n>{n.FolderCount:N0}</td><td>{(n.LastWrite == DateTime.MinValue ? "" : n.LastWrite.ToString("yyyy-MM-dd"))}</td></tr>");
        }
        sb.Append("</table></section>");

        // types and age side by side
        sb.Append("<div class=\"grid2\">");
        AppendPieSection(sb, "File types", Statistics.ByCategory(root));
        AppendPieSection(sb, $"Age of files ({o.AgeDate})", Statistics.ByAge(root, o.AgeDate).Where(g => g.Files > 0).ToList());
        sb.Append("</div>");

        // extensions
        sb.Append("<section><h2>Top extensions</h2><table><tr><th>Extension</th><th>Category</th><th style=\"width:30%\">% of size</th><th class=n>Size</th><th class=n>Files</th></tr>");
        foreach (var g in Statistics.ByExtension(root).Take(30))
            sb.Append($"<tr><td>{E(g.Key)}</td><td>{E(g.Category)}</td><td><div class=\"bar\"><i style=\"width:{g.PercentSize.ToString("0.#", Inv)}%\"></i></div></td><td class=n>{E(SizeFormatter.Format(g.Size))}</td><td class=n>{g.Files:N0}</td></tr>");
        sb.Append("</table></section>");

        if (r.Owners.Count > 0)
        {
            sb.Append("<section><h2>Owners</h2><table><tr><th>Owner</th><th style=\"width:30%\">% of size</th><th class=n>Size</th><th class=n>Files</th></tr>");
            foreach (var g in Statistics.ByOwner(root, r).Take(50))
                sb.Append($"<tr><td>{E(g.Key)}</td><td><div class=\"bar\"><i style=\"width:{g.PercentSize.ToString("0.#", Inv)}%\"></i></div></td><td class=n>{E(SizeFormatter.Format(g.Size))}</td><td class=n>{g.Files:N0}</td></tr>");
            sb.Append("</table></section>");
        }

        // top files
        sb.Append($"<section><h2>Top {o.TopFilesCount} largest files</h2><table><tr><th>#</th><th>File</th><th class=n>Size</th><th>Last modified</th></tr>");
        int i = 1;
        foreach (var f in Statistics.TopFiles(root, o.TopFilesCount))
            sb.Append($"<tr><td>{i++}</td><td>{E(f.Name)}<div class=\"path\">{E(f.Parent?.FullPath ?? "")}</div></td><td class=n>{E(SizeFormatter.Format(f.Size))}</td><td>{(f.LastWrite == DateTime.MinValue ? "" : f.LastWrite.ToString("yyyy-MM-dd"))}</td></tr>");
        sb.Append("</table></section>");

        if (r.Errors.Count > 0)
        {
            sb.Append($"<section><h2>Errors ({r.Errors.Count:N0})</h2><table><tr><th>Path</th><th>Error</th></tr>");
            foreach (var e in r.Errors.Take(500)) sb.Append($"<tr><td>{E(e.Path)}</td><td>{E(e.Message)}</td></tr>");
            sb.Append("</table></section>");
        }

        sb.Append($"</main><footer>Generated by DiskLens · {DateTime.Now:yyyy-MM-dd HH:mm} · {(r.MethodUsed == ScanMethod.Mft ? "MFT scan" : "enumeration scan")} in {r.Duration.TotalSeconds:0.0}s</footer></body></html>");
        return sb.ToString();
    }

    private static void AppendPieSection(StringBuilder sb, string title, List<GroupStat> stats)
    {
        string E(string s) => WebUtility.HtmlEncode(s);
        sb.Append($"<section><h2>{E(title)}</h2><div class=\"pie\">");
        sb.Append("<svg viewBox=\"-1 -1 2 2\" width=\"190\" height=\"190\" style=\"transform:rotate(-90deg)\">");
        double total = stats.Sum(s => (double)s.Size);
        double acc = 0;
        for (int i = 0; i < stats.Count && total > 0; i++)
        {
            double frac = stats[i].Size / total;
            if (frac <= 0) continue;
            var color = Palette[i % Palette.Length];
            if (frac >= 0.9999) { sb.Append($"<circle r=\"1\" fill=\"{color}\"/>"); break; }
            double a0 = acc * 2 * Math.PI, a1 = (acc + frac) * 2 * Math.PI;
            int large = frac > 0.5 ? 1 : 0;
            sb.Append(string.Format(Inv, "<path d=\"M {0:0.####} {1:0.####} A 1 1 0 {2} 1 {3:0.####} {4:0.####} L 0 0\" fill=\"{5}\"/>",
                Math.Cos(a0), Math.Sin(a0), large, Math.Cos(a1), Math.Sin(a1), color));
            acc += frac;
        }
        sb.Append("<circle r=\"0.55\" style=\"fill:var(--card)\"/></svg><div class=\"legend\">");
        for (int i = 0; i < stats.Count; i++)
            sb.Append($"<div><span style=\"background:{Palette[i % Palette.Length]}\"></span>{E(stats[i].Key)} – {E(SizeFormatter.Format(stats[i].Size))} ({stats[i].PercentSize.ToString("0.0", Inv)}%)</div>");
        sb.Append("</div></div></section>");
    }
}
