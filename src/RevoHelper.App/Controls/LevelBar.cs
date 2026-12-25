using System.Windows;
using System.Windows.Media;
using RevoHelper.App.Presentation;

namespace RevoHelper.App.Controls;

/// <summary>
/// A thin bar for a percentage or a temperature, filled from the left on a 0 to 100 scale. A reading that is not a
/// number draws nothing at all: an empty bar would read as zero.
/// </summary>
public sealed class LevelBar : FrameworkElement
{
    public static readonly DependencyProperty ReadingProperty = DependencyProperty.Register(
        nameof(Reading), typeof(string), typeof(LevelBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(LevelBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(LevelBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public string? Reading { get => (string?)GetValue(ReadingProperty); set => SetValue(ReadingProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    protected override void OnRender(DrawingContext drawing)
    {
        if (ReadingText.Number(Reading) is not { } level) return;
        var radius = ActualHeight / 2;
        drawing.DrawRoundedRectangle(Track, null, new Rect(RenderSize), radius, radius);
        var share = Math.Clamp(level, 0, 100) / 100;
        // Never narrower than it is high, so a small level still shows as a round dot.
        if (share > 0) drawing.DrawRoundedRectangle(Fill, null, new Rect(0, 0, Math.Max(ActualHeight, ActualWidth * share), ActualHeight), radius, radius);
    }
}
