using System.Collections.ObjectModel;
using System.ComponentModel;
using RevoHelper.App.Diagnostics;
using RevoHelper.App.Settings;
using RevoHelper.App.Presentation;
using RevoHelper.Core.Monitoring;

namespace RevoHelper.App.Monitoring;

public sealed class PerformanceMonitorPanelViewModel : INotifyPropertyChanged
{
    private const string NotMeasuring = "开启小窗后才会测量帧率。";
    private PerformanceMonitorSettings preferences = new();
    private MonitorProgramEntry? selectedProgram;
    private string statusText = NotMeasuring;
    private bool replacingPrograms;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<PerformanceMonitorSettings>? PreferencesChanged;
    public event Action<bool>? SourceModeChanged;
    public event Action<MonitorProgramEntry?>? ProgramSelectionChanged;
    public event Action<string>? ProgramAddRequested;
    public event Action<string>? ProgramRemoveRequested;
    public event Func<IReadOnlyList<ProcessTarget>>? WindowTargetsRequested;
    public event Func<ProcessTarget, bool>? WindowAddRequested;
    internal Func<FrameCaptureDiagnostics?>? CaptureDiagnostics { get; set; }
    /// <summary>Something failed, or, with an empty text, the last change worked again.</summary>
    public event Action<string>? ProblemReported;

