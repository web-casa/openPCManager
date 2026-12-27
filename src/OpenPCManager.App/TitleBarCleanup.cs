using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Wpf.Ui.Controls;

namespace OpenPCManager.App;

/// <summary>
/// Raises <see cref="FrameworkElement.UnloadedEvent"/> on any <see cref="TitleBar"/> in a detached
/// subtree so WPF-UI unsubscribes from static <c>ApplicationThemeManager.Changed</c> and
/// <c>SystemParameters.StaticPropertyChanged</c> events even if the element never loaded.
/// </summary>
internal static class TitleBarCleanup
{
    public static void DetachUnloaded(DependencyObject? root)
    {
        if (root is null)
        {
            return;
        }

        var visited = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<DependencyObject>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            if (current is TitleBar titleBar)
            {
                titleBar.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent, titleBar));
            }

            if (current is Visual or Visual3D)
            {
                var visualCount = VisualTreeHelper.GetChildrenCount(current);
                for (var i = 0; i < visualCount; i++)
                {
                    if (VisualTreeHelper.GetChild(current, i) is { } visualChild)
                    {
                        stack.Push(visualChild);
                    }
                }
            }

            foreach (var logicalChild in LogicalTreeHelper.GetChildren(current))
            {
                if (logicalChild is DependencyObject depChild)
                {
                    stack.Push(depChild);
                }
            }
        }
    }
}
