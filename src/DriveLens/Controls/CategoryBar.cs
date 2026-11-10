using System.Windows;
using System.Windows.Media;

namespace DriveLens.Controls;

/// <summary>
/// One stacked bar splitting a total across the eight file categories. <see cref="Shares"/>
/// holds one fraction per category, in <c>FileCategory</c> order.
/// </summary>
public sealed class CategoryBar : FrameworkElement
{
    private const double Gap = 2;

    public static readonly DependencyProperty SharesProperty = DependencyProperty.Register(
        nameof(Shares), typeof(double[]), typeof(CategoryBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VideoBrushProperty = RegisterBrush(nameof(VideoBrush));
    public static readonly DependencyProperty ImagesBrushProperty = RegisterBrush(nameof(ImagesBrush));
    public static readonly DependencyProperty AudioBrushProperty = RegisterBrush(nameof(AudioBrush));
    public static readonly DependencyProperty DocumentsBrushProperty = RegisterBrush(nameof(DocumentsBrush));
    public static readonly DependencyProperty ArchivesBrushProperty = RegisterBrush(nameof(ArchivesBrush));
    public static readonly DependencyProperty AppsBrushProperty = RegisterBrush(nameof(AppsBrush));
    public static readonly DependencyProperty CodeBrushProperty = RegisterBrush(nameof(CodeBrush));
    public static readonly DependencyProperty OtherBrushProperty = RegisterBrush(nameof(OtherBrush));

    private static DependencyProperty RegisterBrush(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(CategoryBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public double[]? Shares
    {
        get => (double[]?)GetValue(SharesProperty);
        set => SetValue(SharesProperty, value);
    }

    public Brush? VideoBrush { get => (Brush?)GetValue(VideoBrushProperty); set => SetValue(VideoBrushProperty, value); }
    public Brush? ImagesBrush { get => (Brush?)GetValue(ImagesBrushProperty); set => SetValue(ImagesBrushProperty, value); }
    public Brush? AudioBrush { get => (Brush?)GetValue(AudioBrushProperty); set => SetValue(AudioBrushProperty, value); }
    public Brush? DocumentsBrush { get => (Brush?)GetValue(DocumentsBrushProperty); set => SetValue(DocumentsBrushProperty, value); }
    public Brush? ArchivesBrush { get => (Brush?)GetValue(ArchivesBrushProperty); set => SetValue(ArchivesBrushProperty, value); }
    public Brush? AppsBrush { get => (Brush?)GetValue(AppsBrushProperty); set => SetValue(AppsBrushProperty, value); }
    public Brush? CodeBrush { get => (Brush?)GetValue(CodeBrushProperty); set => SetValue(CodeBrushProperty, value); }
    public Brush? OtherBrush { get => (Brush?)GetValue(OtherBrushProperty); set => SetValue(OtherBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight;
        var shares = Shares;
        if (width <= 0 || height <= 0 || shares == null) return;

        Brush?[] brushes =
        [
            VideoBrush, ImagesBrush, AudioBrush, DocumentsBrush, ArchivesBrush, AppsBrush, CodeBrush, OtherBrush,
        ];

        double total = 0;
        int visible = 0;
        for (int i = 0; i < shares.Length && i < brushes.Length; i++)
        {
            if (shares[i] > 0)
            {
                total += shares[i];
                visible++;
            }
        }
        if (total <= 0) return;

        double radius = Math.Min(4, height / 2);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height), radius, radius));

        double usable = width - Gap * (visible - 1);
        double x = 0;
        for (int i = 0; i < shares.Length && i < brushes.Length; i++)
        {
            if (shares[i] <= 0) continue;
            double segment = usable * shares[i] / total;
            if (brushes[i] is { } brush) dc.DrawRectangle(brush, null, new Rect(x, 0, Math.Max(segment, 1), height));
            x += segment + Gap;
        }
        dc.Pop();
    }
}
