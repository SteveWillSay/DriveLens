using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DriveLens.Core;
using DriveLens.Core.Scan;
using DriveLens.ViewModels;

namespace DriveLens.Controls;

public enum MapBlockKind
{
    /// <summary>A folder drawn as a titled frame around its contents.</summary>
    Frame,
    /// <summary>A folder drawn as one solid block.</summary>
    Folder,
    /// <summary>The files directly inside a folder.</summary>
    Files,
    /// <summary>Everything too small to draw individually, merged.</summary>
    Rest,
}

/// <summary>What the pointer is over. <see cref="Share"/> is relative to the mapped folder.</summary>
public readonly record struct MapHit(DirNode Node, MapBlockKind Kind, long Value, double Share, int Count);

/// <summary>
/// A treemap of one folder: every subfolder is a rectangle whose area is its share of the
/// total, nested inside its parent. Each top-level folder gets its own colour, so its whole
/// territory reads at a glance.
/// </summary>
public sealed class Treemap : FrameworkElement
{
    private const double HeaderHeight = 20;
    private const double MinBlockArea = 36;     // below this many square pixels, merge into "smaller items"
    private const double MinSplitSide = 26;     // a folder narrower than this is drawn solid, not subdivided
    private const int MaxDepth = 24;
    private const int ToneCount = 8;
    private const int NeutralTone = ToneCount - 1;
    private const int Unclaimed = -1;           // no colour handed out yet on this branch
    private const int TitledLevels = 2;         // how many nested levels get a title strip

    /// <summary>Background luminance above which dark text contrasts better than light text.</summary>
    private const double InkCrossover = 0.19;

    private struct Block
    {
        public Rect Rect;
        public DirNode Node;
        public MapBlockKind Kind;
        public byte Tone;
        public byte Shade;
        public bool Header;
        public long Value;
        public int Count;
    }

    private readonly record struct Item(DirNode Node, long Value, bool IsFiles);

    private static readonly Typeface Regular = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Semibold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush DarkInk = Frozen(Color.FromRgb(0x10, 0x16, 0x1D));
    private static readonly Brush LightInk = Frozen(Color.FromRgb(0xF4, 0xF6, 0xF9));

    private readonly DrawingVisual _blocksVisual = new();
    private readonly DrawingVisual _overlayVisual = new();
    private readonly List<Block> _blocks = new();
    private readonly Brush[,] _fills = new Brush[ToneCount, 3];
    private readonly Brush[] _frames = new Brush[ToneCount];
    private readonly Brush[] _fileFills = new Brush[ToneCount];
    private readonly Brush[] _inkOnFill = new Brush[ToneCount];
    private readonly Brush[] _inkOnFiles = new Brush[ToneCount];

    private long _total;
    private int _hover = -1;
    private double _pixelsPerDip = 1;

    public Treemap()
    {
        // Crisp block edges at any display scale; text stays smooth.
        RenderOptions.SetEdgeMode(_blocksVisual, EdgeMode.Aliased);
        RenderOptions.SetEdgeMode(_overlayVisual, EdgeMode.Aliased);
        AddVisualChild(_blocksVisual);
        AddVisualChild(_overlayVisual);
        ClipToBounds = true;
        Focusable = false;
    }

    /// <summary>Pointer moved onto a different block, or off the map (null).</summary>
    public event Action<MapHit?>? HoverChanged;

    public event Action<MapHit>? BlockClicked;

    /// <summary>A block was double-clicked.</summary>
    public event Action<MapHit>? BlockActivated;

    // --- properties ------------------------------------------------------------------------

