using System.Text.RegularExpressions;

namespace RevoHelper.App.Presentation;

/// <summary>Exact UI copy plus bounded, anchored templates; unknown native errors and user names stay untouched.</summary>
public static class UiTextCatalog
{
    private static readonly IReadOnlyDictionary<string, string> English = BuildCatalog();
    public static bool HasTranslation(string text) => English.ContainsKey(text);
    public static string Translate(string text, string? language)
    {
        if (LocalizedUiCopy.NormalizeLanguageCode(language) != "en-US" || string.IsNullOrEmpty(text)) return text;
        if (English.TryGetValue(text, out var translated)) return translated;
        if (text.Length > 8192 || !text.Any(character => character is >= '\u4e00' and <= '\u9fff')) return text;
        foreach (var rule in Templates)
        {
            try
            {
                if (rule.TryTranslate(text) is { } result) return result;
            }
            catch (RegexMatchTimeoutException) { return text; }
        }
        return text;
    }

    // A lighting zone, switch or toggle label followed by one of these fixed endings.
    private static readonly IReadOnlyDictionary<string, string> ZoneEndings = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["已开启并回读确认。"] = " turned on and verified.",
        ["已关闭并回读确认。"] = " turned off and verified.",
        ["电源写入后未得到目标状态回读。"] = ": power was sent, but the readback did not confirm it.",
        ["未返回当前配置，无法建立可见的开启状态。"] = " did not report its settings, so it could not be turned on visibly.",
        ["灯效已发送，但最终开启状态未得到回读确认。"] = ": effect sent, but the readback did not confirm that it is on.",
        ["命令已发送；仅确认电源已开启，灯效与颜色未回报，请观察实体灯。"] = ": command sent; only power on was confirmed. Effect and color are not reported, so check the light itself.",
        ["命令已发送；仅确认电源已关闭，灯效与颜色未回报，请观察实体灯。"] = ": command sent; only power off was confirmed. Effect and color are not reported, so check the light itself.",
        ["灯效已应用并回读确认。"] = ": effect applied and verified.",
        ["命令已发送，但回读未匹配目标状态，未确认生效。"] = ": command sent, but the readback did not match; not confirmed.",
        ["已保留最新选择，等待应用。"] = ": keeping your latest choice until it applies.",
        ["已保留最新选择，等待应用；上一条反馈不会覆盖编辑值。"] = ": keeping your latest choice until it applies; earlier feedback will not replace it."
    };

    private static readonly IReadOnlyDictionary<string, string> LabelEndings = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["已开启并回读确认。"] = " turned on and verified.",
        ["已关闭并回读确认。"] = " turned off and verified.",
        ["已启用并回读确认。"] = " enabled and verified.",
        ["已禁用并回读确认。"] = " disabled and verified.",
        ["当前已开启，已同步显示。"] = " is already on; the switch now shows it.",
        ["当前已关闭，已同步显示。"] = " is already off; the switch now shows it.",
        ["当前已启用，已同步显示。"] = " is already enabled; the switch now shows it.",
        ["当前已禁用，已同步显示。"] = " is already disabled; the switch now shows it.",
        ["写入后未得到目标状态回读。"] = " change was sent, but the readback did not confirm it.",
        ["命令已发送，但设备状态接口未返回该项，无法确认实际状态。"] = ": command sent, but the device status did not include it; the actual state is unconfirmed.",
        ["命令已发送，但 OEM 状态未返回该项，无法确认实际状态。"] = ": command sent, but the OEM status did not include it; the actual state is unconfirmed."
    };

    private const string Zone = "(键盘背光|海岸灯带|LOGO 灯|水冷灯)";

    private static string Alternation(IEnumerable<string> endings) =>
        string.Join("|", endings.OrderByDescending(ending => ending.Length).Select(Regex.Escape));

    private static readonly TranslationRule[] Templates =
    [
        PrefixedRule("电源暂停后的恢复未确认；不会自动重启限充。", @"([\s\S]*)$", m => "Restoration after the power pause is not confirmed; charge limiting will not restart automatically. " + TranslateKnown(m.Groups[1].Value)),
        PrefixedRule("限充自动恢复未确认，保持关闭且不自动重试。", @"([\s\S]*)$", m => "Automatic charge-limit resumption is not confirmed; remaining off without automatic retries. " + TranslateKnown(m.Groups[1].Value)),
        PrefixedRule("限充已安全停止，不自动重启。", @"([\s\S]*)$", m => "Charge limiting stopped safely and will not restart automatically. " + TranslateKnown(m.Groups[1].Value)),
        Rule(@"^(限充操作失败|停止限充失败|恢复限充失败)：(.+)$", m => (m.Groups[1].Value switch
        {
            "限充操作失败" => "Charge-limit operation failed",
            "停止限充失败" => "Stopping charge limiting failed",
            _ => "Restoring charge limiting failed"
        }) + ": " + TranslateKnown(m.Groups[2].Value)),
        Rule(@"^(启用|停止|恢复)实验性限充失败：(.+)$", m => (m.Groups[1].Value switch { "启用" => "Enabling", "停止" => "Stopping", _ => "Restoring" }) + " experimental charge limiting failed: " + Translate(m.Groups[2].Value, "en-US")),
        PrefixedRule("实验性限充未完成：", @"(.+)$", m => "Experimental charge limiting did not complete: " + Translate(m.Groups[1].Value, "en-US")),
        PrefixedRule("实验已停止，监护正在复核恢复：", @"(.+)$", m => "The experiment stopped; the guardian is checking restoration: " + Translate(m.Groups[1].Value, "en-US")),
        PrefixedRule("限充未启用：", @"(.+)$", m => "Charge limit not enabled: " + TranslateKnown(m.Groups[1].Value)),
        PrefixedRule("限充已停止，已恢复原值。", @"(.*)$", m => "Charge limit stopped; original values restored. " + TranslateKnown(m.Groups[1].Value)),
        PrefixedRule("限充已停止，恢复未确认；固件计时到期后会自行恢复正常充电（通常约 30 分钟，最长 3 天）。", @"(.*)$", m => "Charge limit stopped; restoration unconfirmed. The firmware returns to normal charging by itself when its countdown runs out (usually about 30 minutes, at most 3 days). " + TranslateKnown(m.Groups[1].Value)),
        PrefixedRule("固件的保持计时已在使用（0x", @"([0-9A-F]{4})）；不接管。$", m => "The firmware hold countdown is already in use (0x" + m.Groups[1].Value + "); it will not be taken over."),
        PrefixedRule("固件当前不执行保持功能（", @"(.+)）。$", m => "The firmware is not running its hold feature right now (" + m.Groups[1].Value + ")."),
        PrefixedRule("原始状态0x", @"([0-9A-F]{4})已改变（当前0x([0-9A-F]{2})）；不接管已有设置。$", m => "Original state 0x" + m.Groups[1].Value + " changed (now 0x" + m.Groups[2].Value + "); existing settings will not be taken over."),
        PrefixedRule("部分状态读取失败，已保留已确认状态：", @"(.+)$", m => "Some statuses could not be read; confirmed values were preserved: " + TranslateStatusDetails(m.Groups[1].Value)),
        PrefixedRule("部分状态未读取：", @"(.+)$", m => "Some statuses were not read: " + TranslateStatusDetails(m.Groups[1].Value)),
        Rule(@"^(按键与设备状态|电源与电池状态|按键状态|设备开关状态|键盘灯光状态|电池保护状态|电源设置状态|快捷设置状态|充电上限状态)读取失败：(.+)$", m => TranslateKnown(m.Groups[1].Value) + " could not be read: " + TranslateStatusDetails(m.Groups[2].Value)),
        Rule(@"^(按键状态|设备开关状态|键盘灯光状态|电池保护状态|电源设置状态|快捷设置状态|充电上限状态)未返回可识别状态。$", m => TranslateKnown(m.Groups[1].Value) + " did not return a recognized status."),
        PrefixedRule("未运行：", @"(.+)\n启动后会自动匹配该程序。$", m => $"Not running: {m.Groups[1].Value}\nIt will be matched when it starts."),
        PrefixedRule("正在测量：", @"([^\n]+?)(（最近使用的程序）)?\n([\s\S]+)$", m =>
            $"Measuring: {m.Groups[1].Value}{(m.Groups[2].Success ? " (the program used last)" : "")}\n{TranslateKnown(m.Groups[3].Value)}"),
        PrefixedRule("已设置为", @"(.+)，尚未生效 · 请点“重启”，关机再开机可能不生效$", m => $"Set to {TranslateKnown(m.Groups[1].Value)}, not active yet · Choose Restart; shutting down and powering on may not apply it"),
        PrefixedRule("已写入并回读验证：", @"(.+)；请点“重启”生效，关机再开机可能不生效。$", m => $"Saved and verified: {TranslateKnown(m.Groups[1].Value)}. Choose Restart to apply it; shutting down and powering on may not."),
        PrefixedRule("当前：", @"(.+) · 更改后需要重启生效$", m => $"Current: {TranslateKnown(m.Groups[1].Value)} · Restart after changing"),
        PrefixedRule("当前：", @"(.+)$", m => "Current: " + TranslateKnown(m.Groups[1].Value)),
        PrefixedRule("状态：", @"(.+)$", m => "Status: " + TranslateKnown(m.Groups[1].Value)),
        PrefixedRule("上一次切换还没完成，完成后切换到", @"(.+)…$", m => $"Switching to {TranslateKnown(m.Groups[1].Value)} after the current switch…"),
        PrefixedRule("限充正在启动或切换，完成后切换到", @"(.+)…$", m => $"Switching to {TranslateKnown(m.Groups[1].Value)} once the charge limit is ready…"),
        Rule(@"^限充 (\d+)%$", m => $"Limit {m.Groups[1].Value}%"),
        Rule(@"^(\d{2}:\d{2}) 关机$", m => "Off at " + m.Groups[1].Value),
        PrefixedRule("重启后切换到", @"(.+)$", m => TranslateKnown(m.Groups[1].Value) + " after a restart"),
        PrefixedRule("已载入：", @"(.+)$", m => "Loaded: " + m.Groups[1].Value),
        Rule(@"^([\s\S]+) · 无法回读实际值，请重新读取。$", m => TranslateKnown(m.Groups[1].Value) + " · The actual value could not be read back; read it again."),
        PrefixedRule("添加：", @"(.+)$", m => "Added: " + m.Groups[1].Value),
        PrefixedRule("上次选择：", @"(.+)$", m => "Last selected: " + TranslateKnown(m.Groups[1].Value)),
        Rule(@"^(\d+) 秒$", m => m.Groups[1].Value + " s"),
        Rule(@"^(\d+) 分钟?$", m => m.Groups[1].Value + " min"),
        Rule(@"^(\d+) 小时$", m => m.Groups[1].Value + " h"),
        Rule(@"^(\d+) 核 · (\d+) 线程$", m => $"{m.Groups[1].Value} cores · {m.Groups[2].Value} threads"),
        Rule(@"^([\d.]+) (GB|MB) 显存$", m => $"{m.Groups[1].Value} {m.Groups[2].Value} VRAM"),
        // The power supply after the battery level on the home page, drawn smaller than the level.
        Rule(@"^ · (接电|充电中|电池供电)$", m => " · " + m.Groups[1].Value switch
        {
            "接电" => "Plugged in",
            "充电中" => "Charging",
            _ => "On battery"
        }),
        // "Draw" rather than "Discharging": the longer word leaves the bars too short to read.
        Rule(@"^ · 放电 ([\d.]+) W$", m => $" · Draw {m.Groups[1].Value} W"),
        PrefixedRule("水冷箱 · 尾号 ", @"([0-9A-F:]+)$", m => "Cooler · " + m.Groups[1].Value),
        Rule(@"^(.+) · 固件 (.+) · 仪表(正常|异常)$", m => $"{TranslateKnown(m.Groups[1].Value)} · Firmware {m.Groups[2].Value} · Meter {(m.Groups[3].Value == "正常" ? "normal" : "fault")}"),
        Rule(@"^(.+) · 风扇曲线仅供参考$", m => $"{TranslateKnown(m.Groups[1].Value)} · Reference fan curve"),
        PrefixedRule("已载入 ", @"(.+)；确认参数后点击应用并回读。$", m => $"Loaded {m.Groups[1].Value}. Check the settings, then apply."),
        PrefixedRule("已导出 ", @"(.+)。$", m => $"Exported {m.Groups[1].Value}."),
        PrefixedRule("已恢复 ", @"(.+)；打开灯光页后可显式应用。$", m => $"Restored {m.Groups[1].Value}. Open Lighting to apply it."),
        Rule(@"^已观察 (\d+) 分钟 · 空闲 (\d+)%（需要 5 分钟、90% 以上）$", m => $"Observed {m.Groups[1].Value} min · Idle {m.Groups[2].Value}% (needs 5 min and 90%)"),
        Rule(@"^(\d{2}:\d{2}) 已自动切到办公模式，原来是(.+)。$", m => $"{m.Groups[1].Value} Switched to Office automatically; it was {Translate(m.Groups[2].Value, "en-US")}."),
        Rule(@"^(\d{2}:\d{2}) 自动切换没有成功：([\s\S]*)$", m => $"{m.Groups[1].Value} The automatic switch did not succeed: {Translate(m.Groups[2].Value, "en-US")}"),
        PrefixedRule("电脑空闲，已自动切到办公模式；原来是", @"(.+)。$", m => $"Idle: switched to Office automatically; it was {Translate(m.Groups[1].Value, "en-US")}."),
        PrefixedRule("观察窗口：", @"(.+) / 600 秒 · 空闲 (.+)%$", m => $"Observation: {m.Groups[1].Value} / 600 s · Idle {m.Groups[2].Value}%"),
        PrefixedRule("已保存 ", @"(.+)%；当前屏幕空间不足，暂按 (.+)% 显示。$", m => $"Saved {m.Groups[1].Value}%; using {m.Groups[2].Value}% to fit this screen."),
        PrefixedRule("自定义模式 ", @"(\d+)$", m => "Custom " + m.Groups[1].Value),
        PrefixedRule("只读传感器 · 更新于 ", @"(.+)$", m => "Read-only sensors · Updated " + m.Groups[1].Value),
        PrefixedRule("自定义方案 ", @"(\d+) 已切换 · 当前仅本地编辑$", m => $"Custom preset {m.Groups[1].Value} selected · Local draft only"),
        PrefixedRule("已只读加载 ", @"(\d+) 个 OEM 功耗档案$", m => $"Read {m.Groups[1].Value} OEM power profiles"),
        Rule(@"^(键盘背光|海岸灯带|LOGO 灯|水冷灯)：调整后自动应用，仅控制当前分区。$", m => TranslateKnown(m.Groups[1].Value) + ": Changes apply to this zone only."),
        Rule(@"^(键盘背光|海岸灯带|LOGO 灯|水冷灯)已通过 GCU 状态事件同步。$", m => TranslateKnown(m.Groups[1].Value) + " synchronized through GCU."),
        Rule(@"^(键盘背光|海岸灯带|LOGO 灯|水冷灯)灯效已确认；([亮度速方向颜色、]+)未回读确认，请以实际灯光为准。$", m =>
            $"{TranslateKnown(m.Groups[1].Value)} effect confirmed. {m.Groups[2].Value.Replace("亮度", "brightness").Replace("速度", "speed").Replace("方向", "direction").Replace("颜色", "color").Replace("、", ", ")} not confirmed by readback; check the actual light."),
        PrefixedRule("已发现 ", @"(\d+) 个灯光分区；调整后自动应用。$", m => $"{m.Groups[1].Value} lighting zones · Changes apply automatically"),
        PrefixedRule("发现 ", @"(\d+) 个兼容水冷设备，请选择后连接。$", m => $"Found {m.Groups[1].Value} compatible coolers. Select one to connect."),
        PrefixedRule("GCU 配置回读 · PL1 ", @"(.+) W · PL2 (.+) W · Boost (.+)$", m => $"GCU readback · PL1 {m.Groups[1].Value} W · PL2 {m.Groups[2].Value} W · Boost {m.Groups[3].Value}"),
        PrefixedRule("GCU 配置回读 · ", @"(.+) · PL1 (.+) W（(启用|未启用)） · PL2 (.+) W（(启用|未启用)）$", m => $"GCU readback · {m.Groups[1].Value} · PL1 {m.Groups[2].Value} W ({TranslateKnown(m.Groups[3].Value)}) · PL2 {m.Groups[4].Value} W ({TranslateKnown(m.Groups[5].Value)})"),
        PrefixedRule("OEM 固件预设 · GCU 配置回显 PL1 ", @"(.+) W（(启用|未启用)） / PL2 (.+) W（(启用|未启用)）· 非实际硬件 PL$", m => $"OEM preset · Reported PL1 {m.Groups[1].Value} W ({TranslateKnown(m.Groups[2].Value)}) / PL2 {m.Groups[3].Value} W ({TranslateKnown(m.Groups[4].Value)}) · Not measured hardware limits"),
        PrefixedRule("频率回读 · C0 ", @"(.+) · C1 (.+) · C2 (.+) MHz$", m => $"Frequency readback · C0 {m.Groups[1].Value} · C1 {m.Groups[2].Value} · C2 {m.Groups[3].Value} MHz"),
        PrefixedRule("频率回读 · P 核 ", @"(.+) · E 核 (.+)$", m => $"Frequency readback · P-cores {m.Groups[1].Value.Replace("不限", "no limit")} · E-cores {m.Groups[2].Value.Replace("不限", "no limit")}"),
        PrefixedRule("频率回读 · ", @"(\d+ MHz|不限)$", m => $"Frequency readback · {m.Groups[1].Value.Replace("不限", "no limit")}"),
        PrefixedRule("频率回读 · 接电 C0 ", @"(.+) · C1 (.+) · C2 (.+) MHz · 电池 C0 (.+) · C1 (.+) · C2 (.+) MHz$", m => $"Frequency readback · AC C0 {m.Groups[1].Value} · C1 {m.Groups[2].Value} · C2 {m.Groups[3].Value} MHz · Battery C0 {m.Groups[4].Value} · C1 {m.Groups[5].Value} · C2 {m.Groups[6].Value} MHz"),
        PrefixedRule("已应用并回读 · PL1 ", @"(.+) W / PL2 (.+) W · (.+)$", m => $"Applied and verified · PL1 {m.Groups[1].Value} W / PL2 {m.Groups[2].Value} W · {m.Groups[3].Value}"),
        PrefixedRule("已应用并回读 Boost · ", @"(.+)；OEM 预设 PL 未改动$", m => $"Boost applied and verified · {m.Groups[1].Value}; OEM power limits unchanged"),
        PrefixedRule("GPU 频率偏移已回读确认：核心 ", @"(.+) MHz，显存 (.+) MHz。$", m => $"GPU offsets verified: core {m.Groups[1].Value} MHz, memory {m.Groups[2].Value} MHz."),
        PrefixedRule("可尝试范围：核心 ", @"(.+)～(.+) MHz；显存 (.+)～(.+) MHz。(.*)$", m => $"Available offsets: core {m.Groups[1].Value} to {m.Groups[2].Value} MHz; memory {m.Groups[3].Value} to {m.Groups[4].Value} MHz. {TranslateKnown(m.Groups[5].Value)}"),
        Rule(@"^(.+) · 高级参数只读$", m => TranslateKnown(m.Groups[1].Value) + " · Advanced settings (read-only)"),
        // V1.0.5: runtime status lines of the lighting, power, display and cooler pages.
        Rule($@"^{Zone}({Alternation(ZoneEndings.Keys)})$", m => TranslateKnown(m.Groups[1].Value) + ZoneEndings[m.Groups[2].Value]),
        Rule($@"^{Zone}当前已关闭；颜色 (#[0-9A-Fa-f]{{6}}) 与灯效参数已保存，打开后自动应用。$", m => $"{TranslateKnown(m.Groups[1].Value)} is off; color {m.Groups[2].Value} and effect settings are saved and apply when it turns on."),
        Rule($@"^{Zone}已选择 (#[0-9A-Fa-f]{{6}})；等待自动应用。$", m => $"{TranslateKnown(m.Groups[1].Value)}: {m.Groups[2].Value}, applying…"),
        Rule($@"^{Zone}已保存 (#[0-9A-Fa-f]{{6}})；打开后自动应用。$", m => $"{TranslateKnown(m.Groups[1].Value)}: {m.Groups[2].Value} saved; it applies when the zone turns on."),
        Rule($@"^未从官方状态主题发现{Zone}，未发送命令。$", m => $"{TranslateKnown(m.Groups[1].Value)} was not found in the OEM status; no command was sent."),
        Rule($@"^当前{Zone}不支持 (\w+) 灯效。$", m => $"{TranslateKnown(m.Groups[1].Value)} does not support the {m.Groups[2].Value} effect."),
        Rule($@"^切换{Zone}失败：([\s\S]+)$", m => $"Switching {TranslateKnown(m.Groups[1].Value)} failed: {Translate(m.Groups[2].Value, "en-US")}"),
        Rule(@"^(.+)键盘方案已应用并回读。$", m => $"{TranslateKnown(m.Groups[1].Value)} keyboard preset applied and verified."),
        Rule(@"^(.+)没有可应用的已发现分区。$", m => $"{TranslateKnown(m.Groups[1].Value)}: no discovered zone can use it."),
        PrefixedRule("键盘与灯带自动熄灯档位 ", @"(.+) 已回读确认。$", m => $"Keyboard and light-bar sleep timer set to {Translate(m.Groups[1].Value, "en-US")} and verified."),
        PrefixedRule("休眠命令已发送，但官方状态仍为 ", @"(\d+)，未确认生效。$", m => $"Sleep timer sent, but the OEM status still reads {m.Groups[1].Value}; not confirmed."),
        PrefixedRule("电源与电池状态已读取 · 当前电量 ", @"(\d+)%$", m => $"Power and battery status read · Battery {m.Groups[1].Value}%"),
        PrefixedRule("深度睡眠已开启（", @"(\d+) 分钟）并回读确认。$", m => $"Deep sleep on ({m.Groups[1].Value} min) and verified."),
        PrefixedRule("充电上限已设为 ", @"(\d+)% 并从 OEM 状态回读确认。$", m => $"Charge limit set to {m.Groups[1].Value}% and verified through OEM status."),
        PrefixedRule("充电上限写入后回读为 ", @"(\d+)%，未达到 (\d+)%。$", m => $"The charge limit reads {m.Groups[1].Value}% after writing, not {m.Groups[2].Value}%."),
        PrefixedRule("色彩管理已开启，", @"(.+) 色域已回读确认。$", m => $"Color management on; {TranslateKnown(m.Groups[1].Value)} preset verified."),
        PrefixedRule("色彩管理与 ", @"(.+) 色域命令已提交，官方 ICC 校准流程仍在处理。$", m => $"Color management and {TranslateKnown(m.Groups[1].Value)} preset sent; the OEM ICC calibration is still running."),
        PrefixedRule("色彩管理应用失败：", @"(.+)。$", m => $"Color management failed: {m.Groups[1].Value}."),
        Rule(@"^(.+) 色域已应用并回读确认。$", m => $"{TranslateKnown(m.Groups[1].Value)} color preset applied and verified."),
        Rule(@"^(.+) 色域命令已提交，官方 ICC 校准流程仍在处理。$", m => $"{TranslateKnown(m.Groups[1].Value)} color preset sent; the OEM ICC calibration is still running."),
        Rule(@"^(.+) 色域应用失败：(.+)。$", m => $"{TranslateKnown(m.Groups[1].Value)} color preset failed: {m.Groups[2].Value}."),
        PrefixedRule("正在写入并回读：", @"(.+)$", m => "Applying and verifying: " + TranslateKnown(m.Groups[1].Value)),
        PrefixedRule("当前已经是 ", @"(\d+) Hz。$", m => $"Already at {m.Groups[1].Value} Hz."),
        PrefixedRule("当前显示路径未提供 ", @"(\d+) Hz，未更改显示设置。$", m => $"This display path does not offer {m.Groups[1].Value} Hz; display settings were not changed."),
        PrefixedRule("当前机型未确认支持", @"(.+)，没有写入硬件。$", m => $"{TranslateKnown(m.Groups[1].Value)} is not confirmed for this model; nothing was written."),
        PrefixedRule("当前已经是", @"(.+)。$", m => $"{TranslateKnown(m.Groups[1].Value)} is already active."),
        PrefixedRule("已应用并回读：PL1 ", @"(.+) W / PL2 (.+) W。$", m => $"Applied and verified: PL1 {m.Groups[1].Value} W / PL2 {m.Groups[2].Value} W."),
        Rule(@"^(设置定时关机失败|取消定时关机失败)（退出码 (-?\d+)）([\s\S]*)$", m => $"{TranslateKnown(m.Groups[1].Value)} (exit code {m.Groups[2].Value}){m.Groups[3].Value}"),
        PrefixedRule("驱动生效上限 ", @"([\d.]+) W，显卡最大 ([\d.]+) W。$", m => $"Driver limit in effect: {m.Groups[1].Value} W; GPU maximum: {m.Groups[2].Value} W."),
        PrefixedRule("最近读数：", @"(功耗可用|功耗缺失) · (温度可用（(?:CPU 传感器|官方服务|系统温区)）|温度缺失)$",
            m => $"Latest readings: {TranslateKnown(m.Groups[1].Value)} · {TranslateKnown(m.Groups[2].Value)}"),
        Rule(@"^(简短报告|完整报告|AMD 基准报告|AMD 调校后报告) · (\d+) 字$", m => $"{TranslateKnown(m.Groups[1].Value)} · {m.Groups[2].Value} characters"),
        // AMD Curve Optimizer Beta. Steps use a typographic minus (U+2212).
        Rule(@"^(\u2212?\d+) 步$", m => $"{m.Groups[1].Value} steps"),
        PrefixedRule("未在 AMD 笔记本上实测。当前请求 ", @"(\u2212?\d+) 步。可能死机、重启或丢失未保存的数据。请先保存工作。$",
            m => $"Not tested on an AMD laptop yet. This requests {m.Groups[1].Value} steps. The system may freeze or restart, and unsaved data may be lost. Save your work first."),
        PrefixedRule("上次核对 ", @"(\d+)/(\d+) 核返回 (\u2212?\d+) 步 (\d{2}:\d{2})(（之后状态可能已变化，需重新读取）)?$",
            m => $"Last check: {m.Groups[1].Value}/{m.Groups[2].Value} cores returned {m.Groups[3].Value} steps at {m.Groups[4].Value}" + AmdCurveStale(m.Groups[5])),
        PrefixedRule("上次核对：各核心返回的值不同 ", @"(\d{2}:\d{2})(（之后状态可能已变化，需重新读取）)?$",
            m => $"Last check: the cores returned different values at {m.Groups[1].Value}" + AmdCurveStale(m.Groups[2])),
        PrefixedRule("所有核心已返回 ", @"(\u2212?\d+) 步，当前已是该值，未发送。$",
            m => $"All cores already return {m.Groups[1].Value} steps; nothing was sent."),
        PrefixedRule("已核对零偏移：", @"(\d+)/(\d+) 核两轮均返回 0 步。不代表已恢复 BIOS 原来的曲线。$",
            m => $"Zero offset checked: {m.Groups[1].Value}/{m.Groups[2].Value} cores returned 0 steps in both rounds. This does not mean the BIOS curve is back."),
        PrefixedRule("已核对：", @"(\d+)/(\d+) 核两轮均返回 (\u2212?\d+) 步。只确认处理器返回的步数，不代表实际降压或稳定。$",
            m => $"Checked: {m.Groups[1].Value}/{m.Groups[2].Value} cores returned {m.Groups[3].Value} steps in both rounds. This only confirms the steps the processor reports, not a lower voltage or stability."),
        PrefixedRule("已请求零偏移，但只有 ", @"(\d+)/(\d+) 核两轮返回 0 步，恢复未确认。未自动重试。$",
            m => $"Zero offset requested, but only {m.Groups[1].Value}/{m.Groups[2].Value} cores returned 0 steps in both rounds. Not confirmed; nothing was retried."),
        PrefixedRule("零偏移请求的发送结果不明，", @"(\d+)/(\d+) 核两轮返回 0 步，恢复未确认。未重发。$",
            m => $"The zero-offset request may not have been sent; {m.Groups[1].Value}/{m.Groups[2].Value} cores returned 0 steps in both rounds. Not confirmed; nothing was resent."),
        PrefixedRule("发送结果不明：", @"(\d+)/(\d+) 核两轮返回 (\u2212?\d+) 步。未重发，请先读取当前值。$",
            m => $"Send result unknown: {m.Groups[1].Value}/{m.Groups[2].Value} cores returned {m.Groups[3].Value} steps in both rounds. Nothing was resent; read the current value first."),
        PrefixedRule("已接收，未核对：", @"(\d+)/(\d+) 核两轮返回 (\u2212?\d+) 步。未重发，请先读取当前值。$",
            m => $"Accepted, not confirmed: {m.Groups[1].Value}/{m.Groups[2].Value} cores returned {m.Groups[3].Value} steps in both rounds. Nothing was resent; read the current value first."),
        Rule(@"^(\d+)/(\d+) 核返回 (\u2212?\d+) 步。$",
            m => $"{m.Groups[1].Value}/{m.Groups[2].Value} cores returned {m.Groups[3].Value} steps."),
        Rule(@"^(\d+)/(\d+) 核返回可辨认且两轮一致的读数，结果未确认。$",
            m => $"{m.Groups[1].Value}/{m.Groups[2].Value} cores returned readable values that matched in both rounds. Not confirmed."),
        Rule(@"^([\s\S]+) 部分状态未读取：([\s\S]+)$", m => Translate(m.Groups[1].Value, "en-US") + " Some statuses were not read: " + TranslateStatusDetails(m.Groups[2].Value)),
        Rule($@"^(.+)({Alternation(LabelEndings.Keys)})$", m => TranslateKnown(m.Groups[1].Value) + LabelEndings[m.Groups[2].Value]),
        // Last: a known prefix before "：" or " · ", followed by a native detail that stays as reported.
        Rule(@"^[\s\S]+$", m => TranslatePrefixed(m.Value))
    ];

    private static string TranslatePrefixed(string text)
    {
        foreach (var separator in new[] { "：", " · " })
        {
            var index = text.IndexOf(separator, StringComparison.Ordinal);
            if (index is < 2 or > 60 || !English.TryGetValue(text[..index], out var prefix)) continue;
            return prefix + (separator == "：" ? ": " : " · ") + Translate(text[(index + separator.Length)..], "en-US");
        }
        return text;
    }

    private static string TranslateKnown(string text) => English.TryGetValue(text, out var translated) ? translated : text;
    private static string AmdCurveStale(Group group) =>
        group.Success ? " (the state may have changed since; read again)" : string.Empty;
    private static string TranslateStatusDetails(string text) =>
        string.Join("; ", text.Split('；').Select(part => Translate(part, "en-US")));

    private static TranslationRule Rule(string pattern, Func<Match, string> format) => new("", pattern, format);

    private static TranslationRule PrefixedRule(string prefix, string suffixPattern, Func<Match, string> format) =>
        new(prefix, "^" + Regex.Escape(prefix) + suffixPattern, format);

    private sealed class TranslationRule(string prefix, string pattern, Func<Match, string> format)
    {
        // A matcher can retain substantial tables. Build it only for text that can use this rule.
        private readonly Lazy<Regex> matcher = new(() =>
            new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100)));

        public string? TryTranslate(string text)
        {
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) return null;
            var match = matcher.Value.Match(text);
            return match.Success ? format(match) : null;
        }
    }

    private static IReadOnlyDictionary<string, string> BuildCatalog()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in Copy.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.TrimEnd('\r');
            var separator = line.IndexOf('\t');
            if (separator > 0) result.Add(line[..separator], line[(separator + 1)..]);
        }
        return result;
    }

    private const string Copy = """
请先确认原值恢复，不接管待恢复的限充会话。	Confirm restoration of the original values first; a pending charge-limit session will not be taken over.
限充仍在恢复，请等待完成后再选择档位。	Charge limiting is still restoring; wait until it finishes before selecting a limit.
请接通电源后手动启用限充；未启用的会话不会自动开始。	Connect AC before enabling charge limiting manually; a session that has not been enabled will not start automatically.
限充启用未确认，保持关闭；不会自动重试，请检查恢复状态。	Charge-limit enabling is not confirmed; remaining off without automatic retries. Check restoration status.
启用前电源状态已变化；未启用新的限充会话。	Power state changed before enabling; no new charge-limit session was enabled.
底层未确认目标限充会话已启用。	The underlying controller did not confirm that the requested charge-limit session was enabled.
已请求关闭限充，正在确认原值恢复。	Charge-limit shutdown was requested; confirming restoration of the original values.
电源已断开，限充未启用。	AC is disconnected; charge limiting is not enabled.
无法核对电源状态，保持关闭；不会自动重启限充。	Power state could not be checked; remaining off. Charge limiting will not restart automatically.
旧限充会话恢复尚未确认，不并行启用新会话。	Restoration of the previous charge-limit session is not confirmed; no new session will be enabled in parallel.
限充开关保持开启；正在安全暂停并恢复原值，完成后等待电源，不代表正在限制充电。	The charge switch remains on; safely pausing and restoring the original values, then waiting for power. Charging is not necessarily being limited.
限充开关保持开启；已安全暂停，等待电源稳定后恢复，并非正在限制充电。	The charge switch remains on; safely paused, waiting for stable power before resuming. Charging is not currently being limited.
限充开关保持开启；已安全暂停，等待重新接通电源，并非正在限制充电。	The charge switch remains on; safely paused, waiting for AC to reconnect. Charging is not currently being limited.
程序退出，限充已关闭并请求恢复原值。	The app is exiting; charge limiting is off and restoration of the original values was requested.
供电状态处理未完成，停止限充并保留恢复记录。	Power-state handling did not complete; stop charge limiting and retain the recovery record.
限充未连接；默认关闭。	Charge limiting is not connected; off by default.
正在应用限充，尚未确认生效。	Applying charge limiting; effectiveness has not been confirmed.
真正退出程序，独立监护继续恢复限充原值。	Actually exiting the app; the independent guardian continues restoring the original charge-limit state.
已开启：100% 不限制，按原生策略充电；未保持平台覆盖。	Enabled: 100% sets no charge limit and follows the native charging policy; no platform override is held.
限充已关闭；100% 透传模式没有平台覆盖需要恢复。	Charge limiting is off; 100% pass-through has no platform override to restore.
正在停止限充并恢复原值。	Stopping charge limiting and restoring the original values.
恢复未确认；请先使用恢复按钮，不继续启用或换档。	Restoration is not confirmed. Use Restore first; do not enable or change the limit.
限充已关闭，已有实验限制已恢复；按原生策略充电。	Charge limiting is off and the previous experimental limit has been restored; charging follows the native policy.
换档前恢复未确认；保持关闭并先恢复原值。	Restoration before changing the limit is not confirmed; remain off and restore the original values first.
存在待恢复记录，不启用新的充电档位。	A pending recovery record exists; no new charge-limit setting will be enabled.
旧限充会话尚未恢复；不启用排队的新档位。	The previous charge-limit session has not been restored; the queued setting will not be enabled.
关闭后的原值恢复尚未确认。	Restoration of the original values after switching off is not confirmed.
恢复操作结束，但原值仍未确认。	The restoration operation ended, but the original values are still not confirmed.
原值恢复尚未确认；请先使用恢复按钮。	Restoration of the original values is not confirmed; use Restore first.
水冷意外断开；10分钟内每3秒尝试重连同一设备。	Liquid cooling disconnected unexpectedly; retry connecting to the same device every 3 seconds for up to 10 minutes.
水冷已自动重连。	Liquid cooling reconnected automatically.
水冷重连等待已超过10分钟；请手动连接。	Liquid-cooling reconnection has waited more than 10 minutes; connect manually.
水冷重连已取消。	Liquid-cooling reconnection was cancelled.
水冷自动连接已取消。	Automatic liquid-cooling connection was cancelled.
实验性限充未连接；默认关闭。	Experimental charge limiting is not connected; off by default.
默认关闭；仅手动启用。本功能会覆盖平台状态。	Off by default; enable manually only. This feature overrides the platform state.
发现未确认恢复的实验会话。请先使用恢复按钮，不自动启用。	An experimental session has unconfirmed restoration. Use Restore first; it will not be enabled automatically.
正在启动独立监护并检查控制接口。	Starting the independent guardian and checking the control interface.
正在检查控制接口与原值；尚未确认生效。	Checking the control interface and original values; effectiveness has not been confirmed.
正在停止实验性限充并恢复原值。	Stopping experimental charge limiting and restoring the original values.
正在核对旧会话并恢复原值。	Checking the previous session and restoring the original values.
没有需要恢复的实验会话；保持关闭。	No experimental session needs restoration; remaining off.
实验未启用，原值未改动。	The experiment was not enabled; original values were not changed.
实验性限充运行中：已达上限，当前未充电。	Experimental charge limiting is active: the limit is reached and the battery is not charging.
实验性限充运行中：低于上限，正在充电。	Experimental charge limiting is active: below the limit and charging.
实验性限充运行中：等待充电状态确认。	Experimental charge limiting is active: waiting for charging status confirmation.
工作进程已尝试恢复，监护正在复核。	The worker attempted restoration; the guardian is checking it.
实验性限充已停止；平台、阈值和缓存观察已恢复，不能排除全部持久化副作用。	Experimental charge limiting stopped; the platform, threshold and observed cache match their original values. Persistent side effects cannot be ruled out.
平台与实时阈值已恢复；固件缓存尚未确认一致，未写入缓存。	The platform and live threshold have been restored; the firmware cache has not been confirmed to match, and was not written.
恢复尚未确认。请勿再次启用，保留诊断日志并使用恢复按钮。	Restoration is not confirmed. Do not enable again. Keep the diagnostic logs and use Restore.
恢复尚未确认；独立监护可能仍在处理，请勿再次启用。	Restoration is not confirmed; the independent guardian may still be working. Do not enable again.
独立监护已退出，但恢复尚未确认。请使用恢复按钮。	The independent guardian exited, but restoration is not confirmed. Use Restore.
状态监测异常，已请求停止；请核对恢复。	Status monitoring failed and stop was requested; check restoration.
启用未完成，已请求恢复；请检查状态或使用恢复按钮。	Enabling did not complete and restoration was requested; check the status or use Restore.
先恢复上一会话；不会接管未知原值。	Restore the previous session first; unknown original values will not be taken over.
独立监护未启动，未确认启用。	The independent guardian did not start; enabling is not confirmed.
监护启动超时，已请求停止；请检查恢复状态。	The guardian start timed out and stop was requested; check restoration status.
原监护或工作进程仍在恢复，不并行写入。	The original guardian or worker is still restoring; no parallel writes will be made.
请先恢复原生工作站养护档及原始阈值；不强制接管。	Restore the native workstation care profile and original threshold first; they will not be forcibly taken over.
请连接电源并确认电池状态有效后，再手动启用。	Connect AC and confirm a valid battery state before enabling manually.
平台或阈值被外部改变；停止实验，不反复覆盖。	The platform or threshold changed externally; stop the experiment without repeatedly overwriting it.
已断开电源或电池状态无效，尝试恢复原值。	AC is disconnected or battery state is invalid; attempting to restore the original values.
相关状态在启用前改变；不写入。	Related state changed before enabling; no writes will be made.
启用期间收到停止请求。	A stop request was received while enabling.
监测中断或系统刚恢复，停止实验并恢复原值。	Monitoring was interrupted or the system just resumed; stop the experiment and restore the original values.
固件限充门控未开启，停止实验。	The firmware charge-limit gate is not enabled; stop the experiment.
阈值读取失败或格式改变。	The threshold could not be read or its format changed.
阈值由其他程序改变，不覆盖。	Another program changed the threshold; it will not be overwritten.
平台状态由其他程序改变，不覆盖。	Another program changed the platform state; it will not be overwritten.
阈值所有权已改变，不覆盖。	Threshold ownership changed; it will not be overwritten.
工作进程未及时退出，监护正在恢复；不能保证WMI provider已取消迟到调用。	The worker did not exit promptly and the guardian is restoring; cancellation of late WMI provider calls is not guaranteed.
无法确认工作进程已结束；不并行发起恢复。	Worker exit is not confirmed; no parallel restoration will be started.
界面或独立监护已退出，停止实验并恢复。	The UI or independent guardian exited; stop the experiment and restore.
另一个限充实验或恢复仍在运行。	Another charge-limit experiment or restoration is still running.
安静	Quiet
安装 / 修复	Install / repair
按键开关设置	Key controls
办公→最佳能效，平衡/自定义→平衡，狂暴→最佳性能	Office: efficiency; Balanced/Custom: balanced; Turbo: performance
保存为我的方案	Save my preset
背景不透明度	Background opacity
冰海呼吸	Ice breathing
每个档位各自保存开关和数值。默认对所有核心使用同一个上限，同时写入当前电源方案 AC / DC 的处理器 Class 0、Class 1 与 Class 2。滑条最右一格是“不限”：本档不设上限，只撤销 RevoHelper 自己设的上限。处理器有大小核时，可以打开“分别限制 P 核与 E 核”分开设置。仅在本次 RevoHelper 会话持有，退出或异常恢复时还原；部分固件仍可能忽略。	Each profile keeps its own switch and value. Uses one cap for all cores by default, written to processor classes 0, 1 and 2 on AC and battery in the current power plan. The last notch on the slider is “No limit”: the profile sets no cap and only removes one RevoHelper set. On processors with P- and E-cores, turn on “Separate P-core and E-core limits” to set them apart. Held only for this session and restored on exit. Some firmware may ignore it.
仅在处理器同时有性能核（P 核）和能效核（E 核）时显示，核心类型以 Windows 报告为准。打开后两类核心各用一个上限，比如只压低 P 核来换取更低的温度和噪音；关闭后恢复为同一个上限。这个选择随当前档位保存。上限为“不限”时不能分开设置。	Shown only when the processor has performance cores (P-cores) and efficiency cores (E-cores), as reported by Windows. When on, each type gets its own cap, for example a lower P-core cap for less heat and noise; when off, one cap covers all cores again. This choice is saved with the current profile. Not available while the cap is set to no limit.
不限	No limit
频率回读 · 正在更新	Frequency readback · updating
频率回读 · 未确认	Frequency readback · unconfirmed
已打开频率限制，当前为“不限”，未写入任何设置；选择数值后才会生效。	Frequency limit on, set to no limit: nothing was written. It applies once you pick a value.
已打开频率限制，当前为“不限”，未写入任何设置；但设置保存失败，重启后不会保留。	Frequency limit on, set to no limit: nothing was written. Saving the settings failed, so this is not kept after a restart.
没有本程序设置的频率上限。	No frequency limit set by this app.
橙色 #FF7000	Orange #FF7000
纯核显模式	iGPU only
此灯效使用固定配色，色块仅供预览。	This effect has fixed colors. The swatch is a preview only.
此水冷灯效使用固定颜色，不能自选配色。	This cooling effect uses fixed colors.
当前显示器	Current display
当前状态为注水模式	Priming is active
导出方案	Export preset
导入 .revolight.json 键盘方案	Import a .revolight.json keyboard preset
灯带	Light bar
灯效	Effect
电源	Power
调整后自动应用	Changes apply automatically
顶部居中	Top center
底部居中	Bottom center
定时关机	Scheduled shutdown
动态节能	Dynamic power saving
说明	Help
可同时降低 CPU 功耗和温度	May also reduce CPU power use and temperature
空闲时切到办公模式	Switch to Office when idle
刚开始观察（需要 5 分钟、90% 以上）	Just started (needs 5 min and 90%)
鼠标键盘 5 分钟没动、CPU 也空闲时自动切换	After 5 minutes without mouse or keyboard input, with the CPU idle too
默认关闭。最近 5 分钟里至少 90% 的时间没有检测到高负载，才算空闲；检测到高负载，或前台程序全屏时，不会切换。每次离开只切一次，回来后不会自动切回原来的档位。	Off by default. Idle means no heavy load was seen for at least 90% of the last 5 minutes. It does not switch while a heavy load is seen or the program in front is full screen. It switches once each time you leave, and does not switch back when you return.
独立	Discrete
独立监控小窗 · 不注入游戏	Floating monitor · No game injection
独显直连	dGPU only
读取并控制官方键盘背光	View and control keyboard lighting
读取官方水冷连接与控制状态	View cooling connection and controls
断开	Disconnect
分区即时编辑	Live zone editing
更安静	Quieter
工作站模式	Workstation
功耗由官方预设管理	Power is managed by the OEM preset
关闭	Off
关机或休眠时为兼容设备保留 USB 供电	Keep USB power available when shut down or hibernating
官方协议与状态回读均使用秒值；选择后自动应用，切换灯效不会改动此项。	Sleep time is in seconds. Changes apply automatically and are kept when switching effects.
游戏已启动时，直接选游戏窗口，避免选到启动器。	If your game is running, pick its window to avoid selecting the launcher.
选择窗口…	Pick window…
选择文件…	Pick file…
正在运行的窗口	Open windows
刷新列表	Refresh
返回	Back
正在读取窗口…	Looking for windows…
没有找到窗口。请先打开游戏，再刷新列表。	No windows found. Open the game, then refresh the list.
点击窗口即可选择。窗口标题仅在这里显示，不会保存。	Select a window. Titles are shown here only and are never saved.
暂时无法读取窗口，请刷新列表。	Could not list windows. Try refreshing the list.
无法读取这个窗口的程序。请刷新列表，或直接选择程序文件。	Could not identify this window’s program. Refresh the list or pick its file.
帧率采集意外退出，正在重试…	Frame capture stopped unexpectedly. Retrying…
帧率采集意外退出，已重试两次。请关闭小窗后再开启。	Frame capture stopped again after two retries. Turn the monitor off and back on.
帧率采集无法启动。请查看诊断报告。	Frame capture could not start. Check the diagnostic report.
帧率采集通信异常。请关闭小窗后再开启。	Lost contact with frame capture. Turn the monitor off and back on.
核心频率偏移	Core clock offset
红色 #FF0000	Red #FF0000
黄色 #FFFF00	Yellow #FFFF00
恢复 OEM 读取值并立即应用	Restore and apply OEM values
恢复该档位原厂默认曲线	Restore the profile's factory curve
恢复机器默认灯光，不会应用下方自选参数。	Restore factory lighting without applying the editor values below.
恢复所选服务	Restore selected services
混合输出	Hybrid
集成	Integrated
检查状态	Check status
键盘	Keyboard
键盘背光总开关	Keyboard lighting power
默认背光	Default backlight
默认方向	Default direction
从左到右	Left to right
从右到左	Right to left
从下到上	Bottom to top
从上到下	Top to bottom
接入电源适配器后自动启动设备	Start the laptop when AC power is connected
仅供大致参考。用户可在风扇曲线上微调想要的噪音表现，改进温度控制。笔记本的低噪音、高性能与低温度几乎构成不可能三角。使用水冷（设备支持时）、空调冷气环境或风压式散热器等辅助散热手段，通常可以提升整机解热能力，并同时改善噪音控制、性能释放与温度表现。	A rough guide, not a benchmark. Noise, performance and temperature are a trade-off. A custom fan curve or better external cooling may improve the balance.
静夜微光	Quiet night
均衡	Balanced
均衡模式	Balanced
不安装也会在登录后自动连接水冷；但安装该小组件后开机登录前就能连上。	The cooler connects after sign-in even without this; install the helper to connect before sign-in.
开始倒计时	Start countdown
切换可能需要几秒，请稍候	Switching can take a few seconds.
可能改写功耗策略；可临时停止或恢复，不会修改开机启动类型。	May change power policy. Temporary stop/restore does not change its startup type.
可能无法调节超过机械革命官方预设的功耗 PL 值。例如平衡模式默认最高 85 W，该限制无法被突破，但可以向下调整。若想尝试自定义调整，请使用狂暴模式，或在自定义模式方案中细调。	OEM presets can impose power ceilings, such as 85 W in Balanced mode. Lower limits may work; use Turbo or Custom for more control.
蓝色 #5267FF	Blue #5267FF
连接	Connect
亮度	Brightness
绿色 #24D66A	Green #24D66A
每 0.5% 转速变化的延迟，范围 0–5000 ms，步长 100 ms。	Delay for each 0.5% fan-speed change: 0–5000 ms in 100 ms steps.
面向长期连接电源的固定工作场景。	For a laptop usually connected to AC power.
默认七色	Default rainbow
判定与恢复规则	When it limits and restores
其它工具	Other tools
强冷	Full-speed fans
切换后请点“重启”才会生效；开着快速启动时，关机再开机不会生效。请先保存工作，RevoHelper 不会自动重启。	Choose Restart to apply the change; with Fast Startup on, shutting down and powering on does not apply it. Save your work first. RevoHelper will not restart automatically.
关机期间保持限充；下次打开 RevoHelper 时自动接续。	The limit stays applied while the laptop is off; RevoHelper carries on the next time it starts.
正在启动限充并检查固件。	Starting the charge limit and checking the firmware.
限充运行中：低于上限，正在充电。	Charge limit running: below the limit, charging.
限充运行中：已达上限，当前未充电。	Charge limit running: limit reached, not charging.
关机期间保持限充，最多 3 天。	The limit stays applied through the shutdown, for up to 3 days.
限充运行中：已请求停充，等待固件响应。	Charge limit running: hold requested, waiting for the firmware.
已开启：100% 不限制，按原生策略充电。	On: 100% sets no limit; charging follows the native policy.
限充已关闭；按原生策略充电。	Charge limit off; charging follows the native policy.
限充已关闭；恢复未确认，固件计时到期后会自行恢复正常充电（通常约 30 分钟，最长 3 天）。	Charge limit off; restoration unconfirmed. The firmware returns to normal charging by itself when its countdown runs out (usually about 30 minutes, at most 3 days).
关机：低于上限，正在恢复原值。	Shutting down below the limit; putting the original values back.
旧版限充仍在生效，请先恢复原值。	The earlier limit method is still applied; restore the original values first.
另一个限充会话或恢复仍在运行。	Another charge-limit session or restoration is still running.
无法启动限充进程。	Could not start the charge-limit process.
限充进程未能启动。	The charge-limit process did not start.
限充进程已退出。	The charge-limit process has exited.
限充启动超时。	Starting the charge limit timed out.
找不到 RevoHelper 程序文件现在的位置，它可能已被移动或删除。请退出 RevoHelper，再从程序文件所在的位置重新打开。	Cannot find where the RevoHelper program file is now; it may have been moved or deleted. Exit RevoHelper and open it again from where the file is.
RevoHelper 程序文件已被移到回收站。请退出 RevoHelper，再从保留的程序文件重新打开。	The RevoHelper program file was moved to the Recycle Bin. Exit RevoHelper and open it again from a copy you keep.
已断开电源或电池状态无效，停止并恢复。	Power was disconnected or the battery state is invalid; stopping and restoring.
平台状态被改变，停止并恢复。	The platform state changed; stopping and restoring.
固件计时出现意外数值，停止并恢复。	The firmware countdown shows an unexpected value; stopping and restoring.
切换显卡输出后需重启电脑。请先保存工作；RevoHelper 不会自动重启。	Changing GPU output requires a restart. Save your work; RevoHelper will not restart automatically.
青蓝色 #00B0FF	Cyan #00B0FF
取消关机	Cancel shutdown
散热策略档位调节	Cooling strategy
扫描	Scan
色彩管理	Color management
设备正在执行固定注水与排气流程，期间不可取消或切换其他水冷操作。	A fixed priming and air-purge sequence is running. Other cooling controls are unavailable until it finishes.
设置后会回读确认系统启动项。	The Windows startup entry is checked after saving.
深度睡眠	Deep sleep
剩余时间	Time remaining
使用官方背光电源控制。	Uses the OEM lighting power control.
始终置顶	Always on top
收起	Close panel
手动指定	Manual
刷新率	Refresh rate
水泵设定	Pump setting
水冷灯	Cooler light
水冷箱风扇设定	Cooler fan setting
按所选时长进入深度睡眠	Enter deep sleep after the selected time
速度	Speed
添加程序…	Add program…
停止所选服务	Stop selected services
图形	Graphics
内存	Memory
电池	Battery
未检测到电池	No battery
处理器报告的核心电压。Intel 处理器报告的是请求电压（VID，读不到整体值时取最高的核心），实际供电电压需另行测量。	Core voltage reported by the processor. Intel processors report the voltage they request (VID; the highest core when there is no overall value), so the actual supply voltage needs a separate measurement.
显卡驱动报告的核心电压。	Core voltage reported by the graphics driver.
显存频率偏移	Memory clock offset
显示设置	Display settings
显示样式	Appearance
小窗位置	Monitor position
性能监控	Performance monitor
需先在本页成功连接并记住设备，开机时也要开启水冷箱电源。安装仅创建 RevoHelper 的 SYSTEM 启动任务，不停止或禁用官方服务；移除保留日志。任务已安装不等于蓝牙连接已成功，请冷启动测试。	First connect and remember the device here, and keep it powered on during startup. Installation only creates RevoHelper's SYSTEM task; OEM services are unchanged. Removing it keeps logs. Test a cold boot to confirm the connection.
颜色	Color
耀世流光	Rainbow flow
移除	Remove
移除记录	Remove record
优先续航，适合经常依靠电池供电。	For longer battery runtime when frequently unplugged.
由机械革命 GCU 返回兼容水冷设备，不按具体笔记本型号硬编码	Compatible coolers are reported by GCU, not selected from a laptop-model list
右上	Top right
右下	Bottom right
与运行中关闭独显的“核显省电”不同。	This differs from disabling the dGPU temporarily while Windows is running.
预计关机	Shutdown at
运行方向	Direction
运行中	Running
在续航能力和电池寿命之间取得平衡。	Balances battery runtime and battery lifespan.
暂停并恢复原限制	Pause and restore limit
长效模式	Battery life
重设	Reset
紫色 #9A45FF	Purple #9A45FF
字号	Font size
自动跟随	Automatic
自动刷新率	Automatic refresh rate
最大	Max
最近 10 分钟至少 90% 空闲时，临时限制至 3 GHz	Temporarily cap at 3 GHz after 10 minutes with at least 90% idle time
左上	Top left
左下	Bottom left
Copilot 键	Copilot key
CPU 风扇	CPU fan
CPU 高级性能菜单	CPU advanced controls
CPU 温度墙	CPU temperature limit
Default 保持系统和显示器当前的默认色彩行为。	Default keeps the current system and display color behavior.
Fn 功能键	Fn function keys
Fn 组合 / F1–F12	Fn combinations / F1–F12
FPS 来源	FPS source
GPU 风扇	GPU fan
Mini LED 局部调光	Mini LED local dimming
RevoHelper可以与官方控制台共存，不会停用或禁用它们。GCUBridge、GCUService 与 OSD 热键后台必须继续运行。	RevoHelper can coexist with the OEM console without stopping or disabling it. GCUBridge, GCUService and OSD hotkey services must keep running.
Win 键	Windows key
Windows 电源模式跟随	Follow Windows power mode
分别限制 P 核与 E 核	Separate P-core and E-core limits
P 核	P-cores
E 核	E-cores
XtuService、dptftcs 与 ipfsvc 属于 Intel 平台服务，不是机械革命控制台。	XtuService, dptftcs and ipfsvc are Intel platform services, not the MECHREVO console.
监控字号	Monitor font size
锁定监控小窗位置	Lock monitor position
显示内容	Readings
帧率	Frames
温度	Temp
占用	Usage
功耗	Power
频率	Clock
硬件检测信息	Hardware readings
已用	Used
%占比	% used
排布	Layout
横排	One row
双行	Two rows
竖排	Column
开启 1% Low 后，FPS 显示为“100 | 96”：竖线右边是最近 10 秒里最慢 1% 帧的帧率，越接近左边越流畅；刚开始的几秒显示“—”。	With 1% Low on, the FPS reads like "100 | 96": the number after the bar is the frame rate of the slowest 1% of frames in the last 10 seconds. The closer it is to the first number, the smoother. It shows "—" for the first few seconds.
一项都没勾选时，小窗只显示“未选择显示内容”。	With nothing ticked, the monitor only shows "No readings selected".
最小	Smallest
较小	Smaller
小	Small
中	Medium
大	Large
浅色	Light
深色	Dark
主题	Theme
界面字号	Interface text size
正在运行	Running
正在启动	Starting
正在停止	Stopping
正在继续	Resuming
正在暂停	Pausing
已暂停	Paused
状态不可用	Status unavailable
所选服务已恢复运行，并已重新检测状态。	The selected services are running; their states have been rechecked.
所选服务已停止，并已重新检测状态。	The selected services have stopped; their states have been rechecked.
未运行	Not running
未连接	Disconnected
官方报告已连接，蓝牙未确认	Connected (OEM), Bluetooth unconfirmed
连接状态未确认	Connection unconfirmed
水冷连接状态未确认，未发送连接命令。	The cooler's connection state is unconfirmed; no connect command was sent.
GCU 未返回水冷连接状态，未发送连接命令。	GCU did not report the cooler's connection; no connect command was sent.
断开未完成，水冷仍处于连接状态。	Disconnect did not complete; the cooler is still connected.
水冷已断开。	Cooler disconnected.
断开结果未确认，自动连接已暂停；之后在本页手动连接即可恢复。	Disconnect not confirmed. Automatic connection is paused; connect manually on this page to resume it.
官方报告已连接，蓝牙链路未确认。	The OEM reports a connection. The Bluetooth link is unconfirmed.
水冷状态未确认。	The cooler status could not be confirmed.
连接过程被中断，请检查水冷状态。	Connection was interrupted. Check the cooler status.
水冷设备或控制状态已改变，未继续连接。	The cooler or its control state changed. Connection stopped.
Windows 与官方服务均报告水冷已连接。	Windows and the OEM service both report the cooler connected.
未确认原设备已断开或仍可控制，未继续连接。	Could not confirm disconnection and control of the original cooler. Reconnection stopped.
已请求连接，Windows 尚未确认蓝牙链路。	Connection requested. Windows has not confirmed the Bluetooth link.
已连接	Connected
已停止	Stopped
已开启	On
已关闭	Off
状态未知	Unknown
未设置	Not set
即将关机	Shutting down soon
启用	Enabled
未启用	Disabled
尚未选择	Not selected yet
办公模式	Office
平衡模式	Balanced
性能模式	Performance
狂暴模式	Turbo
狂暴模式 · 高能	Turbo · High
狂暴模式 · 静音	Turbo · Quiet
自定义模式	Custom
未知模式	Unknown profile
键盘背光	Keyboard backlight
海岸灯带	Light bar
当前自定义模式可以调整功耗。	Power limits can be edited in this Custom profile.
当前模式可以调整 CPU 功耗，调整后会检查是否生效。	CPU power limits can be edited and will be verified after applying.
当前模式的功耗由官方预设管理，显示的数值仅供参考，不能调整。	Power limits are managed by the OEM preset; these values are read-only.
Windows 处理器策略或 OEM 功耗控制后端已确认可用。	Windows CPU policy or OEM power control is available.
尚未确认可用的处理器控制后端。	No compatible CPU control backend has been verified.
正在探测当前设备是否支持此功能。	Checking whether this device supports the feature.
重新检测	Recheck
设备与功能状态	Device and feature status
按键与设备状态	Keyboard and device status
电源与电池状态	Power and battery status
按键状态	Keyboard status
设备开关状态	Device switch status
键盘灯光状态	Keyboard lighting status
电池保护状态	Battery protection status
电源设置状态	Power settings status
快捷设置状态	Shortcut settings status
充电上限状态	Charge limit status
正在检测…	Checking…
当前控制接口尚未确认支持该狂暴子策略；未发送指令。	This Turbo sub-strategy has not been confirmed by the control interface; no command was sent.
尚未收到可用档位信息；基础档位仍可手动尝试。	Mode information has not been reported; basic modes can still be tried manually.
尚未收到此功能的运行时证据。	Runtime evidence for this feature has not been reported.
正在重新检测设备与官方控制组件…	Rechecking the device and OEM control components…
正在检测设备与档位，请稍候；无需重复点击。	Checking the device and modes. Please wait; no need to click again.
设备身份尚未识别成功；请重新检测，不代表机型不支持。	Device identity could not be confirmed. Recheck; this does not mean the model is unsupported.
当前设备未识别为机械革命，暂不开放 OEM 控制。	This device was not identified as MECHREVO. OEM controls remain disabled.
官方控制组件未确认完整；请确认官方控制台及其服务可用后重新检测。	Required OEM components have not all been confirmed. Check the official control center and its services, then recheck.
已识别官方控制组件，尚未收到可用档位；请确认服务连接后重新检测。	OEM components were found, but no available modes have been reported. Check the service connection, then recheck.
尚未收到此档位的可用证据；可以重新检测，暂不代表机型不支持。	This mode has not been confirmed yet. Recheck; this does not mean the model is unsupported.
自定义档位或风扇控制尚未确认，曲线仅供查看。	Custom mode or fan control has not been confirmed. The curve is read-only.
已通过当前设备的运行时探测。	Verified on this device.
控制链存在，但尚未收到此功能的运行时证据。	A control interface is present, but support is not yet verified.
当前设备未确认支持此功能。	This feature has not been verified on this device.
本地草稿有效 · PL1 不高于 PL2	Draft valid · PL1 does not exceed PL2
数值无效 · 请检查 5–250 W 范围与 PL1 / PL2 顺序	Invalid values · Check the 5–250 W range and PL1 / PL2 order
正在初始化设备状态…	Initializing device status…
等待读取官方风扇表	Waiting for the fan table
等待读取当前显卡输出模式	Waiting for GPU output mode
等待读取当前 Windows 频率上限	Waiting for the Windows frequency limit
选择服务后可临时停止或恢复运行。	Select a service to temporarily stop or restore it.
等待读取灯光设备能力。	Waiting for lighting capabilities.
等待读取官方按键与背光状态。	Waiting for key and backlight status.
等待读取官方水冷状态。	Waiting for cooling status.
等待读取官方电池保护状态。	Waiting for battery protection status.
等待读取	Waiting for a reading
打开性能调整后读取当前 OEM 模式的高级参数。	Open Performance to read the current profile's advanced settings.
等待读取强冷状态。	Waiting for full-speed fan status.
等待读取 GCU 控制通道状态。	Waiting for the GCU connection status.
OEM 功耗档案暂未读取 · 当前仅保留本地草稿	OEM power profile not yet read · Showing the local draft
开启小窗后才会测量帧率。	Frames are measured once the monitor is on.
请先添加并选择一个程序；没有目标时 FPS 显示为“—”。	Add and select a program first. Without a target, FPS shows “—”.
正在启动帧率采集…	Starting frame capture…
显示程序提交的帧率；插帧后的帧数可能不同。	Shows application-presented frames; frame-generation results may differ.
帧率暂不可用，硬件读数不受影响。	FPS is unavailable; hardware readings are unaffected.
目标程序已退出，等待读取新的前台程序。	The target exited. Waiting for a new foreground program.
没有收到它的画面，FPS 显示“—”。	No frames from it yet, so FPS shows “—”.
没有收到它的画面，FPS 显示“—”；打开游戏后会自动改测游戏。	No frames from it yet, so FPS shows “—”. Once a game is open, the game is measured instead.
还没有可以测量的程序，FPS 显示“—”；打开游戏后会自动开始。	Nothing to measure yet, so FPS shows “—”. It starts by itself once a game is open.
动态节能尚未连接。	Dynamic power saving is not connected.
动态节能未启用。	Dynamic power saving is off.
当前临时上限：3 GHz（不提高已有更低限制）	Temporary limit: 3 GHz (does not raise an existing lower limit)
尚无开机连接记录。	No startup connection record yet.
RevoHelper可以与官方控制台共存，不会停用或禁用它们	RevoHelper can coexist with the OEM console without stopping or disabling it.
设置保存失败 · 未修改现有状态	Settings could not be saved · Existing settings unchanged
自动刷新率已开启：DC 使用最低刷新率，AC 恢复偏好刷新率。	Automatic refresh rate is on: lowest rate on battery, preferred rate on AC.
自动刷新率已关闭。	Automatic refresh rate is off.
我的灯光方案已保存；可继续导出为 .revolight.json 分享。	Your lighting preset was saved. Export it as .revolight.json to share.
当前方案的风扇设置待读取，请重新打开风扇调整。	Fan settings have not been read. Reopen Fan control.
曲线校验未通过 · 请检查递增关系与末端 100%	Invalid curve · Check increasing values and the final 100% point
本机未开放核心负偏移。	Negative core offsets are unavailable on this device.
偏移范围待读取；负值仅在 OEM 支持时可用。	Waiting for offset limits. Negative values require OEM support.
添加需要监控的程序	Add a program to monitor
可执行程序 (*.exe)|*.exe	Executable programs (*.exe)|*.exe
导入 RevoHelper 键盘灯光方案	Import a RevoHelper keyboard preset
导出 RevoHelper 键盘灯光方案	Export a RevoHelper keyboard preset
RevoHelper 键盘灯光方案 (*.revolight.json)|*.revolight.json|JSON 文件 (*.json)|*.json	RevoHelper keyboard preset (*.revolight.json)|*.revolight.json|JSON files (*.json)|*.json
RevoHelper 键盘灯光方案 (*.revolight.json)|*.revolight.json	RevoHelper keyboard preset (*.revolight.json)|*.revolight.json
关闭窗口	Close
窗口缩放	Window scale
单色静态	Static
呼吸	Breathing
波浪	Wave
彩虹	Rainbow
单点亮	Reactive
涟漪	Ripple
雨滴	Raindrop
七彩跑马	Color marquee
烟火	Fireworks
极光	Aurora
游戏	Game
冲击	Impact
流星	Meteor
多彩	Colorful
旋转	Rotate
LOGO 灯	Logo light
已启用随 Windows 启动	Start with Windows enabled
已关闭随 Windows 启动	Start with Windows disabled
界面预览已切换 · 未向硬件发送指令	Preview changed · No hardware commands sent
正在切换整机档位并等待 GCU 回读…	Switching profile and waiting for GCU confirmation…
档位已切换，正在复查 Windows 频率策略…	Profile changed; checking Windows frequency policy…
已同步显示当前 OEM 档位；未向硬件追加写入。	Current OEM profile synchronized; no extra hardware writes.
已同步当前 OEM 档位，正在核对对应的 Windows 频率策略…	OEM profile synchronized; checking its Windows frequency policy…
OEM 档位与对应的 Windows 频率策略已同步。	OEM profile and Windows frequency policy are synchronized.
检测到上一档位遗留的频率限制，已按当前 OEM 档位恢复。	Removed a leftover frequency limit from the previous profile.
只读传感器暂不可用 · 将自动重试	Sensor readings unavailable · Retrying automatically
已读取当前方案的风扇设置	Current profile's fan settings read
已读取官方风扇设置	OEM fan settings read
已读取官方风扇曲线 · 当前控制器不可用	Fan curve read · Writing is unavailable
已读取风扇曲线 · 调整后自动应用	Fan curve read · Changes apply automatically
已读取风扇曲线 · 官方预设仅供参考	Fan curve read · OEM preset is reference-only
已恢复该档位原厂默认曲线 · 未写入硬件	Factory curve restored to the draft · No hardware writes
请切换到自定义模式后调整风扇。	Switch to Custom mode to adjust the fans.
请切换到自定义模式后恢复默认曲线。	Switch to Custom mode to restore the fan curve.
狂暴 · 静音策略预览 · 未向硬件发送指令	Turbo Quiet preview · No hardware commands sent
狂暴 · 高能策略预览 · 未向硬件发送指令	Turbo High preview · No hardware commands sent
已恢复当前档位 OEM 功耗读取值 · 未写入硬件	OEM power values restored to the draft · No hardware writes
官方灯光控制通道未接入。	OEM lighting control is unavailable.
官方快捷控制通道未接入。	OEM quick controls are unavailable.
未能读取触摸板当前状态，未发送命令，以免把开关切反。请稍后重试。	Could not read the touchpad's current state, so nothing was sent, to avoid switching it the wrong way. Please try again shortly.
Windows 通用开关与官方按键状态已读取。	Windows switches and OEM key status read.
强冷运行中，风扇保持最大转速。	Full-speed cooling is on.
强冷已关闭，风扇由当前 OEM 档位管理。	Full-speed cooling is off; the current OEM profile controls the fans.
当前机型未返回强冷支持状态。	Full-speed cooling is not verified on this model.
当前控制链未提供强冷接口。	Full-speed fan control is unavailable.
风扇抽拉面板已展开 · 正在等待读取	Fan panel open · Waiting for readings
风扇曲线已读取 · 当前控制器不可用	Fan curve read · Writing is unavailable
风扇曲线已读取 · 可应用并回读确认	Fan curve read · Apply and verify changes
OEM 未返回自定义高级参数，保留当前草稿。	OEM advanced values are unavailable; the draft is kept.
OEM 当前模式未返回 GPU 高级字段；当前预设保持固件只读。	Advanced GPU values are unavailable; this OEM preset remains read-only.
已读取当前 OEM 模式的 GPU 字段，仅供参考；高级参数仅在自定义模式可调整。	GPU values read for reference. Advanced settings are editable in Custom mode only.
OEM 预设的 CPU / GPU 高级参数由固件锁定；仅在自定义模式允许调整。	OEM CPU / GPU settings are firmware-locked. Edit them in Custom mode.
命令已提交；OEM 状态尚未同步，保留本次输入值。	Command sent; waiting for OEM status. Your input is kept.
当前系统忙碌，保持原频率限制。	The system is busy; keeping the original frequency limit.
CPU 正在工作，保持原频率限制。	The CPU is busy; keeping the original frequency limit.
GPU 正在工作，保持原频率限制。	The GPU is busy; keeping the original frequency limit.
整套性能策略已应用、回读，并在 1 秒复查后保持不变。	Performance settings applied, read back and confirmed after one second.
整机档位已应用并回读。	Profile applied and verified.
整机档位与 Windows 频率策略已应用，并在延迟复查后保持一致。	Profile and Windows frequency policy applied and verified after a delay.
检测到 OEM 延迟覆盖，已重新应用 Windows 频率策略并回读确认。	OEM overwrote the delayed policy; Windows frequency settings were reapplied and verified.
外观	Appearance
水冷已连接，已读取风扇、水泵与散热策略状态。	Cooling connected; fan, pump and cooling strategy read.
未检测到连接的官方水冷设备。	No connected OEM cooler detected.
显示模式列表已刷新。	Display modes refreshed.
未收到灯光状态；请确认 GCUBridge 正在运行后重试。	No lighting status received. Check that GCUBridge is running and retry.
未安装	Not installed
已读取当前自定义方案的 CPU / GPU 高级参数。	Current Custom profile's advanced CPU / GPU settings read.
已读取高级参数；GPU 频率范围未确认，偏移调整暂不可用。	Advanced settings read; GPU offset limits are unverified, so offset controls are unavailable.
自定义 CPU / GPU 参数已写入并从 OEM 状态回读确认。	Custom CPU / GPU settings applied and verified through OEM readback.
当前 OEM 模式的 GPU 参数已写入并回读确认。	GPU settings applied and verified for the current OEM profile.
GPU 频率偏移已与 OEM 实时读数一致。	GPU offsets already match the live OEM readings.
CPU/GPU 风扇曲线与响应设置已写入并回读确认。	CPU/GPU fan curves and response settings applied and verified.
恢复命令已发送，已读取当前曲线；原厂默认值未确认。	Reset sent and current curve read; factory defaults are not yet verified.
Windows 睿频策略已应用；保留用户已有的处理器上限。	Windows boost policy applied; existing CPU limits are preserved.
没有待恢复的处理器兼容限制。	No temporary CPU compatibility limit to restore.
已恢复临时处理器兼容限制；外部修改保持不变。	Temporary CPU compatibility limit restored; external changes preserved.
核心负值须经 OEM 回读确认，部分机型会拒绝。	Negative core offsets require OEM confirmation; some models reject them.
正在通过机械革命 GCU 扫描兼容蓝牙水冷设备…	Scanning for compatible Bluetooth coolers through GCU…
暂未发现兼容水冷；请确认水冷已通电并靠近电脑，然后重新扫描。	No compatible cooler found. Check that it is powered on and nearby, then scan again.
水冷已连接，已读取设备状态。	Cooler connected and device status read.
GCU 已记住此设备，但扫描列表暂为空；可以点击连接重试。	GCU remembers this device but the scan list is empty. Try Connect again.
正在识别设备	Identifying device
正在识别处理器	Identifying processor
程序退出，独立监护继续恢复原值。	The app is exiting; the independent guardian continues restoring the original values.
遥测不可用，动态节能已暂停。	Telemetry is unavailable; dynamic power saving is paused.
供电或睡眠状态发生变化，动态节能已暂停。	Power or sleep state changed; dynamic power saving is paused.
暂未读取	Not read yet
设备识别暂不可用	Device identification unavailable
处理器识别暂不可用	Processor identification unavailable
遥测处理积压，动态节能已暂停。	Telemetry is backed up; dynamic power saving is paused.
遥测已中断，动态节能已暂停。	Telemetry stopped; dynamic power saving is paused.
程序退出，恢复原始频率限制。	The app is exiting; restoring the original frequency limit.
点击检查，读取登录前任务状态。	Select Check status to read the pre-sign-in task.
性能设置已改变，动态节能保持开启并重新观察。	Performance settings changed; dynamic power saving stays on and starts observing again.
颜色格式无效，请输入 #RRGGBB；尚未发送。	Invalid color. Enter #RRGGBB; nothing was sent.
当前键盘仅确认支持背光开关，未发送灯效、颜色或亮度配置。	This keyboard only confirmed a backlight switch; no effect, color or brightness was sent.
调整后自动应用并回读	Changes apply and verify automatically
灯区已关闭：参数仅保存，打开后自动应用	Zone is off: settings are saved and apply when it turns on
档位切换已取消，正在同步实际档位。	Profile switch cancelled; syncing the actual profile.
基础狂暴档位未确认，未应用后续策略。	Basic Turbo was not confirmed; follow-up policies were not applied.
已有更新的档位请求，跳过旧档位复查。	A newer profile request exists; skipping the check of the older one.
正在核对并恢复上次控制状态，尚未发送档位指令…	Checking and restoring the previous control state; no profile command sent yet…
正在准备切换整机档位…	Preparing to switch the profile…
供电状态变了，这次档位切换已取消，请重新选择。	Power source changed; switch cancelled. Choose again.
档位已在别处切换，这次档位切换已取消。	Profile changed elsewhere; switch cancelled.
电脑又在使用了，没有自动切换档位。	The PC is in use again; the profile was not switched automatically.
无法确认当前档位，这次档位切换已取消，请重新选择。	Couldn't confirm the current profile; switch cancelled. Choose again.
限充等待超过一分钟，这次档位切换已取消，请重新选择。	Charge limit took over a minute; switch cancelled. Choose again.
已启用水冷自动连接；登录与睡眠唤醒后会尝试连接上次设备。	Cooler auto-connect is on; the last device will be tried after sign-in and wake.
已关闭水冷自动连接；仍可在本页手动连接。	Cooler auto-connect is off; you can still connect on this page.
当前已启用	Currently on
当前未启用	Currently off
当前启动项状态无法确认	The startup state cannot be confirmed
性能调整未执行：限充正在切换或恢复，请等待完成后再调整。	Performance change not applied: charge limiting is switching or restoring. Wait until it finishes.
动态频率恢复未完成，请在更多方案中重试恢复后再调整。	Dynamic frequency restoration did not finish. Retry it in More profiles before changing settings.
本机风扇写入控制器不可用。	Fan control is unavailable on this device.
未取得完整风扇曲线与响应设置，请稍后重试。	The full fan curves and response settings were not read. Try again later.
官方控制中心	Control Center
官方 GCU 状态通道暂不可用 · 将自动重试	OEM GCU status is unavailable · Retrying automatically
OEM 功耗档案暂不可用 · 性能调整保持安全锁定	OEM power profiles unavailable · Performance changes stay locked
性能控制通道未接入	Performance control is not connected
GCU 未返回 CPU 功耗状态	GCU did not report CPU power status
已读取 Custom 的 GCU PL 配置、Boost 与频率策略	Read Custom GCU power limits, boost and frequency policy
已读取 CPU 直连 PL1 / PL2、Boost 与频率策略	Read CPU PL1 / PL2, boost and frequency policy
已读取 OEM 固件预设、Boost 与频率策略；预设 PL 不提供硬件回读	Read the OEM preset, boost and frequency policy; preset power limits have no hardware readback
水冷自动连接已关闭。	Cooler auto-connect is off.
官方水冷控制通道未接入。	OEM cooler control is not connected.
水冷自动连接当前不可执行。	Cooler auto-connect cannot run now.
断开水冷失败	Disconnecting the cooler failed
水冷连接命令失败	The cooler connect command failed
启动注水模式失败	Starting priming failed
重设水冷失败	Resetting the cooler failed
电源与电池状态已读取。	Power and battery status read.
已读取当前显示器、分辨率与可用刷新率。	Read the current display, resolution and available refresh rates.
显示器、刷新率与 OEM 显示功能状态已读取。	Display, refresh rates and OEM display features read.
显卡输出控制器未接入	GPU output control is not connected
GCU 未返回可识别的显卡输出模式	GCU did not report a recognized GPU output mode
PL1 / PL2 回读不可用	PL1 / PL2 readback unavailable
OEM 预设 PL 未写入	OEM preset power limits not written
服务状态尚未确认	Service status is not confirmed yet
保存的程序路径过长，请减少记录后重试。	The saved program list is too long. Remove some entries and try again.
请选择完整的 .exe、.game 或 .bin 程序路径。	Choose the full path to an .exe, .game or .bin program.
最多可保存 64 个程序，请先移除不需要的记录。	Up to 64 programs can be saved. Remove entries you no longer need.
定时关机仅支持 5、15、30、60 或 120 分钟。	Scheduled shutdown supports 5, 15, 30, 60 or 120 minutes.
设置定时关机失败	Setting the scheduled shutdown failed
取消定时关机失败	Cancelling the scheduled shutdown failed
没有需要恢复的临时刷新率。	No temporary refresh rate to restore.
显示设置已由其它操作更改，保留当前状态。	Display settings were changed elsewhere; keeping the current state.
原刷新率在当前路径已不可用，未强制恢复。	The original refresh rate is no longer available on this display path; it was not forced back.
内置显示器	Built-in display
显示控制会话正在结束。	The display control session is ending.
未找到内嵌的 FPS 采集组件。	The bundled FPS capture component was not found.
FPS 采集组件未能启动。	The FPS capture component did not start.
FPS 采集组件与内嵌内容不一致。	The FPS capture component differs from the bundled one.
固定的程序已退出，请重新选择。	The selected program exited. Choose it again.
当前自定义方案已切换或无法确认，已停止写入及跨方案恢复。	The custom preset changed or cannot be confirmed; writing and cross-preset restoring stopped.
当前 CPU 功耗回读不完整或无效，已停止写入及恢复。	CPU power readback is incomplete or invalid; writing and restoring stopped.
PL1 不能高于 PL2。	PL1 cannot be higher than PL2.
当前测试版尚未开放 CPU 频率上限写入。	This build does not write CPU frequency limits yet.
未取得完整 CPU 功耗回读或当前自定义方案身份，未写入。	CPU power readback or the custom preset was not fully read; nothing was written.
本次未发送功耗写入。	No power limit was sent this time.
已恢复原值。	Original values restored.
检测到外部 CPU 功耗修改，已保留当前值；未确认恢复原值。	An external CPU power change was detected and kept; restoring the original value is not confirmed.
CPU 功耗原值已恢复并回读确认。	Original CPU power limits restored and verified.
当前自定义方案已变化或未确认；未写入草稿。	The custom preset changed or is not confirmed; the draft was not written.
性能档位或自定义方案已切换，已停止本次参数写入；请重新读取状态。	The profile or custom preset changed; this write stopped. Read the status again.
OEM 未返回该参数的实时状态；未写入。	OEM did not report this setting's live state; nothing was written.
未读取到完整的 OEM GPU 功耗范围；未写入。	The OEM GPU power range was not fully read; nothing was written.
TGP 超出当前 OEM 范围，或使能状态未知；未写入。	TGP is outside the OEM range or its enable state is unknown; nothing was written.
请先开启 GPU 超性能开关，并等待读取频率偏移范围。	Turn on GPU boost first and wait for the offset range to be read.
GPU 频率偏移超出当前 OEM 可调范围；未写入。	GPU offsets are outside the OEM range; nothing was written.
开关值必须为 0 或 1；未写入。	Switch values must be 0 or 1; nothing was written.
未确认当前为自定义模式；未写入高级参数。	Custom mode is not confirmed; advanced settings were not written.
该参数已与 OEM 实时读数一致。	This setting already matches the live OEM reading.
本次单项参数已发送并由 OEM 回读确认。	Setting sent and verified through OEM readback.
驱动功率上限不可用，实际效果未确认。	The driver power limit is unavailable; the actual effect is not confirmed.
本次单项参数已发送，但 OEM 回读未匹配；未确认生效。	Setting sent, but the OEM readback did not match; not confirmed.
OEM 回读确认；NVIDIA 驱动功率上限暂不可读，实际效果未确认。	Verified by OEM readback; the NVIDIA driver power limit cannot be read, so the actual effect is not confirmed.
仅在自定义模式且 GPU 超性能开关开启时允许调整频率偏移。	Offsets can be changed only in Custom mode with GPU boost on.
GPU 频率偏移超出当前 OEM 可调范围，或未读取到范围；未写入。	GPU offsets are outside the OEM range, or the range was not read; nothing was written.
GPU 频率偏移已发送，但 OEM 回读未匹配；未确认生效。	GPU offsets sent, but the OEM readback did not match; not confirmed.
当前自定义方案已变化；未写入草稿。	The custom preset changed; the draft was not written.
CPU 温度墙必须在 70–105°C 之间。	The CPU temperature limit must be 70–105 °C.
CPU 瞬时功耗墙必须在 5–400 W 之间。	The CPU burst power limit must be 5–400 W.
GPU TGP 必须在 25–250 W 之间。	GPU TGP must be 25–250 W.
GPU 频率偏移超出安全输入范围。	GPU offsets are outside the safe input range.
强冷已经开启。	Full-speed fans are already on.
强冷已经关闭。	Full-speed fans are already off.
强冷已开启并回读确认。	Full-speed fans on and verified.
强冷已关闭并回读确认。	Full-speed fans off and verified.
强冷状态未确认，已恢复操作前状态。	Full-speed fan state not confirmed; the previous state was restored.
强冷状态未确认，恢复操作前状态也未取得一致回读。	Full-speed fan state not confirmed, and restoring the previous state was not verified either.
风扇曲线必须包含 16 个点位。	A fan curve must have 16 points.
GCU 未返回当前风扇方案名称，无法恢复原厂曲线。	GCU did not report the current fan profile, so the factory curve cannot be restored.
未确认当前自定义方案；未发送恢复命令。	The custom preset is not confirmed; no reset was sent.
当前风扇方案已变化；未恢复旧方案。	The fan profile changed; the older profile was not restored.
已发送恢复命令，但当前曲线未确认；请重新读取。	Reset sent, but the current curve is not confirmed. Read it again.
GCU 未返回当前风扇方案名称，不能安全写入。	GCU did not report the current fan profile, so it cannot be written safely.
风扇转换延迟必须位于 0–5000 ms/0.5%。	The fan response delay must be 0–5000 ms/0.5%.
未确认当前自定义方案；未写入风扇设置。	The custom preset is not confirmed; fan settings were not written.
未取得完整原厂风扇回读，已阻止写入。	The factory fan readback is incomplete; writing was blocked.
当前风扇方案已变化；未写入旧方案草稿。	The fan profile changed; the older draft was not written.
GCU 风扇回读未与目标设置收敛。	GCU fan readback did not match the target settings.
性能档位或自定义方案已切换，已停止写入；未向其它方案恢复旧曲线。	The profile or custom preset changed; writing stopped and no curve was restored to another profile.
GCU 回读未收敛到目标模式	GCU readback did not reach the target mode
狂暴子策略未收敛	Turbo strategy did not settle
自定义方案编号必须位于 1–5。	The custom preset number must be 1–5.
当前 GCU 尚未确认支持狂暴模式的高能/静音子策略。	GCU has not confirmed support for the Turbo performance/quiet strategies.
水冷设备标识不能为空。	The cooler ID cannot be empty.
机器初始默认背光只适用于键盘分区。	Factory default lighting applies only to the keyboard.
水冷灯不支持所选灯效。	The cooler light does not support this effect.
深度睡眠等待时间必须在 5–120 分钟之间。	The deep-sleep delay must be 5–120 minutes.
深度睡眠已关闭并回读确认。	Deep sleep off and verified.
深度睡眠写入后未得到目标状态回读。	The deep-sleep change was sent, but the readback did not confirm it.
充电上限必须在 50%–100% 之间。	The charge limit must be 50%–100%.
键盘背光已开启并回读确认。	Keyboard backlight on and verified.
键盘背光已关闭并回读确认。	Keyboard backlight off and verified.
键盘背光写入后未得到目标状态回读。	The keyboard backlight change was sent, but the readback did not confirm it.
水冷灯未返回当前配置，无法安全切换总开关。	The cooler light did not report its settings, so it cannot be switched safely.
灯光亮度必须为 0–4，速度必须为 1–4。	Brightness must be 0–4 and speed 1–4.
LOGO 关闭未得到回读确认。	Logo off was not confirmed by readback.
LOGO 关闭已请求，但海岸灯补偿未得到回读确认。	Logo off was requested, but turning the light bar back on was not confirmed.
LOGO 已关闭，已补发海岸灯开启命令；请以实体灯为准。	Logo is off and the light bar was turned back on; check the light itself.
LOGO 已关闭，未改动海岸灯开关。	Logo is off; the light bar switch was not changed.
灯效休眠时间不是官方支持的档位，未发送命令。	This sleep time is not an official option; nothing was sent.
键盘与灯带自动休眠已关闭并回读确认。	Keyboard and light-bar sleep timer off and verified.
休眠命令已发送，但官方状态未返回 CloseTimer，无法确认。	Sleep timer sent, but the OEM status did not report CloseTimer; not confirmed.
电池保护模式已应用并回读确认。	Battery protection applied and verified.
电池保护模式写入后未得到目标状态回读。	The battery protection change was sent, but the readback did not confirm it.
色彩管理已关闭并回读确认。	Color management off and verified.
关闭色彩管理命令已提交，官方状态仍在更新。	Color management off was sent; the OEM status is still updating.
未检测到已连接的官方水冷设备，未发送控制命令。	No connected OEM cooler detected; no command was sent.
水冷风扇策略已应用并回读确认。	Cooler fan mode applied and verified.
水冷风扇策略写入后未得到目标状态回读。	The cooler fan change was sent, but the readback did not confirm it.
水冷泵策略已应用并回读确认。	Pump mode applied and verified.
水冷泵策略写入后未得到目标状态回读。	The pump change was sent, but the readback did not confirm it.
请先选择扫描到的水冷设备。	Select a scanned cooler first.
使用 GCU 已记住的水冷设备，未改写设备记录。	Using the cooler GCU remembers; the device record was not changed.
所选设备不在本次 GCU 扫描结果中，未发送命令。	The selected device is not in this GCU scan; no command was sent.
水冷设备已选择并回读确认。	Cooler selected and verified.
设备选择写入后未得到目标状态回读。	The device selection was sent, but the readback did not confirm it.
水冷设备尚未连接，未启动注水模式。	The cooler is not connected; priming was not started.
当前水冷状态不允许控制，未启动注水模式。	The cooler cannot be controlled now; priming was not started.
当前已经处于注水模式，请等待流程自动结束。	Priming is already running. Wait for it to finish.
当前状态为注水模式，请等待流程自动结束。	Priming is running. Wait for it to finish.
注水模式命令已发送，请等待水冷设备完成固定流程。	Priming sent. Wait for the cooler to finish its routine.
当前水冷状态不允许重设，未发送命令。	The cooler cannot be reset now; no command was sent.
水冷设备记录已清除并回读确认。	Cooler record cleared and verified.
重设命令发送后，设备记录尚未清除。	Reset sent, but the device record is not cleared yet.
GCU 未返回水冷状态，未发送连接命令。	GCU did not report cooler status; no connect command was sent.
水冷设备已经连接。	The cooler is already connected.
水冷设备已经断开。	The cooler is already disconnected.
水冷正在注水，未发送连接操作命令。	The cooler is priming; no connection command was sent.
当前水冷状态不允许连接操作，未发送命令。	The cooler cannot be connected or disconnected now; no command was sent.
水冷设备已连接并回读确认。	Cooler connected and verified.
水冷设备已断开并回读确认。	Cooler disconnected and verified.
连接命令发送后未得到已连接状态。	Connect was sent, but the cooler did not report connected.
断开命令发送后未得到已断开状态。	Disconnect was sent, but the cooler did not report disconnected.
OSD 提示	OSD prompts
Fn 键	Fn key
蓝牙	Bluetooth
触摸板	Touchpad
网络摄像头	Webcam
关机 USB 供电	USB charging while off
未读取到完整的 OEM TGP 范围或使能状态；未写入。	The OEM TGP range or enable state was not fully read; nothing was written.
TGP 设置超出当前机型可尝试范围；未写入。	TGP is outside this model's range; nothing was written.
本次参数在写入前已被其它操作修改，未覆盖新的设置。	The setting changed elsewhere before writing; the newer value was kept.
原设置未改变。	The original settings did not change.
未确认恢复原值；已保留后续参数变化或停止向其它方案写入，请重新读取状态。	Restoring the original value is not confirmed; later changes were kept or writing stopped. Read the status again.
已恢复操作前本次修改的 OEM 设置。	The OEM settings changed by this operation were restored.
原有参数未改变。	The previous settings did not change.
驱动当前功率上限不可读，实际效果未确认。	The driver's current power limit cannot be read; the actual effect is not confirmed.
当前性能档位已变化，已停止写入。	The profile changed; writing stopped.
自定义方案已切换，已停止写入原方案参数。	The custom preset changed; writing to the previous preset stopped.
自定义方案已切换；未写入原方案参数。	The custom preset changed; the previous preset was not written.
请在自定义模式调整 GPU 参数。	Change GPU settings in Custom mode.
请在自定义模式开启 GPU 超性能，并等待读取实时状态。	Turn on GPU boost in Custom mode and wait for the live status.
GPU 参数或开关值无效；未写入。	Invalid GPU setting or switch value; nothing was written.
OEM 未返回本次参数的实时状态；未写入。	OEM did not report the live state of this setting; nothing was written.
GCU 性能状态回读超时，正在重连；本次操作未确认，未自动重发。	GCU performance readback timed out and is reconnecting; this operation is not confirmed and was not resent.
GCU 控制通道尚未连接，请稍后重试。	The GCU control channel is not connected yet. Try again later.
GCU 通道响应超时，正在重新连接；本次操作未确认，未自动重发。	GCU timed out and is reconnecting; this operation is not confirmed and was not resent.
睿频策略索引必须位于 0–6。	The boost policy index must be 0–6.
写入后回读不一致。	The readback after writing did not match.
恢复后回读不一致。	The readback after restoring did not match.
没有待恢复的处理器频率限制。	No processor frequency limit to restore.
已恢复 RevoHelper 会话前的处理器频率设置。	Processor frequency settings from before this RevoHelper session were restored.
解除频率上限后回读不一致，已保留恢复记录。	The readback after removing the frequency limit did not match; the recovery record was kept.
已保留损坏记录副本，并解除当前电源方案的频率上限。	A copy of the damaged record was kept and the frequency limit of the current power plan was removed.
最大处理器频率必须为 0（不限制）或 100–64000 MHz。	The maximum processor frequency must be 0 (no limit) or 100–64000 MHz.
RAPL 回读值与目标功耗不一致	RAPL readback does not match the target power
RAPL 写入后寄存器未收敛	RAPL registers did not settle after writing
PL1/PL2 必须为正数且 PL1 不高于 PL2。	PL1/PL2 must be positive, and PL1 cannot exceed PL2.
目标功耗超出当前处理器 RAPL 编码范围。	The target power is outside this processor's RAPL range.
读取灯光能力失败	Reading lighting capabilities failed
应用灯效失败	Applying the effect failed
灯光写入异常	Lighting write error
应用灯效休眠失败	Applying the sleep timer failed
灯效休眠	Sleep timer
应用灯光方案失败	Applying the lighting preset failed
保存灯光方案失败	Saving the lighting preset failed
导入灯光方案失败	Importing the lighting preset failed
导出灯光方案失败	Exporting the lighting preset failed
已保存的灯光方案无效	The saved lighting preset is invalid
恢复已保存灯光方案失败	Restoring the saved lighting preset failed
LOGO 关闭回读失败	Logo off readback failed
海岸灯补偿失败	Turning the light bar back on failed
我的灯光方案	My lighting preset
服务检测失败	Service check failed
服务恢复失败	Restoring services failed
服务停止失败	Stopping services failed
强冷切换失败	Switching full-speed fans failed
强冷状态读取失败	Reading full-speed fan status failed
读取风扇设置失败	Reading fan settings failed
风扇设置失败	Applying fan settings failed
恢复原厂风扇曲线失败	Restoring the factory fan curve failed
实时性能策略读取失败	Reading the live performance policy failed
性能策略应用异常	Performance policy error
高级参数读取失败	Reading advanced settings failed
单项参数写入失败	Applying the setting failed
高级参数写入失败	Applying advanced settings failed
GPU 频率偏移写入失败	Applying GPU offsets failed
读取水冷状态失败	Reading cooler status failed
水冷状态刷新失败	Refreshing cooler status failed
自动连接	Auto-connect
水冷自动连接失败	Cooler auto-connect failed
扫描水冷设备失败	Scanning for coolers failed
连接水冷失败	Connecting the cooler failed
读取 Windows 显示设置失败	Reading Windows display settings failed
刷新率已读取；OEM 显示功能状态读取失败	Refresh rates read; reading OEM display features failed
刷新显示模式失败	Refreshing display modes failed
系统开关切换失败	Switching the system toggle failed
电池保护切换失败	Switching battery protection failed
电源开关切换失败	Switching the power option failed
深度睡眠切换失败	Switching deep sleep failed
充电上限设置失败	Setting the charge limit failed
屏幕色彩切换失败	Switching the color preset failed
色彩管理切换失败	Switching color management failed
Mini LED 局部调光切换失败	Switching Mini LED local dimming failed
刷新率切换失败	Switching the refresh rate failed
自动刷新率已关闭，但临时状态恢复失败	Automatic refresh rate is off, but restoring the temporary state failed
自动刷新率应用失败	Applying automatic refresh rate failed
水冷风扇切换失败	Switching the cooler fan failed
水冷泵切换失败	Switching the pump failed
按键开关切换失败	Switching the key option failed
读取失败	Read failed
切换失败	Switch failed
整机档位读取失败	Reading the profile failed
已保留当前整机档位，后续策略未完全应用	Kept the current profile; follow-up policies were not fully applied
整机档位切换异常	Profile switch error
频率策略同步失败	Syncing the frequency policy failed
其余设置已应用并回读，但撤销本程序设置的频率上限失败	The other settings were applied and read back, but removing the frequency cap this app set failed
档位请求已撤回，未写入任何设置。	Profile switch cancelled. No settings were written.
档位已在别处切换，这次修改未应用。	The profile was changed elsewhere, so this change was not applied.
设置已应用，但保存失败，重启后不会保留；可以再试一次。	Settings applied, but saving them failed, so they are not kept after a restart. Try again.
设置保存失败，重启后不会保留	Settings could not be saved and will not be kept after a restart
收到其他档位报告，正在核对当前档位…	Another profile was reported. Checking the current profile…
收到其他档位报告，但实际档位暂时无法回读，已保留上次确认的档位。	Another profile was reported, but the current profile could not be read. The last confirmed profile is kept.
PL1 还没有这个档位自己的数值，这次没有写入功耗；把 PL1 也设好后再应用。	PL1 has no value of this profile's own yet, so the power limits were not written. Set PL1 too, then apply.
PL2 还没有这个档位自己的数值，这次没有写入功耗；把 PL2 也设好后再应用。	PL2 has no value of this profile's own yet, so the power limits were not written. Set PL2 too, then apply.
已同步 OEM 档位，但频率策略恢复失败	OEM profile synced, but restoring the frequency policy failed
已同步 OEM 档位，但核对频率策略时发生异常	OEM profile synced, but checking the frequency policy failed
控制会话恢复同步失败	Restoring the control session failed
检测到 OEM 延迟覆盖，但恢复失败	A delayed OEM override was detected, but restoring failed
恢复原值未确认	Restoring the original value is not confirmed
GPU 参数未完成	GPU settings did not complete
GPU 实时状态未获确认；未继续写入	GPU live status not confirmed; writing stopped
动态节能未完成	Dynamic power saving did not complete
恢复未完成	Restoration did not complete
频率恢复未完成	Frequency restoration did not complete
上次的频率恢复仍在进行，暂不读取频率设置。	The previous frequency restoration is still running; frequency settings are not read yet.
上次的频率恢复仍在进行，暂不写入新的频率限制。	The previous frequency restoration is still running; no new frequency limit is written yet.
RevoHelper 正在退出，不再写入新的频率限制。	RevoHelper is exiting; no new frequency limit is written.
动态频率恢复未完成，暂不同步 Windows 频率策略。	Dynamic frequency restoration did not finish; the Windows frequency policy is not synced yet.
遥测处理异常	Telemetry error
水冷任务操作失败	Cooler task operation failed
FPS 采集暂不可用	FPS capture unavailable
监控暂不可用	Monitor unavailable
设置暂未保存	Settings not saved yet
程序记录暂未保存	Program list not saved yet
未能添加程序	Could not add the program
未能移除记录	Could not remove the entry
未选择程序	No program selected
Windows 显示控制器未接入。	Windows display control is not connected.
诊断报告	Diagnostic report
常规	General
界面与窗口	Interface and window
故障排查	Troubleshooting
生成简短报告	Brief report
生成完整报告	Full report
简短报告	Brief report
完整报告	Full report
AMD 降压对照测试	AMD undervolt comparison
使用同一负载和档位，各记录 60 秒。此测试只采样，不会调整电压。	Record each run for 60 seconds using the same workload and profile. This test records readings without changing voltage.
AMD 规格支持 Curve Optimizer；本机固件是否开放尚未验证。	AMD lists Curve Optimizer support for this CPU. Firmware support on this laptop is unverified.
AMD 规格标注此型号不支持 Curve Optimizer，仍可记录基准。	AMD lists no Curve Optimizer support for this CPU. You can still record a baseline.
此型号的 Curve Optimizer 规格尚未核实，仍可记录基准。	Curve Optimizer support for this CPU is unknown. You can still record a baseline.
等待近期 CPU 读数；仍可记录基准。	Waiting for recent CPU readings. You can still record a baseline.
功耗可用	power available
功耗缺失	power unavailable
温度可用（CPU 传感器）	temperature available (CPU sensor)
温度可用（官方服务）	temperature available (OEM service)
温度可用（系统温区）	temperature available (system thermal zone)
温度缺失	temperature unavailable
已生成 AMD 报告，退出或重启前请保存。	AMD report ready. Save it before exiting or restarting.
当前 AMD 报告尚未保存。	Your AMD report has not been saved.
取消记录	Cancel recording
当前 AMD 报告尚未保存。生成新报告会替换预览，继续吗？	Your AMD report has not been saved. Replace its preview with a new report?
替换报告	Replace report
记录基准	Record baseline
记录调校后	Record after tuning
AMD 基准报告	AMD baseline report
AMD 调校后报告	AMD post-tuning report
正在记录 60 秒。请保持相同负载，完成后可回来查看。	Recording for 60 seconds. Keep the workload running and return here for the results.
500 字以内，可以直接发 B 站私信或评论。	Up to 500 characters; fits in one Bilibili message or comment.
另含显卡功耗读数和近 24 小时的运行日志，约需 10 秒，适合保存为文件。	Adds the GPU power readings and the last 24 hours of logs. Takes about 10 seconds; best saved as a file.
诊断报告内容	Diagnostic report text
复制	Copy
保存为文件…	Save as file…
正在生成简短报告…	Creating the brief report…
正在生成完整报告，读取显卡功耗大约需要 10 秒…	Creating the full report; reading the GPU power takes about 10 seconds…
已生成，还没有复制。请先看一遍内容，再选择复制或保存为文件。	Created, not copied yet. Read it first, then copy it or save it as a file.
已复制到剪贴板，可以粘贴到私信、评论或 Issue。	Copied to the clipboard. Paste it into a message, a comment or an issue.
没能复制到剪贴板，请在框内全选后复制。	Could not copy to the clipboard. Select all the text in the box and copy it.
已保存	Saved
保存失败	Could not save
生成失败	Could not create the report
已取消生成。	Report cancelled.
没有读到 NVIDIA 驱动的功耗上限。	No NVIDIA driver power limit was read.
休眠	Asleep
退出官方控制台	Exit official console
退出	Exit
正在退出…	Exiting…
已退出	Exited
重查	Check again
已刷新官方控制台状态	Console status refreshed
未能确认官方控制台状态	Console status unknown
官方控制台仍在运行	Console still running
长期退出	Always exit
打开后，每次 RevoHelper 启动时都会退出官方控制中心的窗口和托盘，打开时也会马上退出一次。官方托盘有时会稍后才出现：随 Windows 启动后会在 3 分钟内每 10 秒检查一次；唤醒、解锁、屏幕重新点亮或官方服务重新连接后也会这样检查，但只退出托盘。	When on, RevoHelper closes the official window and tray every time it starts, and once right away. The official tray can appear later: after starting with Windows it checks every 10 seconds for 3 minutes; after wake, unlock, display-on or reconnection to the official service, it checks the same way but closes only the tray.
长期退出已关闭	Always exit is off
没能退出官方控制台，可以再试一次	Exit failed. Try again.
已退出官方控制台，后台服务保留	Exited. Services kept.
官方控制台没有在运行	Official console is not running
长期退出已打开，但这次没能退出	Always exit is on, but this exit failed
长期退出已打开，官方控制台已退出	Always exit on. Console exited.
长期退出已打开	Always exit is on
AMD 曲线优化器	AMD Curve Optimizer
按步统一调整所有核心的电压-频率曲线。负值请求下调曲线，实际效果取决于固件。只在点“应用”时发送一次，不会自动重试；重启后本程序不会重新应用。请勿与 BIOS 或其他工具设置的曲线混用。	Shifts the voltage-frequency curve of all cores by the same number of steps. Negative values request a lower curve; the actual effect depends on the firmware. It is sent once, only when you click Apply, and is never retried; RevoHelper does not apply it again after a restart. Do not combine it with a curve set in the BIOS or by another tool.
所有核心统一偏移，范围 −30 到 0 步	One offset for all cores, from −30 to 0 steps
我已保存工作，了解可能死机或丢失数据	I have saved my work and accept that the system may freeze or lose data
应用	Apply
读取当前值	Read value
将滑块归零	Reset to 0
负值需要先打开上方的确认开关。	Negative values need the confirmation switch above turned on first.
只移动滑块，不会发送。	Only moves the slider; nothing is sent.
AMD 调校前后记录（只读）	AMD before/after tuning records (read-only)
其他设置自动应用，AMD 曲线需手动应用	Other settings apply automatically; the AMD curve applies only when you click Apply
尚未读取当前值。	Current value not read yet.
请求零偏移。不能保证恢复 BIOS 原来的曲线。	Requests a zero offset. This may not bring back the curve your BIOS set.
上次调校后未正常退出，原因未知。未自动重试，请先检查当前值。	RevoHelper did not exit normally after the last curve change; the cause is unknown. Nothing was retried. Check the current value first.
上次调校的结果没有记录完整。未自动重试，请先检查当前值。	The result of the last curve change was not fully recorded. Nothing was retried. Check the current value first.
上次的曲线调校记录无法读取。未自动重试，请先检查当前值。	The record of the last curve change could not be read. Nothing was retried. Check the current value first.
滑块已归零，再点“应用”才生效。	Slider reset to 0. Click Apply to send it.
上一项曲线操作还在进行，未重复发送。	The previous curve operation is still running; nothing was sent again.
请先打开“我已保存工作，了解可能死机或丢失数据”开关。	First turn on “I have saved my work and accept that the system may freeze or lose data”.
其他性能设置正在应用，未发送。请稍后再试。	Another performance change is being applied; nothing was sent. Try again shortly.
正在发送并回读…	Sending and reading back…
正在读取处理器的曲线值…	Reading the processor's curve values…
发送结果不明，未重发。请先读取当前值。	The send result is unknown; nothing was resent. Read the current value first.
读取没有完成，结果未确认。	The read did not finish; the result is not confirmed.
AMD 规格页未列出此型号的 Curve Optimizer；本机固件是否开放尚未验证。	AMD's page for this CPU does not list Curve Optimizer. Firmware support on this laptop is unverified.
请求超出 −30 到 0 步，未发送。	The request is outside −30 to 0 steps; nothing was sent.
未通过机型和处理器识别，未发送。	The model and processor were not recognized; nothing was sent.
操作已取消，未发送。	Cancelled; nothing was sent.
其他硬件工具正在使用 PCI 总线，未发送。请稍后再试。	Another hardware tool is using the PCI bus; nothing was sent. Try again shortly.
PCI 总线锁曾被异常释放，为安全起见放弃了本次操作，未发送。	The PCI bus lock was abandoned by another program. This operation was dropped for safety; nothing was sent.
无法取得 PCI 总线锁，未发送。	Could not get the PCI bus lock; nothing was sent.
无法加载 PawnIO 的 RyzenSMU 模块，未发送。	Could not load the PawnIO RyzenSMU module; nothing was sent.
无法加载 PawnIO 的 AMDFamily17 模块，未发送。	Could not load the PawnIO AMDFamily17 module; nothing was sent.
驱动识别的处理器与型号不符，未发送。	The processor the driver reports does not match this model; nothing was sent.
处理器固件版本无效，未发送。	The processor firmware version is invalid; nothing was sent.
无法确认核心映射，未发送。	Could not confirm the core layout; nothing was sent.
核心映射与处理器型号或 Windows 不符，未发送。	The core layout does not match the processor model or Windows; nothing was sent.
操作超出时间预算，未发送。	The operation ran out of time; nothing was sent.
处理器识别在操作中发生变化，未发送。	The processor identity changed during the operation; nothing was sent.
无法再次确认处理器识别，未发送。	Could not confirm the processor identity again; nothing was sent.
准备期间曲线读数发生变化，未发送。	The curve values changed during preparation; nothing was sent.
有核心没有返回可辨认的读数，未发送。	Some cores did not return a readable value; nothing was sent.
无法写入本地操作记录，未发送。	Could not write the local operation record; nothing was sent.
内部错误，未发送。	Internal error; nothing was sent.
无法启动后台操作，未发送。	Could not start the background operation; nothing was sent.
发送后出现内部错误，结果不明，未重发。请先读取当前值。	An internal error occurred after sending. The result is unknown and nothing was resent. Read the current value first.
无法确认曲线由本程序设置，归零未发送。请完整重启后再读取，并检查 BIOS 或其他调校工具。	Could not confirm that RevoHelper set this curve, so the zero request was not sent. Restart the computer, read again, and check the BIOS or other tuning tools.
上一次请求还没有核对结果。请先点“读取当前值”。	The previous request has not been checked yet. Click Read value first.
各核心的曲线值不同，可能是 BIOS 或其他工具的逐核设置，未发送。	The cores have different curve values, possibly per-core settings from the BIOS or another tool; nothing was sent.
所有核心已返回 0 步，未发送。	All cores already return 0 steps; nothing was sent.
曲线已被改动，不是本程序上次设置的值。已停止接管，未发送。	The curve was changed and is no longer what RevoHelper last set. RevoHelper stopped managing it; nothing was sent.
当前曲线不是零，且不是本次运行设置的（可能来自 BIOS、其他工具或程序重启前的设置），未发送。完整重启后再试。	The current curve is not zero and was not set during this run (it may come from the BIOS, another tool, or before RevoHelper restarted); nothing was sent. Restart the computer and try again.
各核心返回的值不同（逐核设置）。	The cores returned different values (per-core settings).
曲线读数与上一次请求不符，已停止接管，未发送。	The curve values do not match the previous request. RevoHelper stopped managing the curve; nothing was sent.
上一次请求已按当前读数核对，本次未发送。请再点一次“应用”。	The previous request was checked against the current values; nothing was sent this time. Click Apply again.
AMD 曲线操作还在进行，未切换档位。请稍后再试。	An AMD curve operation is still running; the profile was not switched. Try again shortly.
AMD 曲线操作还在进行，性能设置未应用。请稍后再试。	An AMD curve operation is still running; the performance settings were not applied. Try again shortly.
源代码与说明	Source and readme
所有版本	All versions
提交 Issue	Open an issue
打不开 GitHub 时	If GitHub does not open
开启显示小窗	Turn on the monitor
仅在全屏下显示	Only in full screen
打开后，前台程序占满整个屏幕（如全屏游戏、全屏视频）时小窗才出现，并保持在最前；回到桌面或普通窗口时自动隐藏。	The monitor then appears, on top, only while the program in front fills the whole screen, such as a game or a video. It hides on the desktop and over ordinary windows.
点左边选位置；没有锁定时，也可以直接拖动小窗。	Pick a place on the left, or drag the monitor while it is unlocked.
锁定位置	Lock position
自己拖到的位置	Where you dragged it
测量你正在使用的程序，换到别的程序会跟着换。	Measures the program you are using, and follows you to the next one.
只测量你选的程序。	Measures only the program you choose.
仅记录主动添加的程序及操作时间，保存在本机。移除只删这里的记录，不会删除程序文件。	Only programs you add and their times are saved, on this PC. Removing one deletes its entry here, not the program.
示例数值 · 横排实际是一行，这里分成两段看	Sample values · A single line, split here to fit
示例数值 · 改下面的设置会马上变	Sample values · Follows the settings below
显卡	GPU
功耗限制	Power limits
PL1 长时功耗	PL1 sustained
持续负载的上限	Limit under steady load
PL2 短时功耗	PL2 short-term
短时睿频的上限	Limit for short boosts
PL4 瞬时功耗	PL4 peak
瞬间冲高的上限	Limit for brief spikes
超过官方预设的部分不会生效；想突破请用狂暴或自定义模式。	Values above the official preset have no effect. Use Turbo or Custom to go higher.
温度与睿频	Temperature and boost
睿频策略	Boost policy
Windows 处理器 Boost 策略。Disabled 会关闭睿频；其余选项决定 Windows 请求睿频的积极程度。写入后 RevoHelper 会延迟复查，以识别被其他程序覆盖的情况。	The Windows processor boost policy. Disabled turns off CPU boost; the other options control how aggressively Windows requests it. Settings are checked again after applying.
频率上限	Clock limit
最高处理器频率	Maximum CPU clock
仅本次运行有效，退出后恢复；约 5–10 秒生效	This session only; takes 5–10 seconds
查看	Show
读取详情	Readback details
当前档位的显卡功耗由官方预设管理	The official preset manages GPU power in this mode
切换到自定义模式后，可以调整 TGP、动态加速和频率偏移。	Switch to Custom to adjust TGP, Dynamic Boost and clock offsets.
显卡超性能	GPU tuning
开启后才能调整下面几项	Unlocks the settings below
基础功耗 TGP	Base power (TGP)
显卡的常规功耗上限	The GPU's regular power limit
动态加速 Dynamic Boost	Dynamic Boost
显卡可以多用的功耗，不代表实际耗电	Extra power it may use, not its actual draw
频率偏移	Clock offsets
核心	Core
建议不超过 +300 MHz	Up to +300 MHz recommended
显存	Memory
建议不超过 +1000 MHz	Up to +1000 MHz recommended
日常推荐：核显管桌面，独显需要时才工作	For every day: iGPU for the desktop, dGPU when needed
内屏由独显直接输出，优先游戏性能	Drives the screen directly, for gaming
关闭独显，只用核显；机型支持时才能选	Turns the dGPU off; only on supported models
正在使用	In use
重启后生效	After restart
纯核显	iGPU only
一键方案	One-click presets
彩虹流动	Rainbow
青蓝呼吸	Breathing
低亮深蓝	Dim blue
出厂默认	Factory
官方灯效	Official
我的方案	My preset
还没有保存或导入	Nothing saved or imported yet
应用已载入的方案，只改变键盘灯光。	Applies the loaded preset to the keyboard only.
保存当前	Save
导入	Import
导出	Export
不操作时自动熄灯	Turn off when idle
键盘与灯带	Keyboard and light bar
散热强度	Cooling strength
自动	Auto
智慧控制：由水冷箱按温度自己调节。	Smart control: the cooler adjusts itself to the temperature.
设备	Device
还没有水冷设备	No cooler yet
接通水冷箱电源并靠近电脑，然后点扫描	Power the cooler, bring it close, then choose Scan
选择水冷设备	Choose a cooler
登录后和睡眠唤醒时，连接上次的设备	Reconnects after sign-in and after sleep
管理	Manage
开机登录前就连接	Connect before sign-in
需要安装一个小组件	Needs a small helper installed
维护	Maintenance
注水与排气	Priming
第一次使用或补水后运行，过程中不能取消	For first use or a refill; cannot be cancelled
开始	Start
进行中	Running
重设设备	Reset device
水冷没有反应时使用，恢复水冷模块状态	If the cooler stops responding
无线与设备	Wireless and devices
摄像头	Camera
按键	Keys
关掉可以防止游戏里误触	Off avoids accidental presses in games
按功能键时在屏幕上显示图标	Shows an icon for function keys
100% 不限	100% (no limit)
官方电池保养	Official battery care
长效	Long life
经常用电池	Often on battery
续航寿命兼顾	A bit of both
工作站	Workstation
长期插电	Always plugged in
充电上限开着或恢复未完成时，保养模式暂不可选。	Not available while the charge limit is on or being restored.
关机时 USB 供电	USB power while off
接通电源自动开机	Power on with AC
深度睡眠时长	Deep sleep delay
点一下就切换，并保存为 Windows 默认	One click switches and keeps it
保存为 Windows 默认刷新率，重启后仍生效；自动省电切换不会更改此默认值。可选的数值由 Windows 按当前显示路径列出，切换显卡输出后请重新打开本页。	Saved as the Windows default, so it stays after a restart; automatic switching does not change it. Windows lists the rates for the current display path, so reopen this page after changing the GPU output.
用电池时降到最低，插电后恢复	Lowest on battery, restored on AC
等待读取显示器状态。	Waiting for the display status.
色彩	Color
三角形是这个预设能显示的颜色范围	The triangle shows the colors it can display
面板	Panel
CPU、GPU 风扇分开控制	Separate CPU and GPU fans
转速变化延迟	Fan response delay
拖动圆点或直接改数值，松手后自动应用。温度越高，转速应越高；虚线是现在的温度。	Drag a point or type a value; it applies when you let go. Hotter should mean faster. The dashed line is the temperature now.
官方预设的曲线通常不能调整，这里仅供参考；切换到自定义模式后可以修改。	Official curves usually cannot be changed and are shown for reference. Switch to Custom to edit them.
仅供参考	For reference
到时间由 Windows 提醒并关机	Windows warns you, then shuts down
风扇开到最大，会明显变响；关掉后恢复原档位	Clearly louder; turn off to restore the profile
默认关闭，适用于所有性能档位。空闲时临时限频，忙碌或切换档位即恢复，不改原设置。负载升高会恢复原限制；Windows 频率响应可能延迟 5–10 秒。	Off by default, available in every profile. Temporarily limits clocks when idle and restores them when busy or changing profiles; original settings are kept. Windows may take 5–10 seconds to respond.
只退出官方控制中心的窗口和托盘这一次；手动打开或重新登录后会恢复。后台服务和 OSD 热键保留，整机模式、风扇、灯光照常可用。RevoHelper 可以与官方控制台共存，请保留 GCUBridge、GCUService 和 OSD 热键后台运行。	Closes the official window and tray this once; they return when you open the app or sign in again. Its background services and OSD hotkeys keep running, so modes, fans and lighting still work. RevoHelper can run alongside the official console; keep GCUBridge, GCUService and the OSD hotkey services running.
用于反馈问题，不含个人信息；生成后先在下方预览，不会自动复制	For reporting problems, without personal data. It shows below first and is not copied automatically.
仅包含软硬件型号、读数和运行记录，不含用户名、电脑名、序列号和网络地址。	Only hardware and software models, readings and logs; no user name, computer name, serial numbers or network addresses.
展开	Show
Intel 平台服务	Intel platform services
切档没反应时，可以临时停止再恢复	If switching does nothing, stop and restore them
键盘灯已关	Keyboard off
注水中	Priming
Win 键可用	Win key on
Win 键已锁	Win key off
限充待恢复	Limit pending
强冷中	Fans at full
除 AMD 曲线外自动应用	Auto-applied except AMD curve
独立小窗 · 只读 · 不注入游戏	Floating window · Read-only · No injection
定时关机与强冷	Shutdown timer and full-speed fans
适用于所有性能档位	Available in every profile
版本、更新和反馈	Version, updates and feedback
常规、界面与故障排查	General, interface and troubleshooting
部分状态未确认	Some states are not confirmed
状态已读取	Status read
现在	Now
当前电量	Battery
机器最初始默认背光	Factory keyboard lighting
来电自动开机	Power on with AC
指定核心进程分配	Core assignment
让程序只在选中的核心上运行	Programs run only on the cores you choose
启用核心分配	Use core assignments
每个程序只在你给它选的核心上运行。同名的进程都算，新开的几秒内也会跟上。它启动的其它程序会沿用同样的核心，要分开就单独给那个程序分配。关闭开关、取消分配或退出 RevoHelper 时，会恢复原来的核心；如果还有程序受限，把它和启动它的程序重新打开就好。Windows 自带的程序不会列出，也不会改动。	Each program runs only on the cores you choose for it. That goes for every process of the same name; new ones follow within seconds. Other programs it starts use the same cores unless you assign them their own. Switching this off, removing an assignment or exiting RevoHelper gives them their cores back; if a program stays limited, restart it and the one that started it. Windows' own programs are not listed and never changed.
搜索程序	Search programs
程序	Programs
核心占用	Core usage
总占用	Total
这台电脑的逻辑处理器超过 64 个，Windows 把它们分成了几组，暂不支持指定核心。	This PC has more than 64 logical processors, which Windows splits into groups. Core assignment does not support that yet.
在左边选一个程序，再点格子决定它能用哪些核心。按住拖动可以连续选。	Choose a program on the left, then click the cells it may use. Drag to choose several.
全选	All
清空	None
反选	Invert
取消选择这个程序	Deselect this program
取消分配	Remove
""";
}
