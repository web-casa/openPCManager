using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenPCManager.App;

/// <summary>
/// Fluent motion: decelerate easing and the 167/250 ms durations Windows uses. The sky is the one
/// exception: weather and the sun move slowly, because they carry the state of the PC.
/// Base values are always the final state, so turning motion off changes nothing else.
/// </summary>
public static class Motion
{
    public const int Quick = 167;
    public const int Normal = 250;
    public const int Sky = 1100;

    private const int StaggerStepMs = 35;
    private const int MaxStaggerSteps = 8;

    public static bool Enabled { get; set; }

    public static KeySpline Decelerate { get; } = CreateDecelerate();

    private static KeySpline CreateDecelerate()
    {
        var spline = new KeySpline(0, 0, 0, 1);
        spline.Freeze();
        return spline;
    }

    /// <summary>Fade and rise when shown. Items in a list follow each other.</summary>
    public static readonly DependencyProperty EnterProperty = DependencyProperty.RegisterAttached(
        "Enter", typeof(bool), typeof(Motion), new PropertyMetadata(false, (d, _) => Hook((FrameworkElement)d, Enter)));

    /// <summary>Fade and grow when shown, for dialogs.</summary>
    public static readonly DependencyProperty PopProperty = DependencyProperty.RegisterAttached(
        "Pop", typeof(bool), typeof(Motion), new PropertyMetadata(false, (d, _) => Hook((FrameworkElement)d, Pop)));

    /// <summary>Fades an element to fully visible or fully clear, for hover and selection fills.</summary>
    public static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(bool), typeof(Motion), new PropertyMetadata(true, (d, e) =>
        {
            var element = (FrameworkElement)d;
            // While an animation runs, reading the property gives the animated value, so the
            // target has to be remembered rather than read back.
            var from = element.Opacity;
            double to = (bool)e.NewValue ? 1 : 0;
            element.Opacity = to;
            // The first value arrives with the template; only later changes are worth showing.
            if (element.IsLoaded)
            {
                Play(element, UIElement.OpacityProperty, from, to, Quick);
            }
        }));

    /// <summary>Gives slightly under the pointer while pressed.</summary>
    public static readonly DependencyProperty PressedProperty = DependencyProperty.RegisterAttached(
        "Pressed", typeof(bool), typeof(Motion), new PropertyMetadata(false, (d, e) =>
        {
            var element = (FrameworkElement)d;
            if (element.RenderTransform is not ScaleTransform { IsFrozen: false } scale)
            {
                element.RenderTransformOrigin = new Point(0.5, 0.5);
                element.RenderTransform = scale = new ScaleTransform();
            }

            var from = scale.ScaleX;
            var to = (bool)e.NewValue ? 0.975 : 1;
            scale.ScaleX = scale.ScaleY = to;
            Play(scale, ScaleTransform.ScaleXProperty, from, to, Quick);
            Play(scale, ScaleTransform.ScaleYProperty, from, to, Quick);
        }));

    public static void SetEnter(DependencyObject element, bool value) => element.SetValue(EnterProperty, value);

    public static bool GetEnter(DependencyObject element) => (bool)element.GetValue(EnterProperty);

    public static void SetPop(DependencyObject element, bool value) => element.SetValue(PopProperty, value);

    public static bool GetPop(DependencyObject element) => (bool)element.GetValue(PopProperty);

    public static void SetShown(DependencyObject element, bool value) => element.SetValue(ShownProperty, value);

    public static bool GetShown(DependencyObject element) => (bool)element.GetValue(ShownProperty);

    public static void SetPressed(DependencyObject element, bool value) => element.SetValue(PressedProperty, value);

    public static bool GetPressed(DependencyObject element) => (bool)element.GetValue(PressedProperty);

    /// <summary>Animates towards a base value that has already been set.</summary>
    public static void Play(IAnimatable target, DependencyProperty property, double from, double to, int ms, int delayMs = 0)
    {
        if (Enabled && from != to)
        {
            target.BeginAnimation(property, Tween(from, to, ms, delayMs));
        }
        else
        {
            target.BeginAnimation(property, null);
        }
    }

    public static DoubleAnimationUsingKeyFrames Tween(double from, double to, int ms, int delayMs = 0)
    {
        var animation = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop,
            KeyFrames =
            {
                new DiscreteDoubleKeyFrame(from, TimeSpan.Zero),
                new LinearDoubleKeyFrame(from, TimeSpan.FromMilliseconds(delayMs)),
                new SplineDoubleKeyFrame(to, TimeSpan.FromMilliseconds(delayMs + ms), Decelerate),
            },
        };
        animation.Freeze();
        return animation;
    }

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
        element.BeginAnimation(UIElement.OpacityProperty, Tween(0, (double)element.GetAnimationBaseValue(UIElement.OpacityProperty), Normal, delay));
        move.BeginAnimation(TranslateTransform.YProperty, Tween(14, 0, Normal, delay));
    }

    private static void Pop(FrameworkElement element)
    {
        var scale = new ScaleTransform();
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = scale;
        element.BeginAnimation(UIElement.OpacityProperty, Tween(0, 1, Quick));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Tween(0.95, 1, Normal));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Tween(0.95, 1, Normal));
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
