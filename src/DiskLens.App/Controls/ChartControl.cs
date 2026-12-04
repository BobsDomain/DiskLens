using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DiskLens.App.Services;
using DiskLens.App.ViewModels;
using DiskLens.Core.Analysis;
using DiskLens.Core.Model;
using DiskLens.Core.Util;

namespace DiskLens.App.Controls;

/// <summary>
/// Draws the selected folder as a cushion-shaded treemap, a pie chart or a bar chart.
/// Click selects an item, double-click drills into a folder, hover reports the item.
/// </summary>
public sealed class ChartControl : FrameworkElement
{
    public static readonly DependencyProperty RootProperty = DependencyProperty.Register(
        nameof(Root), typeof(FsNode), typeof(ChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ChartControl)d).Invalidate()));

    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(ChartMode), typeof(ChartControl),
        new FrameworkPropertyMetadata(ChartMode.Treemap, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ChartControl)d).Invalidate()));

    public static readonly DependencyProperty MaxDepthProperty = DependencyProperty.Register(
        nameof(MaxDepth), typeof(int), typeof(ChartControl),
        new FrameworkPropertyMetadata(4, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ChartControl)d).Invalidate()));

    public static readonly DependencyProperty HoverTextProperty = DependencyProperty.Register(
        nameof(HoverText), typeof(string), typeof(ChartControl), new PropertyMetadata(""));

    public FsNode? Root { get => (FsNode?)GetValue(RootProperty); set => SetValue(RootProperty, value); }
    public ChartMode Mode { get => (ChartMode)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public int MaxDepth { get => (int)GetValue(MaxDepthProperty); set => SetValue(MaxDepthProperty, value); }
    public string HoverText { get => (string)GetValue(HoverTextProperty); set => SetValue(HoverTextProperty, value); }

    /// <summary>Raised on double-click with the node under the mouse.</summary>
    public event EventHandler<FsNode>? NodeActivated;
    /// <summary>Raised on single click.</summary>
    public event EventHandler<FsNode>? NodeClicked;

    private List<TreemapItem>? _layout;
    private Size _layoutSize;
    private readonly List<(Geometry geo, FsNode node)> _hitRegions = new();
    private FsNode? _hover;
    private TreemapItem? _hoverItem;

    private static readonly Brush[] BaseBrushes = MainViewModel.Palette
        .Select(c => (Brush)new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)))
        .Select(b => { b.Freeze(); return b; }).ToArray();

    private readonly Dictionary<(int color, int depth, bool file), Brush> _cushions = new();
    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Typeface FaceBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Pen Outline = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)), 1));
    private static readonly Pen HoverPen = Frozen(new Pen(Brushes.Yellow, 2));

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public ChartControl()
    {
        ClipToBounds = true;
        Focusable = true;
        SnapsToDevicePixels = true;
        SizeChanged += (_, _) => Invalidate();
        Loaded += (_, _) => ThemeManager.Changed += OnThemeChanged;
        Unloaded += (_, _) => ThemeManager.Changed -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => Invalidate();

    // theme-dependent colours
    private static bool Dark => ThemeManager.IsDark;
    private static readonly Brush DarkSurface = Frozen(new SolidColorBrush(Color.FromRgb(0x1B, 0x1D, 0x21)));
    private static readonly Brush DarkText = Frozen(new SolidColorBrush(Color.FromRgb(0xE6, 0xE8, 0xEB)));
    private static readonly Brush DarkMuted = Frozen(new SolidColorBrush(Color.FromRgb(0x9A, 0xA4, 0xB2)));
    private static readonly Brush DarkEmpty = Frozen(new SolidColorBrush(Color.FromRgb(0x4A, 0x50, 0x58)));
    private static readonly Brush RootLight = Frozen(new SolidColorBrush(Color.FromRgb(0x44, 0x4C, 0x56)));
    private static readonly Brush RootDark = Frozen(new SolidColorBrush(Color.FromRgb(0x2C, 0x31, 0x38)));
    private static readonly Pen OutlineDark = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(140, 20, 22, 26)), 1));
    private static Brush SurfaceBrush => Dark ? DarkSurface : Brushes.White;
    private static Brush TextBrush => Dark ? DarkText : Brushes.Black;
    private static Brush MutedBrush => Dark ? DarkMuted : Brushes.DimGray;
    private static Brush OtherBrush => Dark ? DarkEmpty : Brushes.LightGray;
    private static Pen CellOutline => Dark ? OutlineDark : Outline;

    private void Invalidate()
    {
        _layout = null;
        _hover = null;
        _hoverItem = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(SurfaceBrush, null, new Rect(RenderSize));
        _hitRegions.Clear();
        var root = Root;
        if (root == null || RenderSize.Width < 20 || RenderSize.Height < 20)
        {
            DrawCentered(dc, "Scan a drive or folder to see the chart.");
            return;
        }
        if (root.Size == 0) { DrawCentered(dc, "This folder is empty."); return; }

        switch (Mode)
        {
            case ChartMode.Pie: RenderPie(dc, root); break;
            case ChartMode.Bars: RenderBars(dc, root); break;
            default: RenderTreemap(dc, root); break;
        }
    }

    private double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private FormattedText Text(string s, double size, Brush brush, bool bold = false)
        => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? FaceBold : Face, size, brush, Dpi);

    private void DrawCentered(DrawingContext dc, string msg)
    {
        var t = Text(msg, 14, MutedBrush);
        dc.DrawText(t, new Point((RenderSize.Width - t.Width) / 2, (RenderSize.Height - t.Height) / 2));
    }

    // ------------------------------------------------------------------ treemap

    private Brush Cushion(int color, int depth, bool file)
    {
        var key = (color, Math.Min(depth, 8), file);
        if (_cushions.TryGetValue(key, out var b)) return b;
        var c = ((SolidColorBrush)BaseBrushes[color]).Color;
        double lighten = Math.Min(0.55, (depth - 1) * 0.09 + (file ? 0.12 : 0));
        Color Mix(Color a, double f) => Color.FromRgb((byte)(a.R + (255 - a.R) * f), (byte)(a.G + (255 - a.G) * f), (byte)(a.B + (255 - a.B) * f));
        Color Dark(Color a, double f) => Color.FromRgb((byte)(a.R * (1 - f)), (byte)(a.G * (1 - f)), (byte)(a.B * (1 - f)));
        var baseC = Mix(c, lighten);
        var brush = new LinearGradientBrush(Mix(baseC, 0.28), Dark(baseC, 0.18), new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        _cushions[key] = brush;
        return brush;
    }

    private void RenderTreemap(DrawingContext dc, FsNode root)
    {
        if (_layout == null || _layoutSize != RenderSize)
        {
            _layoutSize = RenderSize;
            _layout = TreemapLayout.Layout(root, new RectD(0, 0, RenderSize.Width, RenderSize.Height),
                new TreemapLayout.Options { MaxDepth = MaxDepth, HeaderHeight = 17, Padding = 2, MinSize = 3 });
        }

        // colour = index of the top-level child the item belongs to
        var topIndex = new Dictionary<FsNode, int>();
        if (root.Children != null)
            for (int i = 0; i < root.Children.Count; i++) topIndex[root.Children[i]] = i % BaseBrushes.Length;

        foreach (var it in _layout)
        {
            var r = new Rect(it.Rect.X, it.Rect.Y, it.Rect.W, it.Rect.H);
            if (it.Depth == 0)
            {
                dc.DrawRectangle(Dark ? RootDark : RootLight, null, r);
                DrawLabel(dc, r, root.Name + "  –  " + SizeFormatter.Format(root.Size), Brushes.White, true);
                continue;
            }
            var top = it.Node;
            while (top.Parent != null && top.Parent != root) top = top.Parent;
            int ci = topIndex.TryGetValue(top, out var idx) ? idx : 0;
            dc.DrawRectangle(Cushion(ci, it.Depth, !it.Node.IsDirectory), CellOutline, r);
            if (it.HasHeader)
                DrawLabel(dc, r, it.Node.Name + "  " + SizeFormatter.Format(it.Node.Size), Brushes.White, true);
            else if (r.Width > 46 && r.Height > 26)
            {
                DrawLabel(dc, r, it.Node.Name, Brushes.White, false);
                if (r.Height > 40)
                    DrawLabel(dc, new Rect(r.X, r.Y + 14, r.Width, r.Height - 14), SizeFormatter.Format(it.Node.Size), new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)), false);
            }
        }

        if (_hoverItem is { } h && h.Depth > 0)
            dc.DrawRectangle(null, HoverPen, new Rect(h.Rect.X + 1, h.Rect.Y + 1, Math.Max(0, h.Rect.W - 2), Math.Max(0, h.Rect.H - 2)));
    }

    private void DrawLabel(DrawingContext dc, Rect r, string text, Brush brush, bool bold)
    {
        if (r.Width < 24 || r.Height < 13) return;
        var t = Text(text, 11, brush, bold);
        t.MaxTextWidth = Math.Max(1, r.Width - 6);
        t.MaxLineCount = 1;
        t.Trimming = TextTrimming.CharacterEllipsis;
        dc.PushClip(new RectangleGeometry(r));
        dc.DrawText(t, new Point(r.X + 3, r.Y + 1));
        dc.Pop();
    }

    private TreemapItem? HitTreemap(Point p)
    {
        if (_layout == null) return null;
        // deepest item containing p (layout is breadth-first, so scan from the end)
        for (int i = _layout.Count - 1; i >= 0; i--)
            if (_layout[i].Rect.Contains(p.X, p.Y)) return _layout[i];
        return null;
    }

    // ------------------------------------------------------------------ pie

    private List<(FsNode? node, string label, long size)> TopSlices(FsNode root, int max)
    {
        var kids = root.Children!.Where(c => c.Size > 0).OrderByDescending(c => c.Size).ToList();
        var list = new List<(FsNode? node, string label, long size)>();
        foreach (var c in kids.Take(max)) list.Add((c, c.Name, c.Size));
        long rest = kids.Skip(max).Sum(c => c.Size);
        if (rest > 0) list.Add((null, $"{kids.Count - max} other items", rest));
        return list;
    }

    private void RenderPie(DrawingContext dc, FsNode root)
    {
        var slices = TopSlices(root, 12);
        double total = slices.Sum(s => (double)s.size);
        double legendW = Math.Min(330, RenderSize.Width * 0.42);
        double d = Math.Min(RenderSize.Width - legendW - 40, RenderSize.Height - 40);
        if (d < 40) d = 40;
        var center = new Point(20 + d / 2, RenderSize.Height / 2);
        double radius = d / 2, inner = radius * 0.5;
        double angle = -Math.PI / 2;
        for (int i = 0; i < slices.Count; i++)
        {
            double sweep = slices[i].size / total * 2 * Math.PI;
            var brush = slices[i].node == null ? OtherBrush : Cushion(i % BaseBrushes.Length, 1, false);
            Geometry geo;
            if (sweep >= 2 * Math.PI - 1e-6)
                geo = new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(center, radius, radius), new EllipseGeometry(center, inner, inner));
            else
                geo = Donut(center, radius, inner, angle, angle + sweep);
            geo.Freeze();
            dc.DrawGeometry(brush, CellOutline, geo);
            if (slices[i].node != null) _hitRegions.Add((geo, slices[i].node!));
            if (ReferenceEquals(_hover, slices[i].node)) dc.DrawGeometry(null, HoverPen, geo);
            angle += sweep;
        }
        var title = Text(SizeFormatter.Format(root.Size), 15, TextBrush, true);
        dc.DrawText(title, new Point(center.X - title.Width / 2, center.Y - title.Height / 2));

        // legend
        double x = center.X + radius + 30, y = Math.Max(10, center.Y - slices.Count * 11);
        for (int i = 0; i < slices.Count; i++)
        {
            var brush = slices[i].node == null ? OtherBrush : BaseBrushes[i % BaseBrushes.Length];
            dc.DrawRectangle(brush, null, new Rect(x, y + 3, 12, 12));
            var t = Text($"{slices[i].label}  –  {SizeFormatter.Format(slices[i].size)} ({slices[i].size * 100.0 / total:0.0}%)", 12, TextBrush);
            t.MaxTextWidth = Math.Max(10, RenderSize.Width - x - 24);
            t.MaxLineCount = 1;
            t.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(t, new Point(x + 18, y));
            if (slices[i].node != null) _hitRegions.Add((new RectangleGeometry(new Rect(x, y, t.MaxTextWidth + 18, 20)), slices[i].node!));
            y += 22;
        }
    }

    private static Geometry Donut(Point c, double r, double ri, double a0, double a1)
    {
        Point P(double rad, double a) => new(c.X + rad * Math.Cos(a), c.Y + rad * Math.Sin(a));
        bool large = a1 - a0 > Math.PI;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(r, a0), true, true);
            ctx.ArcTo(P(r, a1), new Size(r, r), 0, large, SweepDirection.Clockwise, true, false);
            ctx.LineTo(P(ri, a1), true, false);
            ctx.ArcTo(P(ri, a0), new Size(ri, ri), 0, large, SweepDirection.Counterclockwise, true, false);
        }
        return g;
    }

    // ------------------------------------------------------------------ bars

    private void RenderBars(DrawingContext dc, FsNode root)
    {
        int max = Math.Max(1, (int)((RenderSize.Height - 20) / 26));
        var slices = TopSlices(root, Math.Min(max - 1, 40));
        long biggest = slices.Count == 0 ? 1 : slices.Max(s => s.size);
        double labelW = Math.Min(260, RenderSize.Width * 0.35);
        double barMax = RenderSize.Width - labelW - 140;
        double y = 10;
        for (int i = 0; i < slices.Count; i++)
        {
            var name = Text(slices[i].label, 12, TextBrush);
            name.MaxTextWidth = labelW - 10; name.MaxLineCount = 1; name.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(name, new Point(10, y + 3));
            double w = Math.Max(2, barMax * slices[i].size / biggest);
            var rect = new Rect(labelW, y, w, 20);
            var brush = slices[i].node == null ? OtherBrush : Cushion(i % BaseBrushes.Length, 1, slices[i].node is { IsDirectory: false });
            dc.DrawRectangle(brush, null, rect);
            if (ReferenceEquals(_hover, slices[i].node)) dc.DrawRectangle(null, HoverPen, rect);
            var val = Text($"{SizeFormatter.Format(slices[i].size)}  ({slices[i].size * 100.0 / Math.Max(1, root.Size):0.0}%)", 12, MutedBrush);
            dc.DrawText(val, new Point(labelW + w + 8, y + 3));
            if (slices[i].node != null) _hitRegions.Add((new RectangleGeometry(new Rect(0, y, RenderSize.Width, 22)), slices[i].node!));
            y += 26;
        }
    }

    // ------------------------------------------------------------------ mouse

    private FsNode? HitTest(Point p, out TreemapItem? item)
    {
        item = null;
        if (Mode == ChartMode.Treemap)
        {
            item = HitTreemap(p);
            return item?.Node;
        }
        foreach (var (geo, node) in _hitRegions)
            if (geo.FillContains(p)) return node;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var n = HitTest(e.GetPosition(this), out var item);
        if (ReferenceEquals(n, _hover)) return;
        _hover = n;
        _hoverItem = item;
        HoverText = n == null ? "" :
            $"{n.FullPath}   ·   {SizeFormatter.Format(n.Size)}" +
            (n.IsDirectory ? $"   ·   {n.FileCount:N0} files, {n.FolderCount:N0} folders" : "") +
            (n.LastWriteUtc != 0 ? $"   ·   modified {n.LastWrite:yyyy-MM-dd}" : "");
        Cursor = n == null ? Cursors.Arrow : Cursors.Hand;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null; _hoverItem = null;
        HoverText = "";
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var n = HitTest(e.GetPosition(this), out _);
        if (n == null || ReferenceEquals(n, Root)) return;
        if (e.ClickCount >= 2) NodeActivated?.Invoke(this, n);
        else NodeClicked?.Invoke(this, n);
    }
}
