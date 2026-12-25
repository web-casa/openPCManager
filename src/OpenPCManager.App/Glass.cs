using System.Windows;
using System.Windows.Media.Effects;

namespace OpenPCManager.App;

/// <summary>Frosted glass: blurs what is behind a floating panel. WPF has no in-app acrylic of its own.</summary>
public static class Glass
{
    private const double Radius = 18;

    public static bool Enabled { get; set; }

    public static void Frost(IEnumerable<UIElement> behind, bool on)
    {
        foreach (var element in behind)
        {
            if (!on || !Enabled)
            {
                element.Effect = null;
            }
            else if (element.Effect is null)
            {
                var blur = new BlurEffect { Radius = Radius, RenderingBias = RenderingBias.Performance };
                element.Effect = blur;
                if (Motion.Enabled)
                {
                    blur.BeginAnimation(BlurEffect.RadiusProperty, Motion.Tween(0, Radius, 167));
                }
            }
        }
    }
}
