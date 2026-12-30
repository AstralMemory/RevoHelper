using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RevoHelper.App.Controls;

/// <summary>
/// Equal cells for a processor's cores, filling the space whatever their number: 8 make two rows of four, 16 four rows
/// of four, 24 four rows of six and 32 four rows of eight. The gaps are alike, each edge on a whole pixel.
/// </summary>
public sealed class CoreGridPanel : Panel
{
    private const double Gap = 4;

    public static (int Columns, int Rows) Shape(int cells)
    {
        var columns = cells switch { <= 4 => Math.Max(1, cells), <= 12 => 4, <= 32 => (cells + 3) / 4, _ => 8 };
        return (columns, Math.Max(1, (cells + columns - 1) / columns));
    }

    protected override Size MeasureOverride(Size available)
    {
        var (columns, rows) = Shape(InternalChildren.Count);
        var cell = new Size(Share(available.Width, columns), Share(available.Height, rows));
        var needed = new Size();
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(cell);
            needed = new(Math.Max(needed.Width, child.DesiredSize.Width), Math.Max(needed.Height, child.DesiredSize.Height));
        }
        return new(needed.Width * columns + Gap * (columns - 1), needed.Height * rows + Gap * (rows - 1));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (columns, rows) = Shape(InternalChildren.Count);
        var dpi = VisualTreeHelper.GetDpi(this);
        for (var index = 0; index < InternalChildren.Count; index++)
        {
            var (left, width) = Place(final.Width, columns, index % columns, dpi.DpiScaleX);
            var (top, height) = Place(final.Height, rows, index / columns, dpi.DpiScaleY);
            InternalChildren[index].Arrange(new(left, top, width, height));
        }
        return final;
    }

    private static double Share(double length, int parts) =>
        double.IsInfinity(length) ? length : Math.Max(0, (length - Gap * (parts - 1)) / parts);

    // Each cell ends one gap before the next begins, so what is left over from rounding goes into its size.
    private static (double Start, double Length) Place(double length, int parts, int index, double pixels)
    {
        double Snap(double value) => Math.Round(value * pixels, MidpointRounding.AwayFromZero) / pixels;
        var gap = Snap(Gap);
        var step = (length + gap) / parts;
        var start = Snap(step * index);
        var end = index == parts - 1 ? length : Snap(step * (index + 1)) - gap;
        return (start, Math.Max(0, end - start));
    }
}
