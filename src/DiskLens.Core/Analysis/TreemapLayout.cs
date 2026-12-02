using DiskLens.Core.Model;

namespace DiskLens.Core.Analysis;

public readonly record struct RectD(double X, double Y, double W, double H)
{
    public double Area => W * H;
    public bool Contains(double px, double py) => px >= X && py >= Y && px < X + W && py < Y + H;
}

public readonly record struct TreemapItem(FsNode Node, RectD Rect, int Depth, bool HasHeader);

/// <summary>
/// Squarified treemap (Bruls, Huizing, van Wijk). Folders get a small title strip and their
/// children are nested inside, like TreeSize's treemap view.
/// </summary>
public static class TreemapLayout
{
    public sealed class Options
    {
        public int MaxDepth { get; set; } = 6;
        public double MinSize { get; set; } = 3;          // don't emit rects smaller than this (px)
        public double HeaderHeight { get; set; } = 16;    // title strip for folders
        public double Padding { get; set; } = 2;
        public int MaxItems { get; set; } = 25_000;
    }

    public static List<TreemapItem> Layout(FsNode root, RectD bounds, Options? o = null)
    {
        o ??= new Options();
        var output = new List<TreemapItem>();
        var queue = new Queue<(FsNode node, RectD rect, int depth)>();
        queue.Enqueue((root, bounds, 0));
        while (queue.Count > 0 && output.Count < o.MaxItems)
        {
            var (node, rect, depth) = queue.Dequeue();
            bool canNest = node.IsDirectory && depth < o.MaxDepth && node.Children!.Count > 0
                           && rect.W > o.Padding * 2 + 8 && rect.H > o.HeaderHeight + o.Padding * 2 + 8;
            output.Add(new TreemapItem(node, rect, depth, canNest));
            if (!canNest) continue;

            var inner = new RectD(rect.X + o.Padding, rect.Y + o.HeaderHeight, rect.W - 2 * o.Padding, rect.H - o.HeaderHeight - o.Padding);
            var kids = node.Children!.Where(c => c.Size > 0).OrderByDescending(c => c.Size).ToList();
            if (kids.Count == 0) continue;
            foreach (var (child, r) in Squarify(kids, inner))
                if (r.W >= o.MinSize && r.H >= o.MinSize)
                    queue.Enqueue((child, r, depth + 1));
        }
        return output;
    }

    /// <summary>Lays out nodes (sorted by size descending) into rect.</summary>
    public static List<(FsNode node, RectD rect)> Squarify(IReadOnlyList<FsNode> nodes, RectD rect)
    {
        var result = new List<(FsNode, RectD)>(nodes.Count);
        double total = 0;
        foreach (var n in nodes) total += n.Size;
        if (total <= 0 || rect.W <= 0 || rect.H <= 0) return result;
        double scale = rect.W * rect.H / total;

        int i = 0;
        var r = rect;
        while (i < nodes.Count)
        {
            double shortSide = Math.Min(r.W, r.H);
            if (shortSide <= 0) break;
            int rowStart = i;
            double rowSum = nodes[i].Size * scale;
            double worst = Worst(rowSum, nodes[i].Size * scale, nodes[i].Size * scale, shortSide);
            i++;
            while (i < nodes.Count)
            {
                double a = nodes[i].Size * scale;
                double newSum = rowSum + a;
                double newWorst = Worst(newSum, nodes[rowStart].Size * scale, a, shortSide);
                if (newWorst > worst) break;
                rowSum = newSum; worst = newWorst; i++;
            }

            // lay the row along the short side
            bool horizontal = r.W >= r.H; // row is a vertical strip on the left when wide
            double thickness = rowSum / shortSide;
            double offset = 0;
            for (int k = rowStart; k < i; k++)
            {
                double len = nodes[k].Size * scale / thickness;
                var cell = horizontal
                    ? new RectD(r.X, r.Y + offset, thickness, len)
                    : new RectD(r.X + offset, r.Y, len, thickness);
                result.Add((nodes[k], cell));
                offset += len;
            }
            r = horizontal
                ? new RectD(r.X + thickness, r.Y, Math.Max(0, r.W - thickness), r.H)
                : new RectD(r.X, r.Y + thickness, r.W, Math.Max(0, r.H - thickness));
        }
        return result;
    }

    private static double Worst(double sum, double max, double min, double side)
    {
        // nodes are sorted descending, so first = max, last added = min
        double s2 = sum * sum, w2 = side * side;
        return Math.Max(w2 * max / s2, s2 / (w2 * min));
    }
}
