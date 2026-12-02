namespace DiskLens.Core.Analysis;

/// <summary>Groups extensions into the same broad families TreeSize uses in its "Extensions" view.</summary>
public static class FileCategories
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase);

    static FileCategories()
    {
        void Add(string cat, string exts) { foreach (var e in exts.Split(' ', StringSplitOptions.RemoveEmptyEntries)) Map["." + e] = cat; }
        Add("Video", "mp4 mkv avi mov wmv flv webm m4v mpg mpeg 3gp ts vob mts m2ts");
        Add("Audio", "mp3 wav flac aac ogg wma m4a opus aiff mid midi");
        Add("Images", "jpg jpeg png gif bmp tif tiff webp heic raw cr2 nef svg ico psd ai eps dng");
        Add("Documents", "doc docx xls xlsx xlsm ppt pptx pdf txt rtf odt ods odp csv md vsd vsdx one msg eml pst ost xps epub");
        Add("Archives", "zip rar 7z tar gz tgz bz2 xz cab iso img vhd vhdx vmdk wim esd zst lz lzma");
        Add("Executables", "exe dll sys msi msp msu com scr ocx cpl drv efi mui appx msix");
        Add("Scripts & Code", "ps1 psm1 psd1 bat cmd vbs js ts py cs cpp c h java go rs rb php sh json xml yml yaml ini cfg config sql html htm css");
        Add("Databases", "mdf ldf ndf bak db sqlite sqlite3 mdb accdb edb dit frm ibd");
        Add("Temporary", "tmp temp log etl dmp old bak~ chk cache");
        Add("Virtual Machines", "avhdx vhd vhdx vmdk vmcx vmrs vsv bin vmsd vmx ova ovf");
        Add("Fonts", "ttf otf woff woff2 fon");
    }

    public static string Of(string extension)
    {
        if (string.IsNullOrEmpty(extension)) return "No extension";
        return Map.TryGetValue(extension, out var c) ? c : "Other";
    }
}
