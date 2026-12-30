using System.Windows;
using System.Windows.Media;
using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.App.Controls;

/// <summary>
/// The latest loads of one processor as a small graph, the newest at the right edge. Each reading moves it by a whole
/// number of screen pixels, so what is already drawn keeps its exact shape and nothing is animated in between.
/// </summary>
public sealed class LoadGraph : FrameworkElement
{
    private const double Step = 1.6;
    private const double LineWidth = 1.2;

    public static readonly DependencyProperty TraceProperty = Drawn<LoadTrace?>(nameof(Trace), null);
    /// <summary>Changes with every reading, which draws the graph again.</summary>
    public static readonly DependencyProperty TickProperty = Drawn(nameof(Tick), 0);
    public static readonly DependencyProperty StrokeProperty = Drawn<Brush?>(nameof(Stroke), null);

    // Made once for each color.
    private (Brush Stroke, Pen Line, Brush Area)? look;

    public LoadGraph() => ClipToBounds = true;

    public LoadTrace? Trace { get => (LoadTrace?)GetValue(TraceProperty); set => SetValue(TraceProperty, value); }
    public int Tick { get => (int)GetValue(TickProperty); set => SetValue(TickProperty, value); }
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    private static DependencyProperty Drawn<T>(string name, T value) => DependencyProperty.Register(
        name, typeof(T), typeof(LoadGraph), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override void OnRender(DrawingContext drawing)
    {
        if (Trace is not { Count: > 0 } trace || Stroke is not { } stroke || ActualWidth <= 0 || ActualHeight <= LineWidth) return;
        if (look?.Stroke != stroke) look = Look(stroke);
        var pixels = PixelsPerUnit();
        var step = Math.Max(1, Math.Round(Step * pixels)) / pixels;
        var height = ActualHeight - LineWidth;
        Point At(int back) => new(ActualWidth - back * step, LineWidth / 2 + height * (1 - trace[back] / 100));

        var last = Math.Min(trace.Count, (int)(ActualWidth / step) + 2) - 1;
        var area = new StreamGeometry();
        using (var context = area.Open())
        {
            context.BeginFigure(new(ActualWidth, ActualHeight), isFilled: true, isClosed: true);
            for (var back = 0; back <= last; back++) context.LineTo(At(back), isStroked: false, isSmoothJoin: false);
            context.LineTo(new(ActualWidth - last * step, ActualHeight), isStroked: false, isSmoothJoin: false);
        }
        area.Freeze();
        drawing.DrawGeometry(look.Value.Area, null, area);
        // Piece by piece this takes little more than half the time of one long line, and looks the same.
        for (var back = 1; back <= last; back++) drawing.DrawLine(look.Value.Line, At(back - 1), At(back));
    }

    private static (Brush, Pen, Brush) Look(Brush stroke)
    {
        var line = new Pen(stroke, LineWidth);
        line.Freeze();
        var area = stroke.Clone();
        area.Opacity = 0.16;
        area.Freeze();
        return (stroke, line, area);
    }

    // The window can be scaled by the user on top of the screen's own scale.
    private double PixelsPerUnit()
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (PresentationSource.FromVisual(this)?.RootVisual is { } root && IsDescendantOf(root))
            scale *= TransformToAncestor(root).TransformBounds(new(0, 0, 1, 1)).Width;
        return scale > 0 && double.IsFinite(scale) ? scale : 1;
    }
}
