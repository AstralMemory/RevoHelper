using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using RevoHelper.App.Presentation;
using RevoHelper.Core.Telemetry;
using Polygon = System.Windows.Shapes.Polygon;

namespace RevoHelper.App.Tests.Presentation;

/// <summary>Memory and the battery on the home page, from fake readings only: text, English copy, change notices
/// and fit beside the smaller radar.</summary>
[Collection("WPF alone")]
public sealed class HomeSystemStatusTests
{
    private const ulong GiB = 1024UL * 1024 * 1024;

    [Theory]
    [InlineData(1, 1, 80, "80%", " · 接电", 0.8)]        // plugged in while a charge limit holds the level
    [InlineData(1, 0, 100, "100%", " · 接电", 1.0)]      // plugged in and full; no flag set is normal
    [InlineData(1, 8, 45, "45%", " · 充电中", 0.45)]
    [InlineData(1, 9, 70, "70%", " · 充电中", 0.7)]      // charging together with "high"
    [InlineData(0, 2, 20, "20%", " · 电池供电", 0.2)]
    [InlineData(0, 4, 0, "0%", " · 电池供电", 0.0)]      // 0% is a real level
    [InlineData(1, 1, 255, "—", " · 接电", null)]
    [InlineData(255, 1, 60, "60%", "", 0.6)]             // Windows does not know the supply
    [InlineData(1, 255, 60, "60%", " · 接电", 0.6)]     // an unknown flag is not read as bits 128 or 8
    [InlineData(0, 255, 255, "—", " · 电池供电", null)]
    public void Battery_ReadsEachFieldOnItsOwn(byte acLine, byte flag, byte percent, string text, string supply, double? fraction)
    {
        Assert.Equal((text, supply, fraction), HomeSystemStatus.Battery(new PowerReading(acLine, flag, percent)));
    }

    [Theory]
    [InlineData(0, false, true, false, true, -11_843, " · 放电 11.8 W")]
    [InlineData(0, false, true, false, true, -149, " · 放电 0.1 W")]
    [InlineData(0, false, true, false, true, -199_950, " · 放电 200.0 W")]
    [InlineData(0, false, true, false, true, -49, " · 电池供电")]            // rounds to 0.0 W
    [InlineData(0, false, true, false, true, int.MinValue, " · 电池供电")]   // Windows' "unknown"
    [InlineData(0, false, true, false, true, -1_000_001, " · 电池供电")]     // more than 1000 W is no reading
    [InlineData(0, false, true, false, true, 0, " · 电池供电")]
    [InlineData(0, false, true, false, true, 5_000, " · 电池供电")]          // a charging sign beside the discharge bit
    [InlineData(0, false, true, false, false, -11_843, " · 电池供电")]       // not discharging
    [InlineData(0, false, true, true, true, -11_843, " · 电池供电")]         // charging and discharging at once
    [InlineData(0, false, false, false, true, -11_843, " · 电池供电")]       // no battery in this call
    [InlineData(0, true, true, false, true, -11_843, " · 电池供电")]         // the two calls disagree on the supply
    [InlineData(1, false, true, false, true, -11_843, " · 接电")]            // plugged in, the battery helping the adapter
    public void Battery_ShowsTheDischargeRateOnlyWhileTheBatteryAloneRunsTheMachine(
        byte acLine, bool stateAc, bool present, bool charging, bool discharging, int rate, string supply)
    {
        var state = new BatteryStateReading(stateAc, present, charging, discharging, rate);
        Assert.Equal(("62%", supply, (double?)0.62), HomeSystemStatus.Battery(new PowerReading(acLine, 0, 62), state));
    }

    [Fact]
    public void Battery_WithoutASystemBatteryIgnoresTheLeftoverLevelAndAFailedCallShowsADash()
    {
        Assert.Equal((HomeSystemStatus.NoBattery, "", (double?)null), HomeSystemStatus.Battery(new PowerReading(1, 128, 100)));
        Assert.Equal((HomeSystemStatus.Unknown, "", (double?)null), HomeSystemStatus.Battery(null));
    }

