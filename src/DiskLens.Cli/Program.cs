// DiskLensCli – command-line scanner for scheduled reports (Task Scheduler, RMM, CI).
using DiskLens.Core.Analysis;
using DiskLens.Core.Export;
using DiskLens.Core.Model;
using DiskLens.Core.Scanning;
using DiskLens.Core.Util;

const string Usage = """
DiskLensCli – disk space reports from the command line

Usage:
  DiskLensCli <path> [options]

Outputs (any combination; {date} and {name} placeholders are allowed in file names):
  /excel  <file.xlsx>     Excel workbook (summary, folders, extensions, age, owners, top files, errors)
  /html   <file.html>     HTML report with treemap and charts
  /csv    <file.csv>      Folder (and optionally file) list
  /save   <file.dlscan>   Save the scan to open in DiskLens or compare later
  /compare <old.dlscan>   Print folders that grew/shrank since the saved scan (combine with /save for history)

Options:
  /method auto|mft|enum   Scan method (default auto: MFT when elevated on local NTFS)
  /owners                 Collect file owners
  /depth  <n>             Folder levels in Excel/CSV/HTML lists (default 3, -1 = all)
  /files                  Include individual files in Excel/CSV lists
  /top    <n>             Number of largest files to list (default 100)
  /exclude <a;b;c>        Folder name patterns to skip
  /threads <n>            Enumeration threads (default auto)
  /quiet                  No console output except errors

Examples:
  DiskLensCli D:\ /excel "C:\Reports\D-drive_{date}.xlsx"
  DiskLensCli \\fs01\Shares /owners /html C:\Reports\shares.html /save C:\Reports\shares_{date}.dlscan
  DiskLensCli E:\Data /compare C:\Reports\data_last.dlscan /save C:\Reports\data_last.dlscan

Exit codes: 0 ok, 1 bad arguments, 2 scan failed, 3 export failed
""";

if (args.Length == 0 || args[0] is "/?" or "-h" or "--help" or "/help")
{
    Console.WriteLine(Usage);
    return args.Length == 0 ? 1 : 0;
}

string? path = null, excel = null, html = null, csv = null, save = null, compare = null;
var options = new ScanOptions();
var export = new ExportOptions();
bool quiet = false;

for (int i = 0; i < args.Length; i++)
{
    string a = args[i];
    string Next()
    {
        if (i + 1 >= args.Length) throw new ArgumentException($"{a} needs a value");
        return args[++i];
    }
    try
    {
        switch (a.ToLowerInvariant().TrimStart('-', '/'))
        {
            case "excel": case "xlsx": excel = Next(); break;
            case "html": html = Next(); break;
            case "csv": csv = Next(); break;
            case "save": save = Next(); break;
            case "compare": compare = Next(); break;
            case "owners": options.CollectOwners = true; break;
            case "files": export.IncludeFiles = true; break;
            case "quiet": case "q": quiet = true; break;
            case "depth": export.MaxDepth = int.Parse(Next()); break;
            case "top": export.TopFilesCount = int.Parse(Next()); break;
            case "threads": options.Threads = int.Parse(Next()); break;
            case "exclude": options.ExcludeFolders.AddRange(Next().Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
            case "method":
                options.Method = Next().ToLowerInvariant() switch
                {
                    "mft" => ScanMethod.Mft,
                    "enum" or "enumeration" => ScanMethod.Enumeration,
                    _ => ScanMethod.Auto,
                };
                break;
            default:
                if (a.StartsWith('/') && a.Length > 1 && !a.Contains('\\') && !Directory.Exists(a) || a.StartsWith("--"))
                    throw new ArgumentException("Unknown option " + a);
                path = a;
                break;
        }
    }
    catch (Exception ex) when (ex is ArgumentException or FormatException)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }
}

if (path == null) { Console.Error.WriteLine("No path given.\n\n" + Usage); return 1; }
if (path.Length == 2 && path[1] == ':') path += "\\";

