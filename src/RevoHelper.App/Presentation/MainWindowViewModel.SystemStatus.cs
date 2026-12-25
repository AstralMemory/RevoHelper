using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Presentation;

public sealed partial class MainWindowViewModel
{
    private readonly Func<SystemStatusSnapshot> systemStatusReader;
    private string homeMemoryText = HomeSystemStatus.Unknown;
    private double? homeMemoryFraction;
    private string homeBatteryText = HomeSystemStatus.Unknown;
    private string homeBatterySupplyText = "";
    private double? homeBatteryFraction;

    public string HomeMemoryText => homeMemoryText;
    public double HomeMemoryFraction => homeMemoryFraction ?? 0;
    public bool HasHomeMemoryFraction => homeMemoryFraction is not null;
    public string HomeBatteryText => homeBatteryText;
    /// <summary>" · 接电" after the level, drawn smaller; empty when Windows does not know the supply.</summary>
    public string HomeBatterySupplyText => homeBatterySupplyText;
    public double HomeBatteryFraction => homeBatteryFraction ?? 0;
    public bool HasHomeBatteryFraction => homeBatteryFraction is not null;

    /// <summary>Reads memory and the power supply once for the home page. The window calls this only while it can
    /// be seen; only values that changed reach the bindings.</summary>
    public void RefreshSystemStatus()
    {
        SystemStatusSnapshot snapshot;
        try { snapshot = systemStatusReader(); }
        catch (Exception) { snapshot = SystemStatusSnapshot.Unavailable; }

        var (memoryText, memoryFraction) = HomeSystemStatus.Memory(snapshot.Memory);
        var (batteryText, batterySupply, batteryFraction) = HomeSystemStatus.Battery(snapshot.Power, snapshot.BatteryState);
        if (memoryText != homeMemoryText)
        {
            homeMemoryText = memoryText;
            OnPropertyChanged(nameof(HomeMemoryText));
        }
        if (memoryFraction != homeMemoryFraction)
        {
            var hadFraction = HasHomeMemoryFraction;
            homeMemoryFraction = memoryFraction;
            OnPropertyChanged(nameof(HomeMemoryFraction));
            if (hadFraction != HasHomeMemoryFraction) OnPropertyChanged(nameof(HasHomeMemoryFraction));
        }
        if (batteryText != homeBatteryText)
        {
            homeBatteryText = batteryText;
            OnPropertyChanged(nameof(HomeBatteryText));
            NotifyPageHeaderIfOpen(HomeDrawer.Battery);
        }
        if (batterySupply != homeBatterySupplyText)
        {
            homeBatterySupplyText = batterySupply;
            OnPropertyChanged(nameof(HomeBatterySupplyText));
            NotifyPageHeaderIfOpen(HomeDrawer.Battery);
        }
        if (batteryFraction != homeBatteryFraction)
        {
            var hadFraction = HasHomeBatteryFraction;
            homeBatteryFraction = batteryFraction;
            OnPropertyChanged(nameof(HomeBatteryFraction));
            if (hadFraction != HasHomeBatteryFraction) OnPropertyChanged(nameof(HasHomeBatteryFraction));
        }
    }
}
