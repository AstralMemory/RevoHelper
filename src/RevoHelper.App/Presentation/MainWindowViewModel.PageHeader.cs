using RevoHelper.Core.Control;

namespace RevoHelper.App.Presentation;

// The header every page shares: icon, title and one line under it. That line stays quiet while all is well; only
// something that needs the user is shown in full, in a notice above the page's content.
public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<HomeDrawer, PageStatus> pageStatus = new()
    {
        [HomeDrawer.Performance] = new("打开性能调整后读取当前 OEM 模式的高级参数。", PageStatusKind.Waiting),
        [HomeDrawer.Fan] = new("等待读取官方风扇表", PageStatusKind.Waiting),
        [HomeDrawer.GpuOutput] = new("等待读取当前显卡输出模式", PageStatusKind.Waiting),
        [HomeDrawer.Lighting] = new("等待读取灯光设备能力。", PageStatusKind.Waiting),
        [HomeDrawer.LiquidCooling] = new("等待读取官方水冷状态。", PageStatusKind.Waiting),
        [HomeDrawer.Keyboard] = new("等待读取官方按键与背光状态。", PageStatusKind.Waiting),
        [HomeDrawer.Battery] = new("等待读取官方电池保护状态。", PageStatusKind.Waiting),
        [HomeDrawer.DisplayColor] = new("等待读取显示器状态。", PageStatusKind.Waiting),
        // Only for what goes wrong: the page itself shows which program is measured.
        [HomeDrawer.PerformanceMonitor] = new("", PageStatusKind.Ready)
    };

    public string CustomPerformanceStatusText => pageStatus[HomeDrawer.Performance].Text;
    public string FanStatusText => pageStatus[HomeDrawer.Fan].Text;
    public string GpuOutputStatusText => pageStatus[HomeDrawer.GpuOutput].Text;
    public string LightingStatusText => pageStatus[HomeDrawer.Lighting].Text;
    public string LiquidCoolingStatusText => pageStatus[HomeDrawer.LiquidCooling].Text;
    public string KeyboardControlsStatusText => pageStatus[HomeDrawer.Keyboard].Text;
    public string BatteryStatusText => pageStatus[HomeDrawer.Battery].Text;
    public string DisplayColorStatusText => pageStatus[HomeDrawer.DisplayColor].Text;

    private static PageStatusKind KindOf(ControlResult result) =>
        result.Succeeded ? PageStatusKind.Done : PageStatusKind.Attention;

    private void ShowStatus(HomeDrawer page, string text, PageStatusKind kind)
    {
        var status = new PageStatus(text, kind);
        if (pageStatus[page] == status) return;
        pageStatus[page] = status;
        if (page switch
        {
            HomeDrawer.Performance => nameof(CustomPerformanceStatusText),
            HomeDrawer.Fan => nameof(FanStatusText),
            HomeDrawer.GpuOutput => nameof(GpuOutputStatusText),
            HomeDrawer.Lighting => nameof(LightingStatusText),
            HomeDrawer.LiquidCooling => nameof(LiquidCoolingStatusText),
            HomeDrawer.Keyboard => nameof(KeyboardControlsStatusText),
            HomeDrawer.Battery => nameof(BatteryStatusText),
            HomeDrawer.DisplayColor => nameof(DisplayColorStatusText),
            _ => null
        } is { } property) OnPropertyChanged(property);
        if (page == HomeDrawer.Lighting) OnPropertyChanged(nameof(IsLightingStatusProblem));
        if (page == ActiveDrawer) NotifyPageHeader();
    }

    /// <summary>What the open page last reported. The part that assigns cores reports for itself.</summary>
    private PageStatus? OpenPageStatus => ActiveDrawer == HomeDrawer.Performance && ProcessCores.IsOpen
        ? ProcessCores.Status : pageStatus.GetValueOrDefault(ActiveDrawer);

    private void NotifyPageHeader()
    {
        OnPropertyChanged(nameof(DrawerSubtitle));
        OnPropertyChanged(nameof(DrawerShowsReadyDot));
        OnPropertyChanged(nameof(DrawerNotice));
        OnPropertyChanged(nameof(HasDrawerNotice));
    }

    // Facts on the header line that change without a new status, such as the battery level.
    private void NotifyPageHeaderIfOpen(HomeDrawer page)
    {
        if (ActiveDrawer == page) OnPropertyChanged(nameof(DrawerSubtitle));
    }

    /// <summary>What needs the user on the open page; empty when nothing does.</summary>
    public string DrawerNotice => OpenPageStatus is { Kind: PageStatusKind.Attention } status
        ? UiTextCatalog.Translate(status.Text, SelectedUiLanguageCode) : "";

    public bool HasDrawerNotice => DrawerNotice.Length > 0;

    /// <summary>A green dot before the header line: this page shows what the machine itself reported.</summary>
    public bool DrawerShowsReadyDot => ActiveDrawer switch
    {
        HomeDrawer.LiquidCooling => IsLiquidCoolingConnected && !HasDrawerNotice,
        HomeDrawer.GpuOutput or HomeDrawer.Lighting or HomeDrawer.Keyboard or HomeDrawer.Battery or HomeDrawer.DisplayColor =>
            pageStatus[ActiveDrawer].Kind is PageStatusKind.Ready or PageStatusKind.Done,
        _ => false
    };

    public string DrawerSubtitle => ActiveDrawer switch
    {
        HomeDrawer.Performance when ProcessCores.IsOpen => ProcessCores.Status.Kind is PageStatusKind.Done
            ? ProcessCores.Status.Text : Localized("让程序只在选中的核心上运行"),
        // Both follow the mode, so they always name it.
        HomeDrawer.Performance => pageStatus[ActiveDrawer].Kind is PageStatusKind.Done
            ? Localized(CustomPerformanceStatusText) : Facts(CurrentFanProfileLabel, PerformanceApplyHintText),
        HomeDrawer.Fan => pageStatus[ActiveDrawer].Kind is PageStatusKind.Done
            ? Localized(FanStatusText) : Facts(CurrentFanProfileLabel, IsCustomProfileSelected ? "调整后自动应用" : "仅供参考"),
        HomeDrawer.PerformanceMonitor => Localized("独立小窗 · 只读 · 不注入游戏"),
        HomeDrawer.Other => Localized("定时关机与强冷"),
        HomeDrawer.MoreProfiles => Localized("适用于所有性能档位"),
        HomeDrawer.Announcements => Localized("版本、更新和反馈"),
        HomeDrawer.None or HomeDrawer.Settings => Localized("常规、界面与故障排查"),
        var page when pageStatus[page].Kind is PageStatusKind.Waiting or PageStatusKind.Done => Localized(pageStatus[page].Text),
        // While a notice is up the line keeps the facts: the notice says what is wrong.
        HomeDrawer.GpuOutput => gpuOutputState is not { } state ? Localized("状态未知")
            : Localized(state.IsPendingRestart ? $"重启后切换到{GpuModeLabel(state.Mode)}" : $"当前：{GpuModeLabel(state.Mode)}"),
        HomeDrawer.LiquidCooling => Localized(LiquidCoolingConnectionStatusText),
        HomeDrawer.Battery => BatteryFacts,
        HomeDrawer.DisplayColor => CurrentDisplayRefreshRateHz > 0
            ? Facts(DisplayResolutionText, CurrentDisplayRefreshRateText) : Localized("状态未知"),
        HomeDrawer.Lighting when !HasDrawerNotice => Localized(LightingStatusText),
        _ => Localized(HasDrawerNotice ? "部分状态未确认" : "状态已读取")
    };

    private string BatteryFacts => HomeBatteryText == HomeSystemStatus.NoBattery
        ? Localized(HomeBatteryText)
        : $"{Localized("当前电量")} {(HomeBatteryText == HomeSystemStatus.Unknown && BatteryPercent is { } percent ? $"{percent}%" : HomeBatteryText)}{Localized(HomeBatterySupplyText)}";

    private string Localized(string text) => UiTextCatalog.Translate(text, SelectedUiLanguageCode);

    private string Facts(params string[] facts) => string.Join(" · ", facts.Where(fact => fact.Length > 0).Select(Localized));
}