void Log(string s) { if (!quiet) Console.WriteLine(s); }

var progress = new ScanProgress();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

ScanResult result;
try
{
    Log($"Scanning {path} …");
    var task = DiskScanner.ScanAsync(path, options, progress, cts.Token);
    while (!task.Wait(1000))
    {
        if (!quiet && !Console.IsOutputRedirected)
        {
            var line = progress.Phase == "Reading MFT"
                ? $"  reading MFT {Math.Max(0, progress.Fraction) * 100:0}%"
                : $"  {progress.Phase}: {progress.Files:N0} files, {progress.Folders:N0} folders, {SizeFormatter.Format(progress.Bytes)}";
            Console.Write("\r" + line.PadRight(Math.Max(0, Console.WindowWidth - 1)));
        }
    }
    result = task.Result;
    if (!quiet && !Console.IsOutputRedirected) Console.Write("\r" + new string(' ', Math.Max(0, Console.WindowWidth - 1)) + "\r");
}
catch (Exception ex)
{
    var inner = ex is AggregateException ag ? ag.InnerException ?? ex : ex;
    Console.Error.WriteLine("Scan failed: " + inner.Message);
    return 2;
}

var root = result.Root;
Log($"{root.FullPath}");
Log($"  Size        {SizeFormatter.Format(root.Size),12}   ({root.Size:N0} bytes)");
Log($"  Allocated   {SizeFormatter.Format(root.Allocated),12}");
Log($"  Files       {root.FileCount,12:N0}");
Log($"  Folders     {root.FolderCount,12:N0}");
Log($"  Errors      {result.Errors.Count,12:N0}");
Log($"  Method      {(result.MethodUsed == ScanMethod.Mft ? "MFT" : "enumeration")} in {result.Duration.TotalSeconds:0.0}s" + (result.FallbackReason != null ? $" ({result.FallbackReason})" : ""));
Log("");
Log("  Largest folders:");
foreach (var c in root.Children!.Take(15))
    Log($"    {SizeFormatter.Format(c.Size),12}  {c.PercentOfParent,5:0.0}%  {c.Name}{(c.IsDirectory ? "\\" : "")}");

string Expand(string file) => file
    .Replace("{date}", DateTime.Now.ToString("yyyy-MM-dd_HHmm"))
    .Replace("{name}", new string(root.FullPath.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray()).Trim('_'));

int rc = 0;
void Try(string what, string? file, Action<string> write)
{
    if (file == null) return;
    var f = Expand(file);
    try
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(f));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        write(f);
        Log($"  {what,-8} → {f}");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"{what} export failed: {ex.Message}");
        rc = 3;
    }
}

if (compare != null)
{
    try
    {
        var old = Snapshot.Load(Expand(compare));
        var cmp = new SnapshotComparison(old, result);
        long d = root.Size - old.Root.Size;
        Log("");
        Log($"  Change since {old.FinishedUtc.ToLocalTime():yyyy-MM-dd HH:mm}: {(d >= 0 ? "+" : "-")}{SizeFormatter.Format(Math.Abs(d))}");
        foreach (var c in cmp.Changes().Where(c => c.Path != "(root)").Take(20))
        {
            long delta = (c.NewSize < 0 ? 0 : c.NewSize) - (c.OldSize < 0 ? 0 : c.OldSize);
            Log($"    {(delta >= 0 ? "+" : "-")}{SizeFormatter.Format(Math.Abs(delta)),11}  {c.Status,-9} {c.Path}");
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("Compare failed: " + ex.Message);
        rc = 3;
    }
}

Log("");
Try("Excel", excel, f => ReportExporter.ExportXlsx(result, root, f, export));
Try("HTML", html, f => ReportExporter.ExportHtml(result, root, f, export));
Try("CSV", csv, f => ReportExporter.ExportCsv(result, root, f, export));
Try("Scan", save, f => Snapshot.Save(result, f));
return rc;