    public static readonly DependencyProperty RootProperty = Register(nameof(Root), typeof(DirNode), null, relayout: true);
    public static readonly DependencyProperty MetricProperty = Register(nameof(Metric), typeof(Metric), Metric.Size, relayout: true);
    public static readonly DependencyProperty VersionProperty = Register(nameof(Version), typeof(int), 0, relayout: true);
    public static readonly DependencyProperty SelectedNodeProperty = Register(nameof(SelectedNode), typeof(DirNode), null, relayout: false);
    public static readonly DependencyProperty CanvasColorProperty = Register(nameof(CanvasColor), typeof(Color), Colors.Black, relayout: true);
    public static readonly DependencyProperty SurfaceProperty = Register(nameof(Surface), typeof(Brush), null, relayout: true);
    public static readonly DependencyProperty InkProperty = Register(nameof(Ink), typeof(Brush), null, relayout: true);
    public static readonly DependencyProperty MutedInkProperty = Register(nameof(MutedInk), typeof(Brush), null, relayout: true);
    public static readonly DependencyProperty Tone0Property = Register(nameof(Tone0), typeof(Brush), null, relayout: true);
    public static readonly DependencyProperty Tone1Property = Register(nameof(Tone1), typeof(Brush), null, relayout: true);
    public static readonly DependencyProperty Tone2Property = Register(nameof(Tone2), typeof(Brush), null, relayout: true);
    public static readonly DependencyProperty Tone3Property = Register(nameof(Tone3), typeof(Brush), null, relayout: true);
    public static readonly DependencyProperty Tone4Property = Register(nameof(Tone4), typeof(Brush), null, relayout: true);
    public static readonly DependencyProperty Tone5Property = Register(nameof(Tone5), typeof(Brush), null, relayout: true);
    public static readonly DependencyProperty Tone6Property = Register(nameof(Tone6), typeof(Brush), null, relayout: true);
    public static readonly DependencyProperty Tone7Property = Register(nameof(Tone7), typeof(Brush), null, relayout: true);

    private static DependencyProperty Register(string name, Type type, object? defaultValue, bool relayout) =>
        DependencyProperty.Register(name, type, typeof(Treemap), new FrameworkPropertyMetadata(defaultValue,
            relayout ? FrameworkPropertyMetadataOptions.AffectsRender : FrameworkPropertyMetadataOptions.None,
            relayout ? null : static (d, _) => ((Treemap)d).RenderOverlay()));

    /// <summary>The folder being mapped.</summary>
    public DirNode? Root { get => (DirNode?)GetValue(RootProperty); set => SetValue(RootProperty, value); }

    /// <summary>What block area stands for.</summary>
    public Metric Metric { get => (Metric)GetValue(MetricProperty); set => SetValue(MetricProperty, value); }

    /// <summary>Bump to redraw after the underlying totals have changed (a scan in progress).</summary>
    public int Version { get => (int)GetValue(VersionProperty); set => SetValue(VersionProperty, value); }

    /// <summary>The folder to outline, usually whatever is selected in the list.</summary>
    public DirNode? SelectedNode { get => (DirNode?)GetValue(SelectedNodeProperty); set => SetValue(SelectedNodeProperty, value); }

    /// <summary>Window background; block colours are tinted toward it for frames and file blocks.</summary>
    public Color CanvasColor { get => (Color)GetValue(CanvasColorProperty); set => SetValue(CanvasColorProperty, value); }

    public Brush? Surface { get => (Brush?)GetValue(SurfaceProperty); set => SetValue(SurfaceProperty, value); }
    public Brush? Ink { get => (Brush?)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public Brush? MutedInk { get => (Brush?)GetValue(MutedInkProperty); set => SetValue(MutedInkProperty, value); }
    public Brush? Tone0 { get => (Brush?)GetValue(Tone0Property); set => SetValue(Tone0Property, value); }
    public Brush? Tone1 { get => (Brush?)GetValue(Tone1Property); set => SetValue(Tone1Property, value); }
    public Brush? Tone2 { get => (Brush?)GetValue(Tone2Property); set => SetValue(Tone2Property, value); }
    public Brush? Tone3 { get => (Brush?)GetValue(Tone3Property); set => SetValue(Tone3Property, value); }
    public Brush? Tone4 { get => (Brush?)GetValue(Tone4Property); set => SetValue(Tone4Property, value); }
    public Brush? Tone5 { get => (Brush?)GetValue(Tone5Property); set => SetValue(Tone5Property, value); }
    public Brush? Tone6 { get => (Brush?)GetValue(Tone6Property); set => SetValue(Tone6Property, value); }

    /// <summary>The neutral tone, used for loose files at the top level and for merged leftovers.</summary>
    public Brush? Tone7 { get => (Brush?)GetValue(Tone7Property); set => SetValue(Tone7Property, value); }

    // --- visual tree ------------------------------------------------------------------------

    protected override int VisualChildrenCount => 2;

    protected override Visual GetVisualChild(int index) => index == 0 ? _blocksVisual : _overlayVisual;

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);

