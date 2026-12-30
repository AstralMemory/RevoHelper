using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RevoHelper.App.Controls;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;

namespace RevoHelper.App.Tests.Presentation;

public sealed class AppThemeTests
{
    [Theory]
    [InlineData(null, AppTheme.Light)]
    [InlineData("", AppTheme.Light)]
    [InlineData("system", AppTheme.Light)]
    [InlineData("LIGHT", AppTheme.Light)]
    [InlineData("DaRk", AppTheme.Dark)]
    public void ThemeCode_UsesKnownLightOrDarkValue(string? value, string expected) =>
        Assert.Equal(expected, AppTheme.Normalize(value));

    [Fact]
    public void PaletteSwitch_ChangesEveryColorOfTheWindowAndIsReversible()
    {
        RunOnSta(() =>
        {
            var resources = new ResourceDictionary();
            AppTheme.Apply(resources, AppTheme.Light);
            var light = resources.Keys.OfType<string>().ToDictionary(key => key, key => ReadColor(resources, key));
            Assert.Equal(Colors.White, light["SurfaceBrush"]);

            AppTheme.Apply(resources, AppTheme.Dark);
            // Nothing keeps its light color on the dark window, tinted areas included.
            Assert.All(light, pair => Assert.NotEqual(pair.Value, ReadColor(resources, pair.Key)));
            Assert.Same(resources["TextBrush"], resources[SystemColors.WindowTextBrushKey]);

            AppTheme.Apply(resources, AppTheme.Light);
            Assert.All(light, pair => Assert.Equal(pair.Value, ReadColor(resources, pair.Key)));
        });
    }

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Colors_AreReadableInBothThemes(string theme)
    {
        RunOnSta(() =>
        {
            var resources = new ResourceDictionary();
            AppTheme.Apply(resources, theme);
            void Differs(string first, string second, double least) =>
                Assert.True(Contrast(ReadColor(resources, first), ReadColor(resources, second)) >= least,
                    $"{first} on {second} in the {theme} theme: {Contrast(ReadColor(resources, first), ReadColor(resources, second)):0.00}");

            foreach (var area in new[] { "SurfaceBrush", "OfficeCardBrush", "BalancedCardBrush", "TurboCardBrush", "CustomCardBrush", "TipBrush" })
                Differs("TextBrush", area, 7);
            foreach (var kind in new[] { "Accent", "Note", "Good", "Danger" })
                Differs($"{kind}TextBrush", kind == "Accent" ? "AccentSoftBrush" : $"{kind}SurfaceBrush", 4.5);
            Differs("ChargeLevelTextBrush", "ChargeLevelBrush", 4.5);
            // The switch matches the mode mark. Fills that also carry text must be legible at small sizes.
            foreach (var mode in new[] { "Office", "Balanced", "Turbo", "Custom" })
            {
                AppTheme.ApplyAccent(resources, theme, mode.ToLowerInvariant());
                Assert.Equal(ReadColor(resources, $"{mode}LineBrush"), ReadColor(resources, "SettingsAccentBrush"));
                Differs("SettingsAccentBrush", "SurfaceBrush", 3);
                Differs("OnAccentBrush", "SettingsAccentBrush", 3);
                Differs("AccentBrush", "AccentSoftBrush", 3);
                Differs("OnAccentBrush", "AccentBrush", 4.5);
                Differs("OnAccentBrush", "AccentHoverBrush", 4.5);
                Differs("AccentTextBrush", "AccentSoftBrush", 4.5);
                Differs("AccentTextBrush", "SegmentSelectedBrush", 4.5);
                Differs("DeviceOnGlyphBrush", "DeviceOnTileBrush", 4.5);
            }
            if (theme == AppTheme.Dark)
            {
                Differs("MutedBrush", "RaisedBrush", 4.5);
                Differs("ChartAxisBrush", "ChartSurfaceBrush", 4.5);
            }
        });
    }

