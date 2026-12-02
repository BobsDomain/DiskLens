// Dependency-free self-test runner for the DiskLens engine.
//   dotnet run --project tests/DiskLens.SelfTest                       -> enumeration / analysis / export tests
//   dotnet run --project tests/DiskLens.SelfTest -- --ntfs <image> <mountedCopyDir>
//                                                                      -> MFT parser vs. enumeration of the same volume
using DiskLens.Core.Analysis;
using DiskLens.Core.Export;
using DiskLens.Core.Model;
using DiskLens.Core.Scanning;
using DiskLens.Core.Scanning.Ntfs;

int failures = 0, passes = 0;
void Check(bool ok, string what)
{
    if (ok) { passes++; Console.WriteLine("  PASS " + what); }
    else { failures++; Console.WriteLine("  FAIL " + what); }
}

if (args.Length >= 3 && args[0] == "--ntfs")
{
    NtfsTest(args[1], args[2]);
}
else if (args.Length >= 2 && args[0] == "--compare-methods")
{
    CompareMethods(args[1]);
}
else
{
    var outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "disklens-test-out");
    EnumerationAndAnalysisTests(outDir);
}

Console.WriteLine($"\n{passes} passed, {failures} failed");
return failures == 0 ? 0 : 1;

// -------------------------------------------------------------------------------------------

