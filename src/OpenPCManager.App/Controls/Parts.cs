using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenPCManager.App.Controls;

/// <summary>Page title, one line of explanation, and the page's actions on the right (as Content).</summary>
public sealed class PageHeader : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(PageHeader), new PropertyMetadata(""));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(PageHeader), new PropertyMetadata(""));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }
}

/// <summary>The fill a button fades in under the pointer.</summary>
public static class Hover
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.RegisterAttached(
        "Fill", typeof(Brush), typeof(Hover), new PropertyMetadata(null));

    public static void SetFill(DependencyObject element, Brush? value) => element.SetValue(FillProperty, value);

    public static Brush? GetFill(DependencyObject element) => (Brush?)element.GetValue(FillProperty);
}

public enum Tone { Neutral, Brand, Good, Warn, Danger }

/// <summary>A small coloured label. The word carries the meaning; the colour only repeats it.</summary>
public sealed class Chip : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(Chip), new PropertyMetadata(""));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(Tone), typeof(Chip), new PropertyMetadata(Tone.Neutral));

    public Chip() => Focusable = false;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public Tone Tone
    {
        get => (Tone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }
}

/// <summary>A whole number that counts up when it appears.</summary>
public sealed class CountText : TextBlock
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(int), typeof(CountText), new PropertyMetadata(0, (d, _) => ((CountText)d).Write()));

    private static readonly DependencyProperty ShareProperty = DependencyProperty.Register(
        "Share", typeof(double), typeof(CountText), new PropertyMetadata(1.0, (d, _) => ((CountText)d).Write()));

    public CountText()
    {
        // A value of 0 equals the default, so no change ever writes it.
        Write();
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
            {
                Motion.Play(this, ShareProperty, 0, 1, Motion.Sky);
            }
        };
    }

    public int Value
    {
        get => (int)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    private void Write() => Text = Math.Round(Value * (double)GetValue(ShareProperty)).ToString("0");
}

/// <summary>A bar whose filled part grows from the left when it appears.</summary>
public sealed class ShareBar : FrameworkElement
{
    private static readonly DependencyProperty DrawnProperty = DependencyProperty.Register(
        "Drawn", typeof(double), typeof(ShareBar),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShareProperty = DependencyProperty.Register(
        nameof(Share), typeof(double), typeof(ShareBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) =>
            Motion.Play((ShareBar)d, DrawnProperty, (double)e.OldValue / Math.Max((double)e.NewValue, 1e-6), 1, Motion.Normal)));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(ShareBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public ShareBar()
    {
        Height = 6;
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
            {
                Motion.Play(this, DrawnProperty, 0, 1, Motion.Normal);
            }
        };
    }

    /// <summary>0 to 1.</summary>
    public double Share
    {
        get => (double)GetValue(ShareProperty);
        set => SetValue(ShareProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var r = ActualHeight / 2;
        dc.DrawRoundedRectangle((Brush)FindResource("FreeBrush"), null, new Rect(RenderSize), r, r);
        var width = ActualWidth * Math.Clamp(Share * (double)GetValue(DrawnProperty), 0, 1);
        if (width > 0)
        {
            dc.DrawRoundedRectangle(Fill ?? (Brush)FindResource("CleanBrush"), null, new Rect(0, 0, Math.Max(width, ActualHeight), ActualHeight), r, r);
        }
    }
}

/// <summary>A compact 2- or 3-segment proportional bar clipped inside a rounded track.</summary>
public sealed class SegmentedBar : FrameworkElement
{
    public static readonly DependencyProperty Part1Property = DependencyProperty.Register(
        nameof(Part1), typeof(double), typeof(SegmentedBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty Part2Property = DependencyProperty.Register(
        nameof(Part2), typeof(double), typeof(SegmentedBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty Part3Property = DependencyProperty.Register(
        nameof(Part3), typeof(double), typeof(SegmentedBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty Fill1Property = DependencyProperty.Register(
        nameof(Fill1), typeof(Brush), typeof(SegmentedBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty Fill2Property = DependencyProperty.Register(
        nameof(Fill2), typeof(Brush), typeof(SegmentedBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty Fill3Property = DependencyProperty.Register(
        nameof(Fill3), typeof(Brush), typeof(SegmentedBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public SegmentedBar() => Height = 8;

    public double Part1 { get => (double)GetValue(Part1Property); set => SetValue(Part1Property, value); }
    public double Part2 { get => (double)GetValue(Part2Property); set => SetValue(Part2Property, value); }
    public double Part3 { get => (double)GetValue(Part3Property); set => SetValue(Part3Property, value); }
    public Brush? Fill1 { get => (Brush?)GetValue(Fill1Property); set => SetValue(Fill1Property, value); }
    public Brush? Fill2 { get => (Brush?)GetValue(Fill2Property); set => SetValue(Fill2Property, value); }
    public Brush? Fill3 { get => (Brush?)GetValue(Fill3Property); set => SetValue(Fill3Property, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var r = ActualHeight / 2;
        var clip = new RectangleGeometry(new Rect(RenderSize), r, r);
        clip.Freeze();
        dc.PushClip(clip);
        dc.DrawRectangle((Brush)FindResource("FreeBrush"), null, new Rect(RenderSize));

        var x = 0.0;
        DrawSegment(dc, ref x, Part1, Fill1 ?? (Brush)FindResource("CleanBrush"));
        DrawSegment(dc, ref x, Part2, Fill2 ?? (Brush)FindResource("ReviewBrush"));
        DrawSegment(dc, ref x, Part3, Fill3 ?? (Brush)FindResource("GoodBrush"));
        dc.Pop();
    }

    private void DrawSegment(DrawingContext dc, ref double x, double share, Brush brush)
    {
        var clamped = double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0;
        var w = Math.Min(ActualWidth - x, ActualWidth * clamped);
        if (w <= 0.2)
        {
            return;
        }

        dc.DrawRectangle(brush, null, new Rect(x, 0, w, ActualHeight));
        x += w;
    }
}