    /// <summary>WPF calls this once per layout pass after anything that affects the picture changed.</summary>
    protected override void OnRender(DrawingContext drawingContext)
    {
        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        BuildPalette();
        BuildLayout();
        RenderBlocks();
        _hover = -1;
        RenderOverlay();
    }

    // --- layout ------------------------------------------------------------------------------

    private long ValueOf(DirNode node, Metric metric) => metric switch
    {
        Metric.Allocated => node.Allocated,
        Metric.Files => node.Files,
        _ => node.Size,
    };

    private static long OwnValueOf(DirNode node, Metric metric) => metric switch
    {
        Metric.Allocated => node.OwnAllocated,
        Metric.Files => node.OwnFiles,
        _ => node.OwnSize,
    };

    private void BuildLayout()
    {
        _blocks.Clear();
        _total = 0;
        var root = Root;
        if (root == null || ActualWidth < 12 || ActualHeight < 12) return;

        Metric metric = Metric;
        // A short map can't spare the room for two rows of titles.
        int titled = ActualHeight < 260 ? 1 : TitledLevels;
        _total = LayoutNode(root, new Rect(0, 0, Math.Floor(ActualWidth), Math.Floor(ActualHeight)), 0, Unclaimed, titled, metric);
    }

    /// <summary>Lays out one folder's contents inside <paramref name="area"/> and returns their combined value.</summary>
    private long LayoutNode(DirNode node, Rect area, int depth, int tone, int titledLevels, Metric metric)
    {
        DirNode[] children = node.Children;
        var items = new List<Item>(children.Length + 1);
        long total = 0;
        foreach (var child in children)
        {
            long value = ValueOf(child, metric);
            if (value <= 0) continue;
            items.Add(new Item(child, value, false));
            total += value;
        }
        long own = OwnValueOf(node, metric);
        if (own > 0)
        {
            items.Add(new Item(node, own, true));
            total += own;
        }
        if (total <= 0 || area.Width < 2 || area.Height < 2) return total;

        items.Sort(static (a, b) => b.Value.CompareTo(a.Value));

        // Anything that would be a speck is merged into one block at the end.
        double scale = area.Width * area.Height / total;
        int keep = items.Count;
        while (keep > 1 && items[keep - 1].Value * scale < MinBlockArea) keep--;
        long restValue = 0;
        for (int i = keep; i < items.Count; i++) restValue += items[i].Value;
        int restCount = items.Count - keep;
        int slots = keep + (restCount > 0 ? 1 : 0);

        double[] areas = new double[slots];
        for (int i = 0; i < keep; i++) areas[i] = items[i].Value * scale;
        if (restCount > 0) areas[keep] = restValue * scale;
        Rect[] rects = new Rect[slots];
        Squarify(areas, area, rects);

        // Colours are handed out at the first level that actually branches, so mapping a folder
        // that holds one big subfolder still shows that subfolder's contents in different colours.
        int folderItems = 0;
        for (int i = 0; i < keep; i++)
        {
            if (!items[i].IsFiles) folderItems++;
        }
        bool claims = tone == Unclaimed && folderItems >= 2;

        int folderIndex = 0;
        for (int i = 0; i < keep; i++)
        {
            Item item = items[i];
            Rect rect = Snap(rects[i]);
            if (rect.Width < 1 || rect.Height < 1) continue;

            // Once a folder has claimed a colour, everything beneath it inherits that colour.
            int itemTone = tone != Unclaimed ? tone
                : item.IsFiles ? NeutralTone
                : claims ? folderIndex++ % NeutralTone
                : Unclaimed;
            byte drawTone = (byte)(itemTone == Unclaimed ? NeutralTone : itemTone);
            byte shade = (byte)(i % 3);

            if (item.IsFiles)
            {
                _blocks.Add(new Block
                {
                    Rect = rect, Node = node, Kind = MapBlockKind.Files, Tone = drawTone, Shade = shade,
                    Value = item.Value, Count = node.OwnFiles,
                });
                continue;
            }

            DirNode child = item.Node;
            bool split = depth < MaxDepth && child.Children.Length > 0 &&
                         rect.Width >= MinSplitSide && rect.Height >= MinSplitSide;
            if (!split)
            {
                _blocks.Add(new Block
                {
                    Rect = rect, Node = child, Kind = MapBlockKind.Folder,
                    Tone = (byte)(itemTone == Unclaimed ? 0 : itemTone), Shade = shade, Value = item.Value,
                });
                continue;
            }

            // Big folders near the top get a title strip; smaller ones just get a thin frame.
            bool header = titledLevels > 0 && rect.Width >= 96 && rect.Height >= 58;
            _blocks.Add(new Block
            {
                Rect = rect, Node = child, Kind = MapBlockKind.Frame, Tone = drawTone, Header = header,
                Value = item.Value,
            });
            Rect inner = header
                ? new Rect(rect.X + 2, rect.Y + HeaderHeight, Math.Max(0, rect.Width - 5), Math.Max(0, rect.Height - HeaderHeight - 3))
                : new Rect(rect.X + 1, rect.Y + 1, Math.Max(0, rect.Width - 3), Math.Max(0, rect.Height - 3));
            // A level that only passes through to a single subfolder doesn't use up a title level.
            LayoutNode(child, inner, depth + 1, itemTone, itemTone == Unclaimed ? titledLevels : titledLevels - 1, metric);
        }

        if (restCount > 0)
        {
            Rect rect = Snap(rects[keep]);
            if (rect.Width >= 1 && rect.Height >= 1)
            {
                _blocks.Add(new Block
                {
                    Rect = rect, Node = node, Kind = MapBlockKind.Rest,
                    Tone = (byte)(tone == Unclaimed ? NeutralTone : tone), Shade = 2, Value = restValue, Count = restCount,
                });
            }
        }
        return total;
    }