void EnumerationAndAnalysisTests(string outDir)
{
    Console.WriteLine("== Enumeration scanner ==");
    var root = Path.Combine(Path.GetTempPath(), "disklens-tree-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(outDir);
    long expectedBytes = 0; int expectedFiles = 0, expectedDirs = 0;
    var rnd = new Random(42);
    void MakeFile(string p, int size, byte? fill = null)
    {
        var data = new byte[size];
        if (fill.HasValue) Array.Fill(data, fill.Value); else rnd.NextBytes(data);
        File.WriteAllBytes(p, data);
        expectedBytes += size; expectedFiles++;
    }
    Directory.CreateDirectory(root);
    for (int a = 0; a < 5; a++)
    {
        var da = Path.Combine(root, $"dir{a}"); Directory.CreateDirectory(da); expectedDirs++;
        for (int b = 0; b < 4; b++)
        {
            var db = Path.Combine(da, $"sub{b}"); Directory.CreateDirectory(db); expectedDirs++;
            for (int f = 0; f < 25; f++) MakeFile(Path.Combine(db, $"file{f}.{(f % 3 == 0 ? "txt" : f % 3 == 1 ? "jpg" : "zip")}"), rnd.Next(0, 50_000));
        }
    }
    // duplicates: three identical 2 MB files + one same-size different file
    var dupDir = Path.Combine(root, "dups"); Directory.CreateDirectory(dupDir); expectedDirs++;
    MakeFile(Path.Combine(dupDir, "a.iso"), 2_000_000, 7);
    MakeFile(Path.Combine(dupDir, "b.iso"), 2_000_000, 7);
    MakeFile(Path.Combine(dupDir, "c copy.iso"), 2_000_000, 7);
    MakeFile(Path.Combine(dupDir, "different.iso"), 2_000_000, 8);
    MakeFile(Path.Combine(root, "big.vhdx"), 5_000_000);
    // an old file
    var old = Path.Combine(root, "dir0", "ancient.log");
    MakeFile(old, 1234);
    File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddYears(-6));

    var progress = new ScanProgress();
    var opts = new ScanOptions { Method = ScanMethod.Enumeration, CollectOwners = true };
    var r = DiskScanner.Scan(root, opts, progress);
    Check(r.Root.Size == expectedBytes, $"total size {r.Root.Size:N0} == {expectedBytes:N0}");
    Check(r.Root.FileCount == expectedFiles, $"file count {r.Root.FileCount} == {expectedFiles}");
    Check(r.Root.FolderCount == expectedDirs, $"folder count {r.Root.FolderCount} == {expectedDirs}");
    Check(r.Root.Children![0].Name == "dups" || r.Root.Children[0].Size >= r.Root.Children[1].Size, "children sorted by size desc");
    Check(r.Root.Allocated >= r.Root.Size, "allocated >= size (cluster rounding)");
    Check(progress.Files == expectedFiles, "progress counters");
    Check(r.Root.FindRelative("dir0/sub1") != null, "FindRelative");
    Check(r.Owners.Count >= 1, "owners collected");

    // parallel determinism: scan with 1 and 16 threads
    var r1 = new ParallelScanner().Scan(root, new ScanOptions { Threads = 1 }, new ScanProgress(), default);
    var r16 = new ParallelScanner().Scan(root, new ScanOptions { Threads = 16 }, new ScanProgress(), default);
    Check(r1.Root.Size == r16.Root.Size && r1.Root.FileCount == r16.Root.FileCount, "1 vs 16 threads identical");

    // exclusions
    var rx = new ParallelScanner().Scan(root, new ScanOptions { ExcludeFolders = { "dup*" } }, new ScanProgress(), default);
    Check(rx.Root.Size == expectedBytes - 8_000_000, "exclude folder pattern");

    Console.WriteLine("== Analysis ==");
    var ext = Statistics.ByExtension(r.Root);
    Check(ext.Sum(e => e.Files) == expectedFiles, "extension stats cover all files");
    Check(ext[0].Key == ".iso", "largest extension is .iso");
    Check(Math.Abs(ext.Sum(e => e.PercentSize) - 100) < 0.01, "extension % sums to 100");
    var age = Statistics.ByAge(r.Root);
    Check(age.First(a => a.Key == "More than 5 years").Files == 1, "age bucket: 1 file > 5 years");
    var top = Statistics.TopFiles(r.Root, 3);
    Check(top.Count == 3 && top[0].Name == "big.vhdx", "top files ordering");
    var cats = Statistics.ByCategory(r.Root);
    Check(cats.Any(c => c.Key == "Archives"), "categories");
    var search = Statistics.Search(r.Root, new Statistics.SearchCriteria { NamePattern = "*.iso", MinSize = 1_000_000 });
    Check(search.Count == 4, "search *.iso >= 1MB");
    var oldSearch = Statistics.Search(r.Root, new Statistics.SearchCriteria { OlderThan = DateTime.Now.AddYears(-5) });
    Check(oldSearch.Count == 1, "search older than 5 years");

    Console.WriteLine("== Duplicates ==");
    var dups = DuplicateFinder.Find(r.Root, new DuplicateOptions { MinSize = 1 }, new DuplicateProgress(), default);
    var isoGroup = dups.FirstOrDefault(g => g.FileSize == 2_000_000);
    Check(isoGroup != null && isoGroup.Files.Count == 3, "3 identical .iso detected, different one excluded");
    Check(isoGroup != null && isoGroup.Wasted == 4_000_000, "wasted space");

    Console.WriteLine("== Treemap ==");
    var kids = r.Root.Children!.Where(c => c.Size > 0).ToList();
    var rects = TreemapLayout.Squarify(kids, new RectD(0, 0, 800, 600));
    double area = rects.Sum(x => x.rect.Area);
    Check(Math.Abs(area - 480000) < 1, $"squarify fills area ({area:0})");
    Check(rects.All(x => x.rect.X >= -0.01 && x.rect.Y >= -0.01 && x.rect.X + x.rect.W <= 800.01 && x.rect.Y + x.rect.H <= 600.01), "rects inside bounds");
    var big = rects.First(x => x.node.Name == "big.vhdx");
    Check(Math.Abs(big.rect.Area / 480000 - 5_000_000.0 / r.Root.Size) < 0.001, "area proportional to size");
    var layout = TreemapLayout.Layout(r.Root, new RectD(0, 0, 1200, 800));
    Check(layout.Count > 50, $"nested layout produced {layout.Count} items");

    Console.WriteLine("== Snapshot save/load/compare ==");
    var snap = Path.Combine(outDir, "scan.dlscan");
    Snapshot.Save(r, snap);
    var loaded = Snapshot.Load(snap);
    Check(loaded.Root.Size == r.Root.Size && loaded.Root.FileCount == r.Root.FileCount && loaded.Root.FolderCount == r.Root.FolderCount, "round-trip totals");
    Check(loaded.Root.FindRelative("dups/a.iso")?.Size == 2_000_000, "round-trip file");
    Check(loaded.Owners.SequenceEqual(r.Owners), "round-trip owners");
    // change the tree and compare
    File.Delete(Path.Combine(dupDir, "b.iso"));
    File.WriteAllBytes(Path.Combine(root, "dir1", "new.bin"), new byte[300_000]);
    var r2 = DiskScanner.Scan(root, opts, new ScanProgress());
    var cmp = new SnapshotComparison(loaded, r2);
    var changes = cmp.Changes(includeFiles: true);
    Check(changes.Any(c => c.Path == "dups\\b.iso" && c.Status == "Deleted"), "compare: deleted file");
    Check(changes.Any(c => c.Path == "dir1\\new.bin" && c.Status == "New"), "compare: new file");
    Check(changes.Any(c => c.Path == "dups" && c.Delta == -2_000_000), "compare: folder shrank by 2 MB");
    Check(cmp.PreviousSize(r2.Root) == r.Root.Size, "PreviousSize(root)");

    Console.WriteLine("== Export ==");
    var eo = new ExportOptions { MaxDepth = -1, IncludeFiles = true };
    ReportExporter.ExportCsv(r2, r2.Root, Path.Combine(outDir, "report.csv"), eo);
    ReportExporter.ExportXlsx(r2, r2.Root, Path.Combine(outDir, "report.xlsx"), eo);
    ReportExporter.ExportHtml(r2, r2.Root, Path.Combine(outDir, "report.html"), new ExportOptions());
    var csvLines = File.ReadAllLines(Path.Combine(outDir, "report.csv"));
    Check(csvLines.Length == 1 + 1 + r2.Root.FileCount + r2.Root.FolderCount, $"csv rows ({csvLines.Length})");
    Check(new FileInfo(Path.Combine(outDir, "report.xlsx")).Length > 2000, "xlsx written");
    Check(File.ReadAllText(Path.Combine(outDir, "report.html")).Contains("Largest folders"), "html written");

    try { Directory.Delete(root, true); } catch { }
}

