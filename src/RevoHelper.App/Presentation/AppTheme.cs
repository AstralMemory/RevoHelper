using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;

namespace RevoHelper.App.Presentation;

/// <summary>
/// Every color the main window uses, as a light and a dark one. Tinted areas (mode cards, icon tiles, selected
/// choices, notices) have a dark counterpart of the same hue, so nothing stays bright on the dark window. Only the
/// colors a user picks for the lighting are the same in both themes.
/// </summary>
public static class AppTheme
{
    public const string Light = "light";
    public const string Dark = "dark";

    private sealed record ThemeColor(string LightColor, string DarkColor);

    private static readonly IReadOnlyDictionary<string, ThemeColor> Colors =
        new ReadOnlyDictionary<string, ThemeColor>(new Dictionary<string, ThemeColor>
        {
            ["SurfaceBrush"] = new("#FFFFFF", "#171C25"),
            ["RaisedBrush"] = new("#F5F7FB", "#202735"),
            ["LineBrush"] = new("#DCE3ED", "#3F4B60"),
            ["RowLineBrush"] = new("#E6EBF2", "#333D4E"),
            ["TextBrush"] = new("#17202D", "#EEF2F8"),
            ["MutedBrush"] = new("#718095", "#B1BED2"),
            ["QuietTextBrush"] = new("#8795A8", "#A7B6CD"),
            ["ControlSurfaceBrush"] = new("#F8FAFD", "#252E3D"),
            ["ControlHoverBrush"] = new("#E5EBF4", "#354257"),
            ["ControlSelectedBrush"] = new("#E9EEF5", "#344358"),
            ["ControlBorderBrush"] = new("#CBD7E6", "#4B5B74"),
            ["DisabledTrackBrush"] = new("#D6DEE9", "#536178"),
            ["ChartSurfaceBrush"] = new("#FFFFFF", "#1B2330"),
            ["ChartBorderBrush"] = new("#D5DDE8", "#43516A"),
            ["ChartGridBrush"] = new("#E2E8F0", "#344157"),
            ["ChartAxisBrush"] = new("#708095", "#B0BDD1"),
            // Selected choices, filled slider tracks and the main button of a page.
            ["AccentBrush"] = new("#1F78E6", "#4F9DFF"),
            ["AccentHoverBrush"] = new("#1A69CC", "#6BAEFF"),
            ["AccentSoftBrush"] = new("#E8F2FF", "#203A5A"),
            ["AccentTextBrush"] = new("#1763BF", "#A9D1FF"),
            // On top of a solid accent or mode color.
            ["OnAccentBrush"] = new("#FFFFFF", "#10151D"),
            // Switches and focus rings: cyan, moved toward the blue above. The old #00A7D8 reached only 2.8:1
            // against white; a control's state needs 3:1.
            ["SettingsAccentBrush"] = new("#0893D9", "#1B9DE0"),
            ["SegmentTrackBrush"] = new("#E8EDF5", "#11161F"),
            ["SegmentSelectedBrush"] = new("#FFFFFF", "#364359"),
            ["SliderThumbBrush"] = new("#FFFFFF", "#F4F8FF"),
            ["FieldHoverBrush"] = new("#F2F8FE", "#2B3649"),
            ["FieldHoverBorderBrush"] = new("#69AEE6", "#5B82B5"),
            ["TipBrush"] = new("#FFFFFF", "#2A3344"),
            // The four modes: card, outline (also the solid color of a chosen sub-mode), and the caption, a grey the
            // user wanted lighter than other notes in V1.0.8 Snapshot 9.
            ["OfficeCardBrush"] = new("#DDF8E8", "#1F3A31"),
            ["OfficeLineBrush"] = new("#22A967", "#46C98B"),
            ["BalancedCardBrush"] = new("#DCEEFF", "#1E3654"),
            ["BalancedLineBrush"] = new("#2185F4", "#62A8FF"),
            ["TurboCardBrush"] = new("#EEDCFF", "#352B55"),
            ["TurboLineBrush"] = new("#9339DB", "#B78BFF"),
            ["CustomCardBrush"] = new("#FFF0D8", "#42341F"),
            ["CustomLineBrush"] = new("#C77F00", "#F0B04A"),
            ["ProfilePillBrush"] = new("#B8FFFFFF", "#40101620"),
            ["ProfileDescriptionBrush"] = new("#8592A5", "#A3B2C8"),
            // Readings. The dark ones are the performance monitor's own colors.
            ["CpuBrush"] = new("#1677FF", "#57ACFF"),
            ["CpuFrequencyBrush"] = new("#0095C4", "#2FCFE0"),
            ["GpuBrush"] = new("#C77F00", "#FFB13C"),
            ["GpuFrequencyBrush"] = new("#EB5A1C", "#FF8A4C"),
            // The frames of the chosen readings on the monitor's page: the monitor's own colors, deeper on white.
            ["MonitorFpsBrush"] = new("#17B26A", "#38FF98"),
            ["MonitorCpuBrush"] = new("#2F8CFF", "#57ACFF"),
            ["MonitorCpuFrequencyBrush"] = new("#00A9B4", "#00CED1"),
            ["MonitorGpuBrush"] = new("#F0921A", "#FFB13C"),
            ["MonitorGpuFrequencyBrush"] = new("#F2600C", "#FF7800"),
            ["MonitorMemoryBrush"] = new("#EC4FA8", "#FF7AC8"),
            ["CpuBadgeBrush"] = new("#D9EBFF", "#1F3A5B"),
            ["DiscreteGpuBadgeBrush"] = new("#FFE5C6", "#4A3520"),
            ["IntegratedGpuBadgeBrush"] = new("#FFF1C9", "#453A20"),
            // Icon tiles of the entries and page headers, and the icons on them.
            ["BlueTileBrush"] = new("#EAF4FF", "#223754"),
            ["BlueIconBrush"] = new("#2185F4", "#84BAF5"),
            ["PurpleTileBrush"] = new("#F2ECFF", "#2C2854"),
            ["PurpleIconBrush"] = new("#9339DB", "#C28FEB"),
            ["WaterTileBrush"] = new("#E8F5FF", "#223A54"),
            ["WaterIconBrush"] = new("#1687D4", "#87C7F3"),
            ["IndigoTileBrush"] = new("#EEF0FF", "#222C54"),
            ["IndigoIconBrush"] = new("#485CD6", "#939FE7"),
            ["AmberTileBrush"] = new("#FFF2E5", "#433833"),
            ["AmberIconBrush"] = new("#D97706", "#F5C184"),
            ["VioletTileBrush"] = new("#F0EEFF", "#262854"),
            ["VioletIconBrush"] = new("#6659E8", "#948BEF"),
            ["CyanTileBrush"] = new("#E3F6FB", "#224254"),
            ["BrandBrush"] = new("#00A9D6", "#5CCDEE"),
            ["BrandBorderBrush"] = new("#BCECF3", "#2F6373"),
            // Good news, such as a new version or something running as it should.
            ["GreenBrush"] = new("#168B4E", "#3CC98A"),
            ["GoodSurfaceBrush"] = new("#E5F6EC", "#224941"),
            ["GoodHoverBrush"] = new("#CFEEDC", "#2C5C51"),
            ["GoodTextBrush"] = new("#0B7A45", "#85F4BF"),
            // Things to know before going on.
            ["NoteSurfaceBrush"] = new("#FFF6E3", "#3A301E"),
            ["NoteBorderBrush"] = new("#F0D49A", "#5E4B26"),
            ["NoteTextBrush"] = new("#8F5E00", "#E9BE6B"),
            // Failures, readings that are too hot, and the button that stops something running.
            ["DangerSurfaceBrush"] = new("#FDEDEE", "#3B2329"),
            ["DangerBorderBrush"] = new("#F4C2C4", "#6D3139"),
            ["DangerTextBrush"] = new("#C92F38", "#FF8A90")
        });

