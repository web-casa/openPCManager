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