void NtfsTest(string image, string mounted)
{
    Console.WriteLine("== NTFS MFT parser vs enumeration ==");
    var enumR = new ParallelScanner().Scan(mounted, new ScanOptions(), new ScanProgress(), default);
    using var h = File.OpenHandle(image, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var mftR = new NtfsMftScanner().ScanHandle(h, "X:\\", "X:\\", new ScanOptions(), new ScanProgress(), default);
    Console.WriteLine($"  MFT scan: {sw.ElapsedMilliseconds} ms, {mftR.Root.FileCount:N0} files, {mftR.Root.FolderCount:N0} folders");

    // ntfs-3g hides NTFS metafiles ($MFT, $Extend...) – compare only the user-visible tree.
    var mftFiles = Index(mftR.Root, skipMeta: true);
    var enumFiles = Index(enumR.Root, skipMeta: false);
    Check(mftFiles.Count == enumFiles.Count, $"same number of items ({mftFiles.Count} vs {enumFiles.Count})");
    var missing = enumFiles.Keys.Except(mftFiles.Keys).Take(5).ToList();
    Check(missing.Count == 0, "no items missing from MFT view" + (missing.Count > 0 ? ": " + string.Join(", ", missing) : ""));
    int sizeMismatch = 0;
    foreach (var (k, v) in enumFiles)
        if (mftFiles.TryGetValue(k, out var m) && !v.dir && m.size != v.size)
        { if (sizeMismatch++ < 5) Console.WriteLine($"    size mismatch {k}: mft {m.size} enum {v.size}"); }
    Check(sizeMismatch == 0, "all file sizes equal");
    int timeMismatch = 0;
    foreach (var (k, v) in enumFiles)
        if (mftFiles.TryGetValue(k, out var m) && !v.dir && Math.Abs(m.mtime - v.mtime) > TimeSpan.TicksPerSecond * 2) timeMismatch++;
    Check(timeMismatch == 0, $"modification times equal ({timeMismatch} mismatches)");

    var sparse = mftR.Root.FindRelative("special/sparse.bin");
    Check(sparse != null && sparse.Size == 200L * 1024 * 1024 && sparse.Allocated < 2 * 1024 * 1024, $"sparse file: size {sparse?.Size:N0}, allocated {sparse?.Allocated:N0}");
    var tiny = mftR.Root.FindRelative("special/tiny.txt");
    Check(tiny != null && tiny.Size == 10 && tiny.Allocated == 0, "resident file has 0 allocated");
    var meta = mftR.Root.FindRelative("$MFT");
    Check(meta != null && meta.Size > 0, "$MFT metafile visible in MFT view");

    // subfolder scan through the MFT
    var sub = new NtfsMftScanner().ScanHandle(h, "X:\\", "X:\\many", new ScanOptions(), new ScanProgress(), default);
    var enumSub = enumR.Root.FindRelative("many")!;
    Check(sub.Root.Size == enumSub.Size && sub.Root.FileCount == enumSub.FileCount, $"subfolder scan ({sub.Root.FileCount} files)");
}

// Windows only (run elevated): real-volume MFT scan vs. enumeration of the same folder.
void CompareMethods(string folder)
{
    Console.WriteLine($"== MFT vs enumeration on {folder} ==");
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var mft = DiskScanner.Scan(folder, new ScanOptions { Method = ScanMethod.Mft }, new ScanProgress());
    var tMft = sw.Elapsed; sw.Restart();
    var en = DiskScanner.Scan(folder, new ScanOptions { Method = ScanMethod.Enumeration }, new ScanProgress());
    var tEnum = sw.Elapsed;
    Console.WriteLine($"  MFT  : {mft.Root.FileCount:N0} files, {mft.Root.FolderCount:N0} folders, {mft.Root.Size:N0} bytes in {tMft.TotalMilliseconds:N0} ms");
    Console.WriteLine($"  Enum : {en.Root.FileCount:N0} files, {en.Root.FolderCount:N0} folders, {en.Root.Size:N0} bytes in {tEnum.TotalMilliseconds:N0} ms");
    Check(mft.MethodUsed == ScanMethod.Mft, "MFT method actually used");
    var a = Index(mft.Root, skipMeta: false);
    var b = Index(en.Root, skipMeta: false);
    var onlyEnum = b.Keys.Except(a.Keys).ToList();
    var onlyMft = a.Keys.Except(b.Keys).ToList();
    foreach (var k in onlyEnum.Take(5)) Console.WriteLine("    only in enumeration: " + k);
    foreach (var k in onlyMft.Take(5)) Console.WriteLine("    only in MFT: " + k);
    Check(onlyEnum.Count == 0 && onlyMft.Count == 0, "same items");
    int mismatch = 0;
    foreach (var (k, v) in b)
        if (!v.dir && a.TryGetValue(k, out var m) && m.size != v.size && mismatch++ < 5)
            Console.WriteLine($"    size differs {k}: mft {m.size} enum {v.size}");
    Check(mismatch == 0, "same file sizes");
}

Dictionary<string, (long size, bool dir, long mtime)> Index(FsNode root, bool skipMeta)
{
    var d = new Dictionary<string, (long, bool, long)>(StringComparer.Ordinal);
    var st = new Stack<(FsNode, string)>();
    st.Push((root, ""));
    while (st.Count > 0)
    {
        var (n, rel) = st.Pop();
        if (rel.Length > 0) d[rel] = (n.Size, n.IsDirectory, n.LastWriteUtc);
        if (n.Children == null) continue;
        foreach (var c in n.Children)
        {
            if (skipMeta && n == root && c.Name.StartsWith('$')) continue;
            if (n == root && (c.Name == "System Volume Information")) continue;
            st.Push((c, rel.Length == 0 ? c.Name : rel + "/" + c.Name));
        }
    }
    return d;
}
