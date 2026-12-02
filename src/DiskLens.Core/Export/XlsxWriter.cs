using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace DiskLens.Core.Export;

/// <summary>
/// Minimal dependency-free .xlsx writer (Office Open XML). Supports multiple sheets, a bold
/// frozen header row with autofilter, numbers, dates, text, and column widths.
/// </summary>
public sealed class XlsxWriter
{
    public enum CellStyle { Default = 0, Header = 1, Integer = 2, Decimal = 3, Date = 4, Percent = 5 }

    public sealed class Sheet
    {
        public string Name { get; }
        public List<object?[]> Rows { get; } = new();
        public List<CellStyle[]?> Styles { get; } = new();
        public double[]? ColumnWidths { get; set; }
        public Sheet(string name) => Name = SanitizeName(name);

        public void AddHeader(params string[] headers)
        {
            Rows.Add(headers.Cast<object?>().ToArray());
            Styles.Add(Enumerable.Repeat(CellStyle.Header, headers.Length).ToArray());
        }

        public void AddRow(object?[] values, CellStyle[]? styles = null)
        {
            Rows.Add(values);
            Styles.Add(styles);
        }

        private static string SanitizeName(string n)
        {
            foreach (var c in "[]:*?/\\") n = n.Replace(c, '_');
            return n.Length > 31 ? n[..31] : n;
        }
    }

    private readonly List<Sheet> _sheets = new();

    public Sheet AddSheet(string name)
    {
        var s = new Sheet(name);
        _sheets.Add(s);
        return s;
    }

    public void Save(string path)
    {
        using var fs = File.Create(path);
        Save(fs);
    }

    public void Save(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        Write(zip, "[Content_Types].xml", ContentTypes());
        Write(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");
        Write(zip, "xl/workbook.xml", Workbook());
        Write(zip, "xl/_rels/workbook.xml.rels", WorkbookRels());
        Write(zip, "xl/styles.xml", Styles());
        for (int i = 0; i < _sheets.Count; i++)
            Write(zip, $"xl/worksheets/sheet{i + 1}.xml", SheetXml(_sheets[i]));
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        var e = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    private string ContentTypes()
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
        for (int i = 0; i < _sheets.Count; i++)
            sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
        sb.Append("</Types>");
        return sb.ToString();
    }

    private string Workbook()
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
        for (int i = 0; i < _sheets.Count; i++)
            sb.Append($"<sheet name=\"{Esc(_sheets[i].Name)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
        sb.Append("</sheets>");
        // autofilter defined names
        var dn = new StringBuilder();
        for (int i = 0; i < _sheets.Count; i++)
        {
            var s = _sheets[i];
            if (s.Rows.Count > 0 && s.Styles[0]?.FirstOrDefault() == CellStyle.Header)
                dn.Append($"<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"{i}\" hidden=\"1\">'{Esc(s.Name.Replace("'", "''"))}'!$A$1:${Col(s.Rows[0].Length - 1)}${s.Rows.Count}</definedName>");
        }
        if (dn.Length > 0) sb.Append("<definedNames>").Append(dn).Append("</definedNames>");
        sb.Append("</workbook>");
        return sb.ToString();
    }

    private string WorkbookRels()
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (int i = 0; i < _sheets.Count; i++)
            sb.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>");
        sb.Append($"<Relationship Id=\"rId{_sheets.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        sb.Append("</Relationships>");
        return sb.ToString();
    }

    private static string Styles() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
        "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"yyyy-mm-dd hh:mm\"/></numFmts>" +
        "<fonts count=\"2\"><font><sz val=\"10\"/><name val=\"Segoe UI\"/></font><font><b/><sz val=\"10\"/><color rgb=\"FFFFFFFF\"/><name val=\"Segoe UI\"/></font></fonts>" +
        "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF2B579A\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
        "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"6\">" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
        "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +
        "<xf numFmtId=\"3\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "<xf numFmtId=\"4\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "<xf numFmtId=\"10\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "</cellXfs>" +
        "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
        "</styleSheet>";

    private static string SheetXml(Sheet s)
    {
        var sb = new StringBuilder(s.Rows.Count * 120);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        bool hasHeader = s.Rows.Count > 0 && s.Styles[0]?.FirstOrDefault() == CellStyle.Header;
        if (hasHeader)
            sb.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
        if (s.ColumnWidths != null && s.ColumnWidths.Length > 0)
        {
            sb.Append("<cols>");
            for (int i = 0; i < s.ColumnWidths.Length; i++)
                sb.Append($"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{s.ColumnWidths[i].ToString(CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
            sb.Append("</cols>");
        }
        sb.Append("<sheetData>");
        for (int r = 0; r < s.Rows.Count; r++)
        {
            var row = s.Rows[r];
            var styles = s.Styles[r];
            sb.Append("<row r=\"").Append(r + 1).Append("\">");
            for (int c = 0; c < row.Length; c++)
            {
                var v = row[c];
                if (v == null) continue;
                var st = styles != null && c < styles.Length ? styles[c] : CellStyle.Default;
                string refc = Col(c) + (r + 1);
                switch (v)
                {
                    case string str:
                        sb.Append($"<c r=\"{refc}\" t=\"inlineStr\" s=\"{(int)st}\"><is><t xml:space=\"preserve\">{Esc(str)}</t></is></c>");
                        break;
                    case DateTime dt:
                        if (dt == DateTime.MinValue) break;
                        sb.Append($"<c r=\"{refc}\" s=\"{(int)(st == CellStyle.Default ? CellStyle.Date : st)}\"><v>{dt.ToOADate().ToString(CultureInfo.InvariantCulture)}</v></c>");
                        break;
                    case bool b:
                        sb.Append($"<c r=\"{refc}\" t=\"b\" s=\"{(int)st}\"><v>{(b ? 1 : 0)}</v></c>");
                        break;
                    default:
                        var num = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                        if (st == CellStyle.Default) st = v is int or long ? CellStyle.Integer : CellStyle.Decimal;
                        sb.Append($"<c r=\"{refc}\" s=\"{(int)st}\"><v>{num.ToString("R", CultureInfo.InvariantCulture)}</v></c>");
                        break;
                }
            }
            sb.Append("</row>");
        }
        sb.Append("</sheetData>");
        if (hasHeader && s.Rows.Count > 1)
            sb.Append($"<autoFilter ref=\"A1:{Col(s.Rows[0].Length - 1)}{s.Rows.Count}\"/>");
        sb.Append("</worksheet>");
        return sb.ToString();
    }

    public static string Col(int index)
    {
        var s = "";
        index++;
        while (index > 0) { int m = (index - 1) % 26; s = (char)('A' + m) + s; index = (index - 1) / 26; }
        return s;
    }

    private static string Esc(string s)
    {
        // strip characters that are illegal in XML 1.0
        var clean = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (ch == '\t' || ch == '\n' || ch == '\r' || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD) || char.IsSurrogate(ch))
                clean.Append(ch);
        return SecurityElement.Escape(clean.ToString()) ?? "";
    }
}
