using System.Windows;
using System.Windows.Media;

namespace DriveLens.Controls;

/// <summary>
/// A slim horizontal bar showing a 0–1 share. With no explicit <see cref="Fill"/> the colour
/// steps from cool to hot as the share grows, so the space hogs stand out while scanning a column.
/// </summary>
public sealed class ShareBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(ShareBar),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(ShareBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(ShareBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LowColorProperty = DependencyProperty.Register(
        nameof(LowColor), typeof(Color), typeof(ShareBar),
        new FrameworkPropertyMetadata(Colors.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MidColorProperty = DependencyProperty.Register(
        nameof(MidColor), typeof(Color), typeof(ShareBar),
        new FrameworkPropertyMetadata(Colors.Goldenrod, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HighColorProperty = DependencyProperty.Register(
        nameof(HighColor), typeof(Color), typeof(ShareBar),
        new FrameworkPropertyMetadata(Colors.OrangeRed, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Brush? Track
    {
        get => (Brush?)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public Color LowColor
    {
        get => (Color)GetValue(LowColorProperty);
        set => SetValue(LowColorProperty, value);
    }

    public Color MidColor
    {
        get => (Color)GetValue(MidColorProperty);
        set => SetValue(MidColorProperty, value);
    }

    public Color HighColor
    {
        get => (Color)GetValue(HighColorProperty);
        set => SetValue(HighColorProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        double radius = height / 2;

        if (Track is { } track)
            dc.DrawRoundedRectangle(track, null, new Rect(0, 0, width, height), radius, radius);

        double value = Value;
        if (double.IsNaN(value) || value <= 0) return;
        value = Math.Min(1, value);

        // Keep a sliver visible for tiny-but-nonzero shares.
        double fillWidth = Math.Max(Math.Min(width, height), width * value);
        Brush fill = Fill ?? HeatBrush(value);
        dc.DrawRoundedRectangle(fill, null, new Rect(0, 0, fillWidth, height), radius, radius);
    }

    private Brush HeatBrush(double value)
    {
        // Three distinct steps read more clearly than a blend: minor, notable, dominant.
        Color color = value < NotableShare ? LowColor : value < DominantShare ? MidColor : HighColor;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private const double NotableShare = 0.10;
    private const double DominantShare = 0.35;
}
