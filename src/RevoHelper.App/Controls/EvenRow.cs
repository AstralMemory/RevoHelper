using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RevoHelper.App.Controls;

/// <summary>
/// One row of equally wide children with the same gap between any two, each edge on a whole pixel. In a UniformGrid
/// the gaps come from margins, which every child rounds for itself: at 125 % one gap was two pixels wider than the next.
/// </summary>
public sealed class EvenRow : Panel
{
    private const double Gap = 4;

    private UIElement[] Shown => [.. InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed)];

    protected override Size MeasureOverride(Size available)
    {
        var children = Shown;
        if (children.Length == 0) return default;
        var gaps = Gap * (children.Length - 1);
        var share = new Size(Math.Max(0, (available.Width - gaps) / children.Length), available.Height);
        foreach (var child in children) child.Measure(share);
        return new(children.Max(child => child.DesiredSize.Width) * children.Length + gaps, children.Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var children = Shown;
        var pixels = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double Snap(double value) => Math.Round(value * pixels, MidpointRounding.AwayFromZero) / pixels;
        var gap = Snap(Gap);
        var step = (final.Width + gap) / Math.Max(1, children.Length);
        for (var index = 0; index < children.Length; index++)
        {
            // Each child ends one gap before the next begins, so what is left over from rounding goes into its width.
            var left = Snap(step * index);
            var right = index == children.Length - 1 ? final.Width : Snap(step * (index + 1)) - gap;
            children[index].Arrange(new Rect(left, 0, Math.Max(0, right - left), final.Height));
        }
        return final;
    }
}