    /// <summary>For text bindings that need a color by name, such as the current mode's.</summary>
    public static string ColorOf(string key, string? themeCode) =>
        Normalize(themeCode) == Dark ? Colors[key].DarkColor : Colors[key].LightColor;

    public static string Normalize(string? themeCode) =>
        string.Equals(themeCode, Dark, StringComparison.OrdinalIgnoreCase) ? Dark : Light;

    public static void Apply(ResourceDictionary resources, string? themeCode)
    {
        ArgumentNullException.ThrowIfNull(resources);
        var isDark = Normalize(themeCode) == Dark;
        foreach (var pair in Colors)
        {
            resources[pair.Key] = CreateBrush(isDark ? pair.Value.DarkColor : pair.Value.LightColor);
        }

        // Native WPF inputs and their popups should inherit legible neutral colors too.
        resources[SystemColors.WindowBrushKey] = resources["SurfaceBrush"];
        resources[SystemColors.WindowTextBrushKey] = resources["TextBrush"];
        resources[SystemColors.ControlBrushKey] = resources["ControlSurfaceBrush"];
        resources[SystemColors.ControlTextBrushKey] = resources["TextBrush"];
        resources[SystemColors.GrayTextBrushKey] = resources["MutedBrush"];
        resources[SystemColors.ScrollBarBrushKey] = resources["RaisedBrush"];
    }

    private static SolidColorBrush CreateBrush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}