    public ObservableCollection<MonitorProgramEntry> Programs { get; } = [];
    public bool HasPrograms => Programs.Count > 0;
    public bool HasSelectedProgram => selectedProgram is not null;
    public PerformanceMonitorSettings Preferences => preferences;
    public bool IsEnabled { get => preferences.Enabled; set { if (value != IsEnabled) Change(preferences with { Enabled = value }); } }
    public bool AlwaysOnTop { get => preferences.AlwaysOnTop; set { if (value != AlwaysOnTop) Change(preferences with { AlwaysOnTop = value }); } }
    /// <summary>Shown only while a program fills the screen.</summary>
    public bool OnlyInFullScreen { get => preferences.OnlyInFullScreen; set { if (value != OnlyInFullScreen) Change(preferences with { OnlyInFullScreen = value }); } }
    /// <summary>The place of the chosen size in the row of letters, from the smallest.</summary>
    public int SelectedSizeIndex
    {
        get => preferences.SizePreset - PerformanceMonitorSettings.SmallestSizePreset;
        set { if (value != SelectedSizeIndex && value >= 0) Change(preferences with { SizePreset = value + PerformanceMonitorSettings.SmallestSizePreset }); }
    }
    public double BackgroundOpacity { get => preferences.BackgroundOpacity; set { if (value != BackgroundOpacity) Change(preferences with { BackgroundOpacity = value }); } }
    public string BackgroundOpacityText => $"{preferences.BackgroundOpacity:P0}";
    public bool IsPositionLocked { get => preferences.IsPositionLocked; set { if (value != IsPositionLocked) Change(preferences with { IsPositionLocked = value }); } }
    /// <summary>The chosen place in words, beside the little screen that shows it.</summary>
    public string PositionText => preferences.Place.Preset switch
    {
        MonitorPositionPreset.TopLeft => "左上",
        MonitorPositionPreset.TopCenter => "顶部居中",
        MonitorPositionPreset.TopRight => "右上",
        MonitorPositionPreset.BottomLeft => "左下",
        MonitorPositionPreset.BottomCenter => "底部居中",
        MonitorPositionPreset.BottomRight => "右下",
        _ => "自己拖到的位置"
    };
    public bool IsTopLeft => preferences.Place.Preset == MonitorPositionPreset.TopLeft;
    public bool IsTopCenter => preferences.Place.Preset == MonitorPositionPreset.TopCenter;
    public bool IsTopRight => preferences.Place.Preset == MonitorPositionPreset.TopRight;
    public bool IsBottomLeft => preferences.Place.Preset == MonitorPositionPreset.BottomLeft;
    public bool IsBottomRight => preferences.Place.Preset == MonitorPositionPreset.BottomRight;
    public bool IsBottomCenter => preferences.Place.Preset == MonitorPositionPreset.BottomCenter;
    public bool IsHorizontalLayout { get => preferences.Layout == MonitorLayout.Horizontal; set { if (value) SelectLayout(MonitorLayout.Horizontal); } }
    public bool IsTwoRowLayout { get => preferences.Layout == MonitorLayout.TwoRows; set { if (value) SelectLayout(MonitorLayout.TwoRows); } }
    public bool IsVerticalLayout { get => preferences.Layout == MonitorLayout.Vertical; set { if (value) SelectLayout(MonitorLayout.Vertical); } }
    public bool ShowsFps { get => Shows(MonitorItem.Fps); set => SetShows(MonitorItem.Fps, value); }
    public bool ShowsOnePercentLow { get => Shows(MonitorItem.OnePercentLow); set => SetShows(MonitorItem.OnePercentLow, value); }
    /// <summary>The 1% low follows the FPS ("144 | 98"), so it can be chosen only while the FPS is shown.</summary>
    public bool CanChooseOnePercentLow => ShowsFps;
    public bool ShowsCpuTemperature { get => Shows(MonitorItem.CpuTemperature); set => SetShows(MonitorItem.CpuTemperature, value); }
    public bool ShowsCpuUsage { get => Shows(MonitorItem.CpuUsage); set => SetShows(MonitorItem.CpuUsage, value); }
    public bool ShowsCpuPower { get => Shows(MonitorItem.CpuPower); set => SetShows(MonitorItem.CpuPower, value); }
    public bool ShowsCpuFrequency { get => Shows(MonitorItem.CpuFrequency); set => SetShows(MonitorItem.CpuFrequency, value); }
    public bool ShowsGpuTemperature { get => Shows(MonitorItem.GpuTemperature); set => SetShows(MonitorItem.GpuTemperature, value); }
    public bool ShowsGpuUsage { get => Shows(MonitorItem.GpuUsage); set => SetShows(MonitorItem.GpuUsage, value); }
    public bool ShowsGpuPower { get => Shows(MonitorItem.GpuPower); set => SetShows(MonitorItem.GpuPower, value); }
    public bool ShowsGpuFrequency { get => Shows(MonitorItem.GpuFrequency); set => SetShows(MonitorItem.GpuFrequency, value); }
    public bool ShowsMemoryUsed { get => Shows(MonitorItem.MemoryUsed); set => SetShows(MonitorItem.MemoryUsed, value); }
    public bool ShowsMemoryPercent { get => Shows(MonitorItem.MemoryPercent); set => SetShows(MonitorItem.MemoryPercent, value); }
    /// <summary>True when every reading is unticked; the window then says so instead of showing an empty box.</summary>
    public bool HasNoItems => preferences.VisibleItems is { Length: 0 };
    public bool IsAutomatic
    {
        get => preferences.IsAutomatic;
        set
        {
            if (IsAutomatic == value) return;
            preferences = preferences with { IsAutomatic = value };
            Notify(nameof(IsAutomatic)); Notify(nameof(IsManual));
            SourceModeChanged?.Invoke(value);
        }
    }
    public bool IsManual { get => !IsAutomatic; set { if (value) IsAutomatic = false; } }
    public MonitorProgramEntry? SelectedProgram
    {
        get => selectedProgram;
        set
        {
            if (replacingPrograms) return;
            if (selectedProgram?.Id == value?.Id) return;
            selectedProgram = value;
            preferences = preferences with { SelectedProgramId = value?.Id };
            Notify(nameof(SelectedProgram)); Notify(nameof(HasSelectedProgram));
            ProgramSelectionChanged?.Invoke(value);
        }
    }
    /// <summary>Which program the FPS comes from, and whether it can be measured now.</summary>
    public string StatusText { get => UiLanguageService.T(statusText); private set { if (statusText == value) return; statusText = value; Notify(nameof(StatusText)); } }

    public void RefreshLanguage() => Notify(nameof(StatusText));

    public void SelectPosition(MonitorPositionPreset preset) => Change(preferences.WithPlace(preferences.Place with { Preset = preset }));
    public void SelectLayout(MonitorLayout layout) { if (preferences.Layout != layout) Change(preferences with { Layout = layout }); }
    private bool Shows(MonitorItem item) => preferences.Shows(item);
    private void SetShows(MonitorItem item, bool value) { if (value != Shows(item)) Change(preferences.WithItem(item, value)); }
    public void AddProgram(string executablePath) => ProgramAddRequested?.Invoke(executablePath);

    // The picker asks once per opening or explicit refresh. Window titles never become saved program names.
    public Task<IReadOnlyList<ProcessTarget>> ReadWindowsAsync() =>
        WindowTargetsRequested is { } read ? Task.Run(read) : Task.FromResult<IReadOnlyList<ProcessTarget>>([]);

