using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenPCManager.App;

/// <summary>
/// Fluent motion: decelerate easing and the 167/250 ms durations Windows uses.
/// Base values are always the final state, so turning motion off changes nothing else.
/// </summary>
public static class Motion
{
    private const int StaggerStepMs = 35;
    private const int MaxStaggerSteps = 8;

    public static bool Enabled { get; set; }

    public static KeySpline Decelerate { get; } = new(0, 0, 0, 1);

    /// <summary>Fade and rise when shown. Items in a list follow each other.</summary>
    public static readonly DependencyProperty EnterProperty = DependencyProperty.RegisterAttached(
        "Enter", typeof(bool), typeof(Motion), new PropertyMetadata(false, (d, _) => Hook((FrameworkElement)d, Enter)));

    /// <summary>Fade and grow when shown, for dialogs.</summary>
    public static readonly DependencyProperty PopProperty = DependencyProperty.RegisterAttached(
        "Pop", typeof(bool), typeof(Motion), new PropertyMetadata(false, (d, _) => Hook((FrameworkElement)d, Pop)));

    public static void SetEnter(DependencyObject element, bool value) => element.SetValue(EnterProperty, value);

    public static bool GetEnter(DependencyObject element) => (bool)element.GetValue(EnterProperty);

    public static void SetPop(DependencyObject element, bool value) => element.SetValue(PopProperty, value);

    public static bool GetPop(DependencyObject element) => (bool)element.GetValue(PopProperty);

    public static DoubleAnimationUsingKeyFrames Tween(double from, double to, int ms, int delayMs = 0) => new()
    {
        FillBehavior = FillBehavior.Stop,
        KeyFrames =
        {
            new DiscreteDoubleKeyFrame(from, TimeSpan.Zero),
            new LinearDoubleKeyFrame(from, TimeSpan.FromMilliseconds(delayMs)),
            new SplineDoubleKeyFrame(to, TimeSpan.FromMilliseconds(delayMs + ms), Decelerate),
        },
    };

    private static void Hook(FrameworkElement element, Action<FrameworkElement> play)
    {
        element.IsVisibleChanged += (_, e) =>
        {
            if (Enabled && (bool)e.NewValue)
            {
                play(element);
            }
        };
        element.Loaded += (_, _) =>
        {
            if (Enabled && element.IsVisible)
            {
                play(element);
            }
        };
    }

    private static void Enter(FrameworkElement element)
    {
        var delay = StaggerIndex(element) * StaggerStepMs;
        var move = new TranslateTransform();
        element.RenderTransform = move;
        element.BeginAnimation(UIElement.OpacityProperty, Tween(0, element.Opacity, 250, delay));
        move.BeginAnimation(TranslateTransform.YProperty, Tween(14, 0, 250, delay));
    }

    private static void Pop(FrameworkElement element)
    {
        var scale = new ScaleTransform();
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = scale;
        element.BeginAnimation(UIElement.OpacityProperty, Tween(0, 1, 167));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Tween(0.95, 1, 250));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Tween(0.95, 1, 250));
    }

    private static int StaggerIndex(FrameworkElement element)
    {
        if (VisualTreeHelper.GetParent(element) is not ContentPresenter container
            || ItemsControl.ItemsControlFromItemContainer(container) is not { } list)
        {
            return 0;
        }

        return Math.Clamp(list.ItemContainerGenerator.IndexFromContainer(container), 0, MaxStaggerSteps);
    }
}