    /// <summary>
    /// Squarified treemap layout: fills the rectangle strip by strip along its shorter side,
    /// closing a strip as soon as adding another item would make its blocks more elongated.
    /// <paramref name="areas"/> must be sorted largest first and sum to the rectangle's area.
    /// </summary>
    private static void Squarify(double[] areas, Rect rect, Rect[] output)
    {
        double x = rect.X, y = rect.Y, width = rect.Width, height = rect.Height;
        int start = 0;
        while (start < areas.Length)
        {
            double side = Math.Min(width, height);
            if (side <= 0)
            {
                for (int i = start; i < areas.Length; i++) output[i] = Rect.Empty;
                return;
            }

            int end = start;
            double sum = 0, largest = 0, smallest = double.MaxValue, best = double.MaxValue;
            while (end < areas.Length)
            {
                double area = areas[end];
                double newSum = sum + area;
                double newLargest = Math.Max(largest, area);
                double newSmallest = Math.Min(smallest, area);
                double worst = Math.Max(side * side * newLargest / (newSum * newSum),
                    newSum * newSum / (side * side * newSmallest));
                if (end > start && worst > best) break;
                sum = newSum;
                largest = newLargest;
                smallest = newSmallest;
                best = worst;
                end++;
            }

            double thickness = sum / side;
            if (width >= height)
            {
                double top = y;
                for (int i = start; i < end; i++)
                {
                    double length = areas[i] / thickness;
                    output[i] = new Rect(x, top, thickness, length);
                    top += length;
                }
                x += thickness;
                width = Math.Max(0, width - thickness);
            }
            else
            {
                double left = x;
                for (int i = start; i < end; i++)
                {
                    double length = areas[i] / thickness;
                    output[i] = new Rect(left, y, length, thickness);
                    left += length;
                }
                y += thickness;
                height = Math.Max(0, height - thickness);
            }
            start = end;
        }
    }