    [Fact]
    public void Memory_ShowsUsedOfTotalAndFillsTheBarFromTheSameNumbers()
    {
        Assert.Equal(("18.5 / 32.0 GB", (double?)(18.5 / 32)), HomeSystemStatus.Memory(new MemoryReading(32 * GiB, 13 * GiB + GiB / 2)));
        Assert.Equal(("0.0 / 32.0 GB", (double?)0), HomeSystemStatus.Memory(new MemoryReading(32 * GiB, 32 * GiB)));
        // A failed call, a zero total or more free than installed is unknown, never an empty 0% bar.
        Assert.Equal((HomeSystemStatus.Unknown, (double?)null), HomeSystemStatus.Memory(null));
        Assert.Equal((HomeSystemStatus.Unknown, (double?)null), HomeSystemStatus.Memory(new MemoryReading(0, 0)));
        Assert.Equal((HomeSystemStatus.Unknown, (double?)null), HomeSystemStatus.Memory(new MemoryReading(8 * GiB, 9 * GiB)));
    }

    [Theory]
    [InlineData(" · 接电", " · Plugged in")]
    [InlineData(" · 充电中", " · Charging")]
    [InlineData(" · 电池供电", " · On battery")]
    [InlineData(" · 放电 11.8 W", " · Draw 11.8 W")]
    [InlineData(" · 放电 200.0 W", " · Draw 200.0 W")]
    [InlineData("未检测到电池", "No battery")]
    [InlineData("内存", "Memory")]
    [InlineData("电池", "Battery")]
    [InlineData("127.8 / 127.9 GB", "127.8 / 127.9 GB")]
    public void EnglishCopy_CoversEveryValueTheCardShows(string chinese, string english) =>
        Assert.Equal(english, UiTextCatalog.Translate(chinese, "en-US"));

