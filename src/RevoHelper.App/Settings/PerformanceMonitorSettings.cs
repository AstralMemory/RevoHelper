using System.IO;
using System.Text.Json;
using RevoHelper.Hardware.Windows;

namespace RevoHelper.App.Settings;

public enum MonitorPositionPreset
{
    Custom,
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomRight,
    BottomCenter
}

/// <summary>How the readings are arranged in the monitor window.</summary>
public enum MonitorLayout
{
    /// <summary>One line, the original bar.</summary>
    Horizontal,
    /// <summary>FPS and CPU on the first line, memory and GPU below them, in aligned columns.</summary>
    TwoRows,
    /// <summary>One column: a line for each reading, the groups set apart by a small gap.</summary>
    Vertical
}

/// <summary>One reading the user can show or hide. The names are what the settings file stores.</summary>
public enum MonitorItem
{
    Fps,
    OnePercentLow,
    CpuTemperature,
    CpuUsage,
    CpuPower,
    CpuFrequency,
    GpuTemperature,
    GpuUsage,
    GpuPower,
    GpuFrequency,
    MemoryUsed,
    MemoryPercent
}

/// <summary>Where the monitor window stands: a preset, or, for <see cref="MonitorPositionPreset.Custom"/>, its own corner.</summary>
public sealed record MonitorPlace(MonitorPositionPreset Preset, double? Left, double? Top);

public sealed record PerformanceMonitorSettings(
    bool Enabled = false,
    bool AlwaysOnTop = true,
    int SizePreset = 1,
    double BackgroundOpacity = 0.50,
    double? Left = null,
    double? Top = null,
    string[]? ExcludedProcesses = null,
    int SchemaVersion = 2,
    MonitorPositionPreset PositionPreset = MonitorPositionPreset.TopCenter,
    bool IsPositionLocked = false,
    bool IsAutomatic = true,
    string? SelectedProgramId = null,
    MonitorLayout Layout = MonitorLayout.Horizontal,
    string[]? VisibleItems = null,
    bool OnlyInFullScreen = false,
    MonitorPositionPreset ColumnPositionPreset = MonitorPositionPreset.TopLeft,
    double? ColumnLeft = null,
    double? ColumnTop = null)
{
    /// <summary>The size added below 0 in V1.1.1 S6. The older numbers keep their meaning, and an older version that
    /// reads this one falls back to 0, its own smallest.</summary>
    public const int SmallestSizePreset = -1;
    public const int LargestSizePreset = 4;

    private static readonly IReadOnlyDictionary<string, MonitorItem> ItemNames =
        Enum.GetValues<MonitorItem>().ToDictionary(item => item.ToString(), StringComparer.Ordinal);

    /// <summary>Shown until the user picks their own: every reading.</summary>
    public static IReadOnlyList<MonitorItem> DefaultItems { get; } = Enum.GetValues<MonitorItem>();

    /// <summary>The readings to show. Null in the file means the defaults; an empty list is the user's own choice
    /// and stays empty. Names this version does not know are ignored.</summary>
    public IReadOnlySet<MonitorItem> Items => VisibleItems is null
        ? new HashSet<MonitorItem>(DefaultItems)
        : VisibleItems.Where(name => name is not null && ItemNames.ContainsKey(name))
            .Select(name => ItemNames[name]).ToHashSet();

    public bool Shows(MonitorItem item) => Items.Contains(item);

    /// <summary>Over a program that fills the screen the window would be out of sight unless it is on top.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool StaysOnTop => AlwaysOnTop || OnlyInFullScreen;

    /// <summary>The place of the current layout. The column has one of its own, at the left unless the user moves it: in
    /// the middle, where the wide layouts belong, it would stand in front of the game.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public MonitorPlace Place => Layout == MonitorLayout.Vertical
        ? new(ColumnPositionPreset, ColumnLeft, ColumnTop) : new(PositionPreset, Left, Top);

    public PerformanceMonitorSettings WithPlace(MonitorPlace place) => Layout == MonitorLayout.Vertical
        ? this with { ColumnPositionPreset = place.Preset, ColumnLeft = place.Left, ColumnTop = place.Top }
        : this with { PositionPreset = place.Preset, Left = place.Left, Top = place.Top };

    public PerformanceMonitorSettings WithItem(MonitorItem item, bool visible)
    {
        var items = new HashSet<MonitorItem>(Items);
        if (visible) items.Add(item); else items.Remove(item);
        return this with { VisibleItems = Enum.GetValues<MonitorItem>().Where(items.Contains).Select(value => value.ToString()).ToArray() };
    }

    public PerformanceMonitorSettings Normalize() => this with
    {
        SchemaVersion = 2,
        SizePreset = Math.Clamp(SizePreset, SmallestSizePreset, LargestSizePreset),
        PositionPreset = Enum.IsDefined(PositionPreset) ? PositionPreset : MonitorPositionPreset.TopCenter,
        Layout = Enum.IsDefined(Layout) ? Layout : MonitorLayout.Horizontal,
        VisibleItems = VisibleItems is null ? null
            : Enum.GetValues<MonitorItem>().Where(Items.Contains).Select(value => value.ToString()).ToArray(),
        BackgroundOpacity = double.IsFinite(BackgroundOpacity) ? Math.Clamp(BackgroundOpacity, 0, 1) : 0.5,
        Left = Left is double x && double.IsFinite(x) ? x : null,
        Top = Top is double y && double.IsFinite(y) ? y : null,
        ColumnPositionPreset = Enum.IsDefined(ColumnPositionPreset) ? ColumnPositionPreset : MonitorPositionPreset.TopLeft,
        ColumnLeft = ColumnLeft is double columnX && double.IsFinite(columnX) ? columnX : null,
        ColumnTop = ColumnTop is double columnY && double.IsFinite(columnY) ? columnY : null,
        SelectedProgramId = !string.IsNullOrWhiteSpace(SelectedProgramId) && SelectedProgramId.Length <= 64 &&
            !SelectedProgramId.Any(char.IsControl) ? SelectedProgramId : null,
        ExcludedProcesses = (ExcludedProcesses ?? []).Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(64).ToArray()
    };
}

public sealed class PerformanceMonitorSettingsStore(string path)
{
    public PerformanceMonitorSettings Load()
    {
        try
        {
            if (!File.Exists(path)) return new PerformanceMonitorSettings().Normalize();
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new PerformanceMonitorSettings().Normalize();
            var settings = root.Deserialize<PerformanceMonitorSettings>() ?? new();
            if (!root.TryGetProperty(nameof(PerformanceMonitorSettings.SchemaVersion), out var version) ||
                version.GetInt32() < 2)
            {
                // Snapshot 1 used 12/15/18 DIP at indices 0/1/2. Preserve that
                // visible size rather than treating those indices as new fonts.
                settings = settings with
                {
                    SizePreset = Math.Clamp(settings.SizePreset, 0, 2) + 1,
                    PositionPreset = settings.Left is double x && double.IsFinite(x) &&
                        settings.Top is double y && double.IsFinite(y)
                        ? MonitorPositionPreset.Custom : MonitorPositionPreset.TopCenter
                };
            }
            return settings.Normalize();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return new PerformanceMonitorSettings().Normalize(); }
    }
    public void Save(PerformanceMonitorSettings settings)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings.Normalize(), new JsonSerializerOptions { WriteIndented = true }));
        SettingsFile.Replace(temporary, path);
    }
}