    public bool AddWindow(ProcessTarget target) => WindowAddRequested?.Invoke(target) == true;
    public void RemoveSelectedProgram() { if (selectedProgram is { } program) ProgramRemoveRequested?.Invoke(program.Id); }
    public void ReportProblem(string message) => ProblemReported?.Invoke(message);

    public void ApplyPreferences(PerformanceMonitorSettings value)
    {
        preferences = value.Normalize();
        foreach (var property in new[] { nameof(IsEnabled), nameof(AlwaysOnTop), nameof(OnlyInFullScreen), nameof(SelectedSizeIndex),
            nameof(BackgroundOpacity), nameof(BackgroundOpacityText), nameof(IsPositionLocked), nameof(PositionText),
            nameof(IsTopLeft), nameof(IsTopCenter), nameof(IsTopRight), nameof(IsBottomLeft), nameof(IsBottomRight),
            nameof(IsBottomCenter), nameof(IsAutomatic), nameof(IsManual),
            nameof(IsHorizontalLayout), nameof(IsTwoRowLayout), nameof(IsVerticalLayout),
            nameof(ShowsFps), nameof(ShowsOnePercentLow), nameof(CanChooseOnePercentLow), nameof(ShowsCpuTemperature), nameof(ShowsCpuUsage),
            nameof(ShowsCpuPower), nameof(ShowsCpuFrequency), nameof(ShowsGpuTemperature), nameof(ShowsGpuUsage),
            nameof(ShowsGpuPower), nameof(ShowsGpuFrequency), nameof(ShowsMemoryUsed), nameof(ShowsMemoryPercent),
            nameof(HasNoItems) }) Notify(property);
    }

    public void ReplacePrograms(IEnumerable<MonitorProgramEntry> entries, string? selectId = null)
    {
        var selection = selectId ?? selectedProgram?.Id ?? preferences.SelectedProgramId;
        replacingPrograms = true;
        try
        {
            Programs.Clear(); foreach (var entry in entries) Programs.Add(entry);
            selectedProgram = Programs.FirstOrDefault(entry => entry.Id == selection) ?? Programs.FirstOrDefault();
            preferences = preferences with { SelectedProgramId = selectedProgram?.Id };
        }
        finally { replacingPrograms = false; }
        Notify(nameof(SelectedProgram)); Notify(nameof(HasPrograms)); Notify(nameof(HasSelectedProgram));
    }

    public FrameCaptureReport? ReadCaptureReport(DateTimeOffset now) =>
        CaptureDiagnostics?.Invoke() is { } capture
            ? new(IsAutomatic, ShowsFps, now, capture) { HasSelection = HasSelectedProgram }
            : null;

    public void ApplyFrameRateStatus(FrameRateSnapshot frame)
    {
        if (frame.Status == FrameRateStatus.Stopped) { StatusText = NotMeasuring; return; }
        if (frame.Status is FrameRateStatus.Starting or FrameRateStatus.Unavailable)
        {
            StatusText = frame.Detail ?? (frame.Status == FrameRateStatus.Starting
                ? "正在启动帧率采集…" : "帧率暂不可用，硬件读数不受影响。");
            return;
        }
        if (IsManual && selectedProgram is null) { StatusText = "请先添加并选择一个程序；没有目标时 FPS 显示为“—”。"; return; }
        if (IsManual && frame.Status == FrameRateStatus.TargetExited)
        {
            StatusText = $"未运行：{selectedProgram!.DisplayName}\n启动后会自动匹配该程序。";
            return;
        }
        // RevoHelper itself is never measured, so while this page is in use the program is the one used before it.
        var target = frame.Target is { ProcessId: > 0 } process
            ? $"正在测量：{process.ProcessName}{(IsAutomatic ? "（最近使用的程序）" : "")}\n" : "";
        StatusText = target + (frame.Status switch
        {
            FrameRateStatus.Available => "显示程序提交的帧率；插帧后的帧数可能不同。",
            FrameRateStatus.TargetExited => "目标程序已退出，等待读取新的前台程序。",
            _ when IsManual => "没有收到它的画面，FPS 显示“—”。",
            _ when target.Length > 0 => "没有收到它的画面，FPS 显示“—”；打开游戏后会自动改测游戏。",
            _ => "还没有可以测量的程序，FPS 显示“—”；打开游戏后会自动开始。"
        });
    }

    private void Change(PerformanceMonitorSettings value) { ApplyPreferences(value); PreferencesChanged?.Invoke(preferences); }
    private void Notify(string property) => PropertyChanged?.Invoke(this, new(property));
}