    [Fact]
    public void Refresh_AnnouncesOnlyChangesAndKeepsTheWorkingPartWhenTheOtherFails()
    {
        var fail = false;
        var next = new SystemStatusSnapshot(new MemoryReading(32 * GiB, 13 * GiB + GiB / 2), new PowerReading(1, 1, 80));
        var vm = CreateViewModel("zh-CN", () => fail ? throw new InvalidOperationException("read failed") : next);
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        vm.RefreshSystemStatus();
        Assert.Equal(("18.5 / 32.0 GB", 18.5 / 32, true), (vm.HomeMemoryText, vm.HomeMemoryFraction, vm.HasHomeMemoryFraction));
        Assert.Equal(("80%", " · 接电", 0.8, true),
            (vm.HomeBatteryText, vm.HomeBatterySupplyText, vm.HomeBatteryFraction, vm.HasHomeBatteryFraction));
        Assert.Contains(nameof(MainWindowViewModel.HomeMemoryText), changes);
        Assert.Contains(nameof(MainWindowViewModel.HasHomeBatteryFraction), changes);

        changes.Clear();
        vm.RefreshSystemStatus();
        Assert.Empty(changes);

        next = new SystemStatusSnapshot(null, new PowerReading(1, 8, 81));
        vm.RefreshSystemStatus();
        Assert.Equal((HomeSystemStatus.Unknown, false), (vm.HomeMemoryText, vm.HasHomeMemoryFraction));
        Assert.Equal(("81%", " · 充电中", true), (vm.HomeBatteryText, vm.HomeBatterySupplyText, vm.HasHomeBatteryFraction));

        next = new SystemStatusSnapshot(null, new PowerReading(0, 0, 62),
            new BatteryStateReading(AcOnLine: false, BatteryPresent: true, Charging: false, Discharging: true, RateMilliwatts: -11_843));
        changes.Clear();
        vm.RefreshSystemStatus();
        Assert.Equal(("62%", " · 放电 11.8 W"), (vm.HomeBatteryText, vm.HomeBatterySupplyText));
        Assert.Contains(nameof(MainWindowViewModel.HomeBatterySupplyText), changes);

        fail = true;
        vm.RefreshSystemStatus();
        Assert.Equal((HomeSystemStatus.Unknown, "", false), (vm.HomeBatteryText, vm.HomeBatterySupplyText, vm.HasHomeBatteryFraction));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-CN")]
    public void LongestValuesFitBesideTheSmallerRadarWithoutOverlap(string language)
    {
        RunOnSta(() =>
        {
            // The longest battery value: full, just unplugged and at the largest draw that is still shown.
            var vm = CreateViewModel(language, () => new SystemStatusSnapshot(
                new MemoryReading(128 * GiB - GiB / 10, GiB / 10), new PowerReading(0, 0, 100),
                new BatteryStateReading(AcOnLine: false, BatteryPresent: true, Charging: false, Discharging: true, RateMilliwatts: -1_000_000)));
            vm.RefreshSystemStatus();
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                ArrangeOffline(window, vm);
                FrameworkElement Find(string name) => Assert.IsAssignableFrom<FrameworkElement>(window.FindName(name));
                Rect In(FrameworkElement element, FrameworkElement card) =>
                    element.TransformToAncestor(card).TransformBounds(new Rect(element.RenderSize));

                var status = Find("SystemStatusPanel");
                Assert.Equal("127.8 / 127.9 GB", Assert.IsType<TextBlock>(Find("MemoryStatusValue")).Text);
                foreach (var name in new[] { "MemoryStatusLabel", "MemoryStatusValue", "BatteryStatusLabel", "BatteryStatusValue" })
                {
                    var text = Assert.IsType<TextBlock>(Find(name));
                    var bounds = In(text, status);
                    text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(text.ActualWidth + 0.5 >= text.DesiredSize.Width, $"{name} is squeezed in {language}.");
                    Assert.True(bounds.Left >= 1 && bounds.Right <= status.ActualWidth - 1 && bounds.Bottom <= status.ActualHeight - 1,
                        $"{name} leaves its card in {language}.");
                }
                Assert.All(new[] { "MemoryUsageBar", "BatteryLevelBar" }, name =>
                    Assert.True(Find(name).ActualWidth >= 24, $"{name} is too short to read in {language}."));
                // "100% · 放电 1000.0 W": the supply is drawn smaller than the level it follows.
                var supply = Assert.IsType<Run>(window.FindName("BatterySupplyRun"));
                Assert.StartsWith(" · ", supply.Text, StringComparison.Ordinal);
                Assert.True(supply.FontSize < Assert.IsType<TextBlock>(Find("BatteryStatusValue")).FontSize);

                var radar = Find("RadarPanel");
                var canvas = Assert.IsType<Canvas>(Find("RadarCanvas"));
                var triangle = Assert.IsType<Canvas>(canvas.Children[0]).Children.OfType<Polygon>().First();
                var parts = new (string Name, Rect Bounds)[]
                {
                    ("title", In(Find("RadarTitle"), radar)),
                    ("help", In(Find("RadarHelp"), radar)),
                    ("more", In(Find("MoreProfilesButton"), radar)),
                    ("triangle", triangle.TransformToAncestor(radar).TransformBounds(triangle.RenderedGeometry.Bounds)),
                    ("noise", In(Assert.IsType<TextBlock>(canvas.Children[1]), radar)),
                    ("performance", In(Find("RadarPerformanceLabel"), radar)),
                    ("temperature", In(Find("RadarTemperatureLabel"), radar))
                };
                var inside = new Rect(1, 1, radar.ActualWidth - 2, radar.ActualHeight - 2);
                for (var i = 0; i < parts.Length; i++)
                {
                    Assert.True(inside.Contains(parts[i].Bounds), $"{parts[i].Name} leaves the radar card in {language}.");
                    for (var j = i + 1; j < parts.Length; j++)
                    {
                        var overlap = Rect.Intersect(parts[i].Bounds, parts[j].Bounds);
                        Assert.False(!overlap.IsEmpty && overlap.Width > 0.5 && overlap.Height > 0.5,
                            $"{parts[i].Name} and {parts[j].Name} overlap in {language}.");
                    }
                }
            }
            finally { window.Close(); }
        });
    }

    private static MainWindowViewModel CreateViewModel(string language, Func<SystemStatusSnapshot> reader) =>
        OfflineHomeWindow.CreateViewModel(language, reader);

    private static void ArrangeOffline(MainWindow window, MainWindowViewModel vm) => OfflineHomeWindow.Arrange(window, vm);

    private static void RunOnSta(Action action) => OfflineHomeWindow.RunOnSta(action);
}
