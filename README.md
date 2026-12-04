# DiskLens

A fast disk space analyzer for Windows, built as a clean-room alternative to TreeSize Pro.
It is a C# / .NET 10 WPF app that ships as a single `.exe`, plus a command-line version for scheduled reports.

## Download

Open the **Actions** tab, pick the latest green **Build DiskLens** run, and download **DiskLens-win-x64**.
It contains `DiskLens.exe` (the GUI) and `DiskLensCli.exe` (the command line).
Both are self-contained, so no .NET install is needed.

Releases: see the **Releases** page. To publish a new one: **Actions → Build DiskLens → Run workflow**, enter a version such as `0.2.0`. It builds, tests, tags `v0.2.0` and publishes the release with both exes (pushing a `v0.2.0` tag does the same).

## Features

| Area | What it does |
|---|---|
| **Scanning** | **NTFS MFT reader**: reads the Master File Table directly, like WizTree and TreeSize's fast mode. Needs admin rights and a local NTFS volume. Otherwise it falls back to **parallel enumeration**, which works on any drive, mapped drive or `\\server\share`. Junctions aren't followed by default. You can set exclude patterns and stop a scan at any time. |
| **Tree** | Folder tree with % bars, showing size, allocated space, file count or percent. You can sort by size, allocated space, files, name or date, expand 1/2/3 levels, and optionally show files. Access-denied folders are flagged. |
| **Chart** | Cushion-shaded **treemap** with nested folder headers and adjustable depth, plus **pie** and **bar** charts. Click to select an item, double-click to drill down. |
| **Details** | Sortable grid with size, allocated, % of parent, files, folders, modified / accessed / created dates, owner, attributes and status. |
| **Extensions** | Size and count per extension and per category (video, images, archives, VMs, databases and so on). |
| **Age of files** | Buckets from under 1 month to over 5 years, by last modified, last accessed or created date. |
| **Owners** | Space per file owner, with orphaned SIDs shown raw. Turn on "Owners" under Scan options before scanning. |
| **Top files** | Largest or oldest 100–5000 files under the selected folder. |
| **Duplicates** | Files are grouped by size, then compared by SHA-256 of the first 64 KB, then by full hash. A fast name+size mode is also available. Shows how much space each group wastes. |
| **File search** | Wildcards (`*.iso;*.bak`), minimum size, and "not modified for N days". |
| **History** | Save a scan (`.dlscan`), rescan later, then use **Compare** to see what grew or shrank, both in the tree and in the Changes tab. |
| **Export** | Excel (multi-sheet `.xlsx`), HTML report (treemap, charts, top lists) and CSV. Each export covers the selected folder, with a chosen depth and optional file rows. |
| **Actions** | Open, Show in Explorer, Properties, Copy path, Scan this folder, and Delete to Recycle Bin. Totals update straight away after a delete. |

**Light / dark mode**: View → Theme lets you follow Windows, or force Light or Dark. It uses WPF's Fluent theme and remembers your choice. HTML reports follow the reader's system setting.

Hard links are shown at every location but counted once. Sparse, compressed and cloud-placeholder files report their real on-disk size.

## Command line

```
DiskLensCli D:\ /excel "C:\Reports\D_{date}.xlsx"
DiskLensCli \\fs01\Shares /owners /html C:\Reports\shares.html /save C:\Reports\shares_{date}.dlscan
DiskLensCli E:\Data /compare C:\Reports\last.dlscan /save C:\Reports\last.dlscan
DiskLensCli /?      (all options)
```

You can also launch the GUI with a path to start scanning straight away: `DiskLens.exe D:\Shares`.

## Build locally

You need the .NET 10 SDK (plus 8 for the tests). Run `build.cmd`, and the exes land in `.\publish`.
To work in the code, open `DiskLens.sln` in Visual Studio 2022.

## Layout

```
src/DiskLens.Core   scanning engine (MFT + enumeration), statistics, duplicates, snapshots, exports – no NuGet dependencies
src/DiskLens.App    WPF GUI (MVVM; view models are UI-framework free)
src/DiskLens.Cli    command-line front end
tests/              dependency-free self-tests (also run in CI, including an MFT-vs-enumeration check on a real NTFS volume)
```

The MFT parser is also tested against NTFS images made with `mkntfs`/`ntfs-3g`. Those images include resident files, sparse files, hard links, alternate data streams, Unicode names and heavily fragmented files with `$ATTRIBUTE_LIST` extension records.
