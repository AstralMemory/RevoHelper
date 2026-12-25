using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Monitoring;

/// <summary>
/// What the monitor window will look like, at the top of its settings page: the same text drawn by the same code, with
/// sample numbers so every reading shows, on a backdrop that lets the background opacity be judged. It is scaled down
/// to fit. A long one-line bar would shrink past reading, so it is cut into two parts, and the caption says so. A
/// column stands at the left of a taller box, as it would beside a game.
/// </summary>
public sealed class MonitorPreview : Border
{
    private const double LargestScale = 0.85;
    private const double CutBelowScale = 0.6;
    private const double WideHeight = 84;
    private const double ColumnHeight = 184;
    private static readonly Thickness WideMargin = new(16, 10, 16, 26);
    private static readonly Thickness ColumnMargin = new(16, 8, 16, 8);
    private static readonly MonitorReadings Sample = new(
        new HardwareTelemetrySnapshot(DateTimeOffset.UnixEpoch,
        [
            new DeviceTelemetry(DeviceKind.Cpu, "CPU", 34, 63, 45, 3292, 3292, 1995),
            new DeviceTelemetry(DeviceKind.DiscreteGpu, "GPU", 24, 57, 73, 1957)
        ]),
        100, 96, new MemoryReading(68_182_605_824UL, 37_795_712_205UL));
    private static readonly MonitorItem[] FirstPart =
    [
        MonitorItem.Fps, MonitorItem.OnePercentLow,
        MonitorItem.CpuTemperature, MonitorItem.CpuUsage, MonitorItem.CpuPower, MonitorItem.CpuFrequency
    ];

    private readonly (Border Surface, MonitorGridRenderer Renderer)[] strips;
    private readonly StackPanel sample;
    private readonly TextBlock caption;
    private PerformanceMonitorPanelViewModel? panel;
    private bool refreshQueued;

    public MonitorPreview()
    {
        CornerRadius = new CornerRadius(12);
        Background = new LinearGradientBrush
        {
            StartPoint = new(0, 0),
            EndPoint = new(1, 1),
            GradientStops = { new(Color.FromRgb(0x35, 0x50, 0x7A), 0), new(Color.FromRgb(0x6A, 0x5F, 0x86), 0.55), new(Color.FromRgb(0xB5, 0x74, 0x5C), 1) }
        };
        strips = [Strip(), Strip()];
        strips[1].Surface.Margin = new Thickness(0, 6, 0, 0);
        sample = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var (surface, _) in strips) sample.Children.Add(surface);
        caption = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(16, 0, 16, 7)
        };
        caption.SetResourceReference(TextBlock.FontSizeProperty, "TypeMini");
        Height = WideHeight;
        Child = new Grid { Children = { sample, caption } };
        DataContextChanged += (_, change) =>
        {
            if (panel is not null) panel.PropertyChanged -= Panel_PropertyChanged;
            panel = change.NewValue as PerformanceMonitorPanelViewModel;
            if (panel is not null) panel.PropertyChanged += Panel_PropertyChanged;
            Refresh();
        };
        SizeChanged += (_, _) => Refresh();
    }

    private static (Border, MonitorGridRenderer) Strip()
    {
        var renderer = new MonitorGridRenderer();
        return (new Border { Padding = PerformanceMonitorWindow.SurfacePadding, HorizontalAlignment = HorizontalAlignment.Left, Child = renderer.Grid }, renderer);
    }

    // One change of the settings raises many properties; the preview is drawn once for all of them.
    private void Panel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (refreshQueued || e.PropertyName is nameof(PerformanceMonitorPanelViewModel.StatusText) && !IsVisible) return;
        refreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Refresh));
    }

    private void Refresh()
    {
        refreshQueued = false;
        if (panel is null) return;
        var preferences = panel.Preferences;
        var items = preferences.Items;
        var column = preferences.Layout == MonitorLayout.Vertical;
        Height = column ? ColumnHeight : WideHeight;
        sample.HorizontalAlignment = column ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        sample.Margin = column ? ColumnMargin : WideMargin;
        caption.HorizontalAlignment = column ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        var room = new Size(Math.Max(0, ActualWidth - sample.Margin.Left - sample.Margin.Right),
            Height - sample.Margin.Top - sample.Margin.Bottom);

        Show(0, preferences, items);
        var first = items.Where(FirstPart.Contains).ToHashSet();
        var second = items.Except(first).ToHashSet();
        // Only a bar that has something in both halves can be cut.
        var cut = preferences.Layout == MonitorLayout.Horizontal && room.Width > 0 && first.Count > 0 && second.Count > 0 &&
            SizeOf(strips[0].Surface).Width * CutBelowScale > room.Width;
        if (cut)
        {
            Show(0, preferences, first);
            Show(1, preferences, second);
        }
        strips[1].Surface.Visibility = cut ? Visibility.Visible : Visibility.Collapsed;

        // The box limits the longer arrangements, whatever the text size. A small step for each size keeps the choice visible.
        sample.LayoutTransform = Transform.Identity;
        var natural = SizeOf(sample);
        var fit = Math.Min(room.Width / natural.Width, room.Height / natural.Height);
        var step = 1 - 0.03 * (PerformanceMonitorSettings.LargestSizePreset - preferences.SizePreset);
        var scale = Math.Min(LargestScale, fit * step);
        if (scale > 0) sample.LayoutTransform = new ScaleTransform(scale, scale);
        caption.Text = UiLanguageService.T(cut
            ? "示例数值 · 横排实际是一行，这里分成两段看"
            : "示例数值 · 改下面的设置会马上变");
    }

    private void Show(int index, PerformanceMonitorSettings preferences, IReadOnlySet<MonitorItem> items)
    {
        var (surface, renderer) = strips[index];
        var size = PerformanceMonitorWindow.FontSizeOf(preferences);
        if (System.Windows.Documents.TextElement.GetFontSize(surface) != size) renderer.Reset();
        System.Windows.Documents.TextElement.SetFontSize(surface, size);
        System.Windows.Documents.TextElement.SetFontFamily(surface, new FontFamily("Microsoft YaHei"));
        System.Windows.Documents.TextElement.SetFontWeight(surface, FontWeights.Bold);
        surface.Background = PerformanceMonitorWindow.BackgroundOf(preferences);
        renderer.Show(MonitorLineFormatter.Build(Sample, items, preferences.Layout), size);
    }

    /// <summary>What an element asks for with room to spare, without its margin.</summary>
    private static Size SizeOf(FrameworkElement element)
    {
        element.InvalidateMeasure();
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new(element.DesiredSize.Width - element.Margin.Left - element.Margin.Right,
            element.DesiredSize.Height - element.Margin.Top - element.Margin.Bottom);
    }
}
