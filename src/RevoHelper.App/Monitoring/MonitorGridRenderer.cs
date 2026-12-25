using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using RevoHelper.App.Presentation;

namespace RevoHelper.App.Monitoring;

/// <summary>Draws a <see cref="MonitorView"/> into a grid. The monitor window and the preview on its settings page
/// share it, so the preview cannot drift from what the window shows.</summary>
internal sealed class MonitorGridRenderer
{
    private readonly List<Run[]> cellRuns = [];
    private readonly Dictionary<string, Brush> brushes = new(StringComparer.Ordinal);
    private string renderedStructure = "";
    private string rendered = "";

    // One shadow for all the text, drawn once, instead of one effect per piece of text.
    public Grid Grid { get; } = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 1, ShadowDepth = 1, Opacity = 0.8 }
    };

    /// <summary>The gaps between columns follow the font size, so a new size lays the cells out again.</summary>
    public void Reset() => renderedStructure = "";

    /// <summary>Lays the cells out only when the layout, the chosen readings or the font size changed; otherwise just
    /// the text that changed is replaced.</summary>
    public void Show(MonitorView value, double fontSize)
    {
        var cells = value.IsEmpty
            ? [new MonitorCell(0, 0, [new(UiLanguageService.Current.Code == "en-US" ? "No readings selected" : "未选择显示内容", "#C8C8C8")])]
            : value.Cells;
        var structure = string.Join(";", cells.Select(cell =>
            $"{cell.Row},{cell.Column},{cell.Gap},{cell.Runs.Count}"));
        if (structure != renderedStructure)
        {
            Arrange(cells, fontSize);
            renderedStructure = structure;
            rendered = "";
        }
        var signature = string.Concat(cells.SelectMany(cell => cell.Runs).Select(run => run.Color + run.Text));
        if (signature == rendered) return;
        rendered = signature;
        for (var index = 0; index < cells.Count; index++)
        {
            var runs = cellRuns[index];
            for (var part = 0; part < runs.Length; part++)
            {
                var reading = cells[index].Runs[part];
                if (runs[part].Text != reading.Text) runs[part].Text = reading.Text;
                var brush = Brush(reading.Color);
                if (!ReferenceEquals(runs[part].Foreground, brush)) runs[part].Foreground = brush;
            }
        }
        if (value.Layout != Settings.MonitorLayout.Horizontal) HoldColumnWidths(cells);
    }

    /// <summary>In the column layouts the columns and the whole panel only ever widen. Otherwise a value that gets
    /// shorter, as "100 %" becoming "9 %", would move every column to its right, or a centered panel, at each refresh.
    /// The widths start over when the layout, the readings or the font size change. The one-line bar keeps following
    /// its text, as before.</summary>
    private void HoldColumnWidths(IReadOnlyList<MonitorCell> cells)
    {
        var unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);
        for (var index = 0; index < cells.Count; index++)
        {
            var text = (TextBlock)Grid.Children[index];
            text.Measure(unbounded);
            var column = Grid.ColumnDefinitions[cells[index].Column];
            if (text.DesiredSize.Width > column.MinWidth) column.MinWidth = text.DesiredSize.Width;
        }
        Grid.Measure(unbounded);
        if (Grid.DesiredSize.Width > Grid.MinWidth) Grid.MinWidth = Grid.DesiredSize.Width;
    }

    private void Arrange(IReadOnlyList<MonitorCell> cells, double fontSize)
    {
        Grid.Children.Clear();
        Grid.ColumnDefinitions.Clear();
        Grid.RowDefinitions.Clear();
        Grid.MinWidth = 0;
        cellRuns.Clear();
        var columns = cells.Max(cell => cell.Column) + 1;
        var rows = cells.Max(cell => cell.Row) + 1;
        for (var column = 0; column < columns; column++) Grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        for (var row = 0; row < rows; row++) Grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        foreach (var cell in cells)
        {
            var text = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = cell.Gap switch
                {
                    MonitorGap.Value => new Thickness(fontSize * 0.9, 0, 0, 0),
                    MonitorGap.Block => new Thickness(fontSize * 2.2, 0, 0, 0),
                    MonitorGap.Group => new Thickness(0, fontSize * 0.5, 0, 0),
                    _ => default
                }
            };
            var runs = cell.Runs.Select(_ => new Run()).ToArray();
            text.Inlines.AddRange(runs);
            Grid.SetRow(text, cell.Row);
            Grid.SetColumn(text, cell.Column);
            Grid.Children.Add(text);
            cellRuns.Add(runs);
        }
    }

    private Brush Brush(string color)
    {
        if (brushes.TryGetValue(color, out var brush)) return brush;
        brush = (Brush)new BrushConverter().ConvertFromString(color)!;
        if (brush.CanFreeze) brush.Freeze();
        brushes.Add(color, brush);
        return brush;
    }
}