    /// <summary>Rounds a rectangle's edges to whole units so neighbours share exact borders.</summary>
    private static Rect Snap(Rect rect)
    {
        if (rect.IsEmpty) return new Rect(0, 0, 0, 0);
        double left = Math.Round(rect.Left), top = Math.Round(rect.Top);
        double right = Math.Round(rect.Right), bottom = Math.Round(rect.Bottom);
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    // --- drawing -----------------------------------------------------------------------------

    private void BuildPalette()
    {
        Brush?[] tones = [Tone0, Tone1, Tone2, Tone3, Tone4, Tone5, Tone6, Tone7];
        Color canvas = CanvasColor;
        for (int i = 0; i < ToneCount; i++)
        {
            Color color = (tones[i] as SolidColorBrush)?.Color ?? Colors.Gray;
            // Three close shades keep neighbouring blocks of one folder distinguishable.
            _fills[i, 0] = Frozen(color);
            _fills[i, 1] = Frozen(Mix(color, canvas, 0.13));
            _fills[i, 2] = Frozen(Mix(color, canvas, 0.26));
            _frames[i] = Frozen(Mix(color, canvas, 0.74));
            Color files = Mix(color, canvas, 0.48);
            _fileFills[i] = Frozen(files);
            _inkOnFill[i] = Luminance(Mix(color, canvas, 0.13)) > InkCrossover ? DarkInk : LightInk;
            _inkOnFiles[i] = Luminance(files) > InkCrossover ? DarkInk : LightInk;
        }
    }

    private void RenderBlocks()
    {
        using DrawingContext dc = _blocksVisual.RenderOpen();
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        // Painting the whole area also makes all of it respond to the pointer.
        dc.DrawRectangle(Surface ?? Brushes.Transparent, null, bounds);

        Brush ink = Ink ?? LightInk;
        Brush muted = MutedInk ?? ink;
        if (_blocks.Count == 0)
        {
            if (bounds.Width > 160 && bounds.Height > 40)
            {
                var hint = Label(Root == null ? "Nothing to map yet" : "This folder is empty", 12, muted, bounds.Width - 24, false);
                dc.DrawText(hint, new Point(12, 12));
            }
            return;
        }

        Metric metric = Metric;
        foreach (ref readonly Block block in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_blocks))
        {
            Rect r = block.Rect;
            // One unit is left free on the right and bottom, which becomes the gap between blocks.
            var body = new Rect(r.X, r.Y, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));
            if (body.Width <= 0 || body.Height <= 0) continue;

            if (block.Kind == MapBlockKind.Frame)
            {
                dc.DrawRectangle(_frames[block.Tone], null, body);
                if (!block.Header) continue;

                double room = body.Width - 12;
                string value = FormatValue(block.Value, metric);
                var valueText = Label(value, 11, muted, room, false);
                bool showValue = room - valueText.Width > 70;
                var name = Label(block.Node.Name, 11.5, ink, showValue ? room - valueText.Width - 10 : room, true);
                dc.DrawText(name, new Point(body.X + 6, body.Y + 2));
                if (showValue) dc.DrawText(valueText, new Point(body.Right - 6 - valueText.Width, body.Y + 3));
                continue;
            }

            bool files = block.Kind != MapBlockKind.Folder;
            dc.DrawRectangle(files ? _fileFills[block.Tone] : _fills[block.Tone, block.Shade], null, body);

            if (body.Width < 46 || body.Height < 18) continue;
            Brush onBlock = files ? _inkOnFiles[block.Tone] : _inkOnFill[block.Tone];
            string title = block.Kind switch
            {
                MapBlockKind.Files => block.Count == 1 ? "1 file" : $"{Fmt.Count(block.Count)} files",
                MapBlockKind.Rest => $"{Fmt.Count(block.Count)} smaller items",
                _ => block.Node.Name,
            };
            dc.DrawText(Label(title, 11.5, onBlock, body.Width - 10, false), new Point(body.X + 5, body.Y + 2));
            if (body.Height >= 36 && body.Width >= 60)
            {
                dc.PushOpacity(0.78);
                dc.DrawText(Label(FormatValue(block.Value, metric), 11, onBlock, body.Width - 10, false),
                    new Point(body.X + 5, body.Y + 17));
                dc.Pop();
            }
        }
    }

    /// <summary>Outlines for the hovered block and the selected folder, drawn separately so moving the pointer is cheap.</summary>
    private void RenderOverlay()
    {
        using DrawingContext dc = _overlayVisual.RenderOpen();
        if (_blocks.Count == 0) return;

        Brush ink = Ink ?? LightInk;
        int selected = FindBlock(SelectedNode);
        if (selected >= 0)
        {
            Rect r = Outline(_blocks[selected].Rect);
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(CanvasColor), 4), r);
            dc.DrawRectangle(null, new Pen(ink, 2), r);
        }
        if (_hover >= 0 && _hover < _blocks.Count && _hover != selected)
        {
            dc.DrawRectangle(null, new Pen(ink, 1), Outline(_blocks[_hover].Rect));
        }
    }

    private static Rect Outline(Rect rect) =>
        new(rect.X + 0.5, rect.Y + 0.5, Math.Max(0, rect.Width - 2), Math.Max(0, rect.Height - 2));

    /// <summary>The block for a folder, or for its nearest ancestor that is drawn.</summary>
    private int FindBlock(DirNode? node)
    {
        var root = Root;
        for (var n = node; n != null && !ReferenceEquals(n, root); n = n.Parent)
        {
            for (int i = 0; i < _blocks.Count; i++)
            {
                if (ReferenceEquals(_blocks[i].Node, n) && _blocks[i].Kind is MapBlockKind.Frame or MapBlockKind.Folder)
                    return i;
            }
        }
        return -1;
    }

    private FormattedText Label(string text, double size, Brush brush, double maxWidth, bool semibold) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, semibold ? Semibold : Regular, size, brush, _pixelsPerDip)
        {
            MaxTextWidth = Math.Max(1, maxWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };

    public static string FormatValue(long value, Metric metric) =>
        metric == Metric.Files ? (value == 1 ? "1 file" : $"{Fmt.Count(value)} files") : Fmt.Bytes(value);

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color Mix(Color a, Color b, double amount) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * amount),
        (byte)(a.G + (b.G - a.G) * amount),
        (byte)(a.B + (b.B - a.B) * amount));

    private static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            double c = channel / 255d;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    // --- pointer -----------------------------------------------------------------------------

    private int HitBlock(Point point)
    {
        // Children are added after their parents, so the last match is the innermost block.
        for (int i = _blocks.Count - 1; i >= 0; i--)
        {
            if (_blocks[i].Rect.Contains(point)) return i;
        }
        return -1;
    }

    private MapHit ToHit(int index)
    {
        Block block = _blocks[index];
        return new MapHit(block.Node, block.Kind, block.Value, _total > 0 ? (double)block.Value / _total : 0, block.Count);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = HitBlock(e.GetPosition(this));
        if (index == _hover) return;
        _hover = index;
        RenderOverlay();
        HoverChanged?.Invoke(index >= 0 ? ToHit(index) : null);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover < 0) return;
        _hover = -1;
        RenderOverlay();
        HoverChanged?.Invoke(null);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        int index = HitBlock(e.GetPosition(this));
        if (index < 0) return;
        MapHit hit = ToHit(index);
        if (e.ClickCount >= 2) BlockActivated?.Invoke(hit);
        else BlockClicked?.Invoke(hit);
        e.Handled = true;
    }
}
