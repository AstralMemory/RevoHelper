using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Documents;
using System.Windows.Media;

namespace RevoHelper.App.Controls;

/// <summary>
/// The battery's level as a bar with the percentage on it, and a mark at the charge limit while one is set. An
/// unknown level leaves the bar empty and without a number. A screen reader reads AutomationProperties.Name.
/// </summary>
public sealed class BatteryBar : FrameworkElement
{
    private const double Corner = 6;
    private const double TextInset = 10;
    private const double MarkOverhang = 3;

    public static readonly DependencyProperty LevelProperty = Drawn<double>(nameof(Level));
    public static readonly DependencyProperty IsKnownProperty = Drawn<bool>(nameof(IsKnown));
    public static readonly DependencyProperty LimitProperty = Drawn<int>(nameof(Limit));
    public static readonly DependencyProperty ShowsLimitProperty = Drawn<bool>(nameof(ShowsLimit));
    public static readonly DependencyProperty FillProperty = Drawn<Brush>(nameof(Fill));
    public static readonly DependencyProperty TrackProperty = Drawn<Brush>(nameof(Track));
    public static readonly DependencyProperty MarkProperty = Drawn<Brush>(nameof(Mark));
    public static readonly DependencyProperty InkOnFillProperty = Drawn<Brush>(nameof(InkOnFill));
    public static readonly DependencyProperty InkOnTrackProperty = Drawn<Brush>(nameof(InkOnTrack));

    /// <summary>0 to 1.</summary>
    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public bool IsKnown { get => (bool)GetValue(IsKnownProperty); set => SetValue(IsKnownProperty, value); }
    /// <summary>A percentage; 100 means no limit and draws no mark.</summary>
    public int Limit { get => (int)GetValue(LimitProperty); set => SetValue(LimitProperty, value); }
    public bool ShowsLimit { get => (bool)GetValue(ShowsLimitProperty); set => SetValue(ShowsLimitProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush? Mark { get => (Brush?)GetValue(MarkProperty); set => SetValue(MarkProperty, value); }
    public Brush? InkOnFill { get => (Brush?)GetValue(InkOnFillProperty); set => SetValue(InkOnFillProperty, value); }
    public Brush? InkOnTrack { get => (Brush?)GetValue(InkOnTrackProperty); set => SetValue(InkOnTrackProperty, value); }

    private static DependencyProperty Drawn<T>(string name) => DependencyProperty.Register(
        name, typeof(T), typeof(BatteryBar),
        new FrameworkPropertyMetadata(default(T), FrameworkPropertyMetadataOptions.AffectsRender));

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    protected override void OnRender(DrawingContext drawing)
    {
        var bar = new Rect(RenderSize);
        drawing.DrawRoundedRectangle(Track, null, bar, Corner, Corner);
        if (IsKnown)
        {
            var level = Math.Clamp(Level, 0, 1);
            var filled = ActualWidth * level;
            // Cut from the full shape, so a low level keeps the bar's own round end.
            drawing.PushClip(new RectangleGeometry(new Rect(0, 0, filled, ActualHeight)));
            drawing.DrawRoundedRectangle(Fill, null, bar, Corner, Corner);
            drawing.Pop();

            var text = Write($"{level * 100:0}%", InkOnFill);
            var fitsInFill = filled >= TextInset + text.Width + 4;
            if (!fitsInFill) text.SetForegroundBrush(InkOnTrack);
            drawing.DrawText(text, new Point(fitsInFill ? TextInset : filled + TextInset, (ActualHeight - text.Height) / 2));
        }

        if (!ShowsLimit || Limit is <= 0 or >= 100) return;
        var place = ActualWidth * Limit / 100 - 1;
        drawing.PushGuidelineSet(new GuidelineSet([place, place + 2], []));
        drawing.DrawRectangle(Mark, null, new Rect(place, -MarkOverhang, 2, ActualHeight + MarkOverhang * 2));
        drawing.Pop();
    }

    private FormattedText Write(string text, Brush? ink) => new(
        text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
        11, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
