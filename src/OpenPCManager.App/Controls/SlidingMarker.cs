using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenPCManager.App.ViewModels;
using Page = OpenPCManager.App.ViewModels.Page;

namespace OpenPCManager.App.Controls;

/// <summary>
/// One marker shared by all navigation items: it travels to the selected item instead of blinking out
/// and in. Place it in the same grid as the items, before them, and point Items at their container.
/// </summary>
public sealed class SlidingMarker : Border
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items), typeof(FrameworkElement), typeof(SlidingMarker), new PropertyMetadata(null));

    /// <summary>Bind to the current page; every change moves the marker.</summary>
    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page), typeof(Page), typeof(SlidingMarker),
        new PropertyMetadata(Page.Home, (d, _) => ((SlidingMarker)d).Schedule(animate: true)));

    private readonly TranslateTransform _move = new();
    private Rect? _at;

    public SlidingMarker()
    {
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        RenderTransform = _move;
        Loaded += (_, _) =>
        {
            if (Items is not null)
            {
                Items.SizeChanged -= OnItemsSizeChanged;
                Items.SizeChanged += OnItemsSizeChanged;
            }

            Schedule(animate: false);
        };
        Unloaded += (_, _) =>
        {
            if (Items is not null)
            {
                Items.SizeChanged -= OnItemsSizeChanged;
            }
        };
    }

    private void OnItemsSizeChanged(object sender, SizeChangedEventArgs e) => Schedule(animate: false);

    public FrameworkElement Items
    {
        get => (FrameworkElement)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public Page Page
    {
        get => (Page)GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    private void Schedule(bool animate) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Place(animate));

    private void Place(bool animate)
    {
        if (Items is null || Parent is not UIElement parent || Selected(Items) is not { ActualWidth: > 0 } button)
        {
            Opacity = 0;
            _at = null;
            return;
        }

        var to = button.TransformToAncestor(parent).TransformBounds(new Rect(button.RenderSize));
        Opacity = 1;
        (Width, Height, _move.X, _move.Y) = (to.Width, to.Height, to.X, to.Y);
        if (animate && _at is { } from)
        {
            Motion.Play(_move, TranslateTransform.XProperty, from.X, to.X, Motion.Normal);
            Motion.Play(_move, TranslateTransform.YProperty, from.Y, to.Y, Motion.Normal);
            Motion.Play(this, WidthProperty, from.Width, to.Width, Motion.Normal);
        }

        _at = to;
    }

    private static Button? Selected(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button { DataContext: NavItem { IsSelected: true } } found)
            {
                return found;
            }

            if (Selected(child) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }
}