    // Snapshot 9 of V1.0.8: the user asked for mode subtitles lighter than other notes.
    [Fact]
    public void ModeSubtitles_KeepTheLighterGreyTheUserAskedFor()
    {
        RunOnSta(() =>
        {
            var resources = new ResourceDictionary();
            AppTheme.Apply(resources, AppTheme.Light);
            Assert.Equal(Color.FromRgb(0x85, 0x92, 0xA5), ReadColor(resources, "ProfileDescriptionBrush"));
            AppTheme.Apply(resources, AppTheme.Dark);
            Assert.Equal(Color.FromRgb(0xA3, 0xB2, 0xC8), ReadColor(resources, "ProfileDescriptionBrush"));
        });
    }

    // The current mode has an outline in its own color and a check on a disc of that color: the outline must stand out
    // against the window, and the check against its disc.
    [Fact]
    public void CurrentModeCard_OutlineAndCheckStandOutInBothThemes()
    {
        RunOnSta(() =>
        {
            var resources = new ResourceDictionary();
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                AppTheme.Apply(resources, theme);
                foreach (var mode in new[] { "Office", "Balanced", "Turbo", "Custom" })
                {
                    var line = ReadColor(resources, $"{mode}LineBrush");
                    Assert.True(Contrast(line, ReadColor(resources, "SurfaceBrush")) >= 3, $"{mode} outline, {theme}");
                    Assert.True(Contrast(ReadColor(resources, "OnAccentBrush"), line) >= 3, $"{mode} check, {theme}");
                }
            }
        });
    }

    [Fact]
    public void ColorOf_GivesTheSameColorsForBindings()
    {
        RunOnSta(() =>
        {
            var resources = new ResourceDictionary();
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                AppTheme.Apply(resources, theme);
                Assert.Equal(ReadColor(resources, "TurboLineBrush"), (Color)ColorConverter.ConvertFromString(AppTheme.ColorOf("TurboLineBrush", theme)));
            }
        });
    }

    [Fact]
    public void FanCurveChart_UsesLiveNeutralResourcesWithoutChangingAccent()
    {
        RunOnSta(() =>
        {
            var host = new Border();
            var chart = new FanCurveChart { Width = 280, Height = 180, AccentBrush = Brushes.Orange };
            host.Child = chart;
            AppTheme.Apply(host.Resources, AppTheme.Light);
            host.Measure(new Size(280, 180));
            host.Arrange(new Rect(0, 0, 280, 180));
            Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(chart.SurfaceBrush).Color);

            AppTheme.Apply(host.Resources, AppTheme.Dark);
            Assert.Equal(ReadColor(host.Resources, "ChartSurfaceBrush"), Assert.IsType<SolidColorBrush>(chart.SurfaceBrush).Color);
            Assert.Equal(ReadColor(host.Resources, "ChartAxisBrush"), Assert.IsType<SolidColorBrush>(chart.AxisTextBrush).Color);
            Assert.Same(Brushes.Orange, chart.AccentBrush);
            AppTheme.Apply(host.Resources, AppTheme.Light);
            Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(chart.SurfaceBrush).Color);
        });
    }

    [Fact]
    public void ApplicationSettings_OldJsonDefaultsToLightAndDarkPreferenceRoundTrips()
    {
        Assert.Equal(AppTheme.Light, JsonSerializer.Deserialize<ApplicationSettings>("{}")!.UiThemeCode);
        var value = new ApplicationSettings(UiThemeCode: AppTheme.Dark);
        Assert.Equal(AppTheme.Dark, JsonSerializer.Deserialize<ApplicationSettings>(JsonSerializer.Serialize(value))!.UiThemeCode);
    }

    private static Color ReadColor(ResourceDictionary resources, string key) =>
        Assert.IsType<SolidColorBrush>(resources[key]).Color;

    private static double Contrast(Color first, Color second)
    {
        static double Luminance(Color color)
        {
            static double Linear(byte value)
            {
                var channel = value / 255d;
                return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
            }

            return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));
        }

        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
