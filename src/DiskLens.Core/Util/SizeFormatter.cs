using System.Globalization;

namespace DiskLens.Core.Util;

public enum SizeUnit { Auto, Bytes, KB, MB, GB, TB }

public static class SizeFormatter
{
    private static readonly string[] Units = { "Bytes", "KB", "MB", "GB", "TB", "PB" };

    public static string Format(long bytes, SizeUnit unit = SizeUnit.Auto, int decimals = 1)
    {
        var ci = CultureInfo.CurrentCulture;
        if (unit == SizeUnit.Bytes) return bytes.ToString("N0", ci) + " Bytes";
        if (unit != SizeUnit.Auto)
        {
            int idx = (int)unit - 1;
            return (bytes / Math.Pow(1024, idx)).ToString("N" + decimals, ci) + " " + Units[idx];
        }
        if (Math.Abs(bytes) < 1024) return bytes.ToString("N0", ci) + " Bytes";
        double v = bytes;
        int i = 0;
        while (Math.Abs(v) >= 1024 && i < Units.Length - 1) { v /= 1024; i++; }
        return v.ToString("N" + decimals, ci) + " " + Units[i];
    }

    public static string FormatCount(long n) => n.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>Parses "10MB", "1.5 GB", "500k", "123" (bytes).</summary>
    public static bool TryParse(string? text, out long bytes)
    {
        bytes = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim().ToUpperInvariant().Replace("BYTES", "").Replace("B", "").Trim();
        long mult = 1;
        if (text.EndsWith("K")) { mult = 1L << 10; text = text[..^1]; }
        else if (text.EndsWith("M")) { mult = 1L << 20; text = text[..^1]; }
        else if (text.EndsWith("G")) { mult = 1L << 30; text = text[..^1]; }
        else if (text.EndsWith("T")) { mult = 1L << 40; text = text[..^1]; }
        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return false;
        bytes = (long)(v * mult);
        return true;
    }
}
