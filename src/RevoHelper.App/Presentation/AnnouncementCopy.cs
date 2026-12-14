using System.Globalization;
using System.Reflection;

namespace RevoHelper.App.Presentation;

/// <summary>
/// Developer-authored, bundled announcement. Edit this file for a release.
/// The page itself downloads nothing; the update check in Updates/ only reads a version number.
/// Bundled copy; publication is managed separately on GitHub.
/// </summary>
public sealed record AnnouncementCopy(
    string Title, string EntryDescription, string VersionLabel, string Version,
    string DateLabel, string UpdatedDate, string NoticeTitle, string Notice,
    string ProjectButton, string DownloadsButton, string FeedbackButton, string BackButton,
    string ReleaseTitle, string Release, string CompatibilityTitle, string Compatibility,
    string UsageTitle, string Usage, string DevelopmentTitle, string Development,
    string FeedbackTitle, string Feedback, string OfflineNote,
    string MirrorButton, string MirrorBackupButton, string MirrorNote)
{
    // The date in the build metadata (1.1.0-beta.12+20261206), which every version bump sets and a test
    // checks, so each build shows its own date with nothing more to remember. A hand-kept date was missed
    // before: V1.0.9 (11-27) still showed V1.0.8's 11-24.
    public static string UpdateDate { get; } = ReadUpdateDate(typeof(AnnouncementCopy).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public static string ReadUpdateDate(string? informationalVersion)
    {
        var metadata = informationalVersion?.IndexOf('+') is { } plus and >= 0 ? informationalVersion[(plus + 1)..] : "";
        return metadata.Length >= 8 &&
               DateOnly.TryParseExact(metadata[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "—";
    }

    public const string ProjectUrl = "https://github.com/AstralMemory/RevoHelper";
    public const string DownloadsUrl = ProjectUrl + "/releases";
    public const string FeedbackUrl = ProjectUrl + "/issues";

    // Public relays for users who cannot reach GitHub, opened only when the user clicks; update
    // checks never use them. Given a repository address, both list its releases and files so users
    // choose for themselves, which needs no fixed file name in a release. Which one opens depends
    // on the user's network, so both are offered. Of 17 relays tried on 2026-11-13 only this
    // service lists releases; the .org address is its second domain.
    public const string MirrorUrl = "https://gh-proxy.com/" + ProjectUrl;
    public const string MirrorBackupUrl = "https://gh-proxy.org/" + ProjectUrl;

    // 【禁止修改】开发者公告的内容由产品负责人指定，永久固定。
    // 无论发布什么版本，AI 或开发者都不得改写、替换这两段文字，也不得加入版本号或更新内容。
    // 更新内容写到 GitHub Release 和更新日志。只有产品负责人明确要求时才能改动。
    // DO NOT EDIT: the product owner fixed this wording for every release. Do not rewrite it
    // or add version numbers or release notes. Release notes belong on GitHub and in the changelog.
    public const string DeveloperNoticeChinese = "轻量、免费且开源的机械革命笔记本第三方控制台。在官方控制台的功能基础上拓展更多功能，且性能开销更低、启动更快。";
    public const string DeveloperNoticeEnglish = "RevoHelper is a lightweight, free and open-source third-party control panel for MECHREVO laptops. It extends the functionality of the official control panel, with lower overhead and faster startup.";

    // Only these fixed destinations can be opened by page buttons.
    public static string? LinkFor(string? action) => action switch
    {
        "project" => ProjectUrl,
        "downloads" => DownloadsUrl,
        "feedback" => FeedbackUrl,
        "mirror" => MirrorUrl,
        "mirror-backup" => MirrorBackupUrl,
        _ => null
    };

    public static AnnouncementCopy For(string? language, string version) =>
        LocalizedUiCopy.NormalizeLanguageCode(language) == "en-US"
            ? new("About & announcements", "Version & notes", "Version", version,
                "Updated", UpdateDate, "Product overview",
                DeveloperNoticeEnglish,
                "Project", "Downloads", "Feedback", "Back to settings",
                "Release & source code",
                "RevoHelper's own code uses MIT; third-party components retain their own licenses. See GitHub Releases for publicly available versions. This build does not unlock GPU power limits or certify hardware compatibility.",
                "Compatibility",
                "Requires 64-bit Windows 11 and .NET 10 Desktop Runtime. Some models have been verified through developer testing or user feedback; available functions depend on each model. Not every feature on every Intel or AMD laptop has been tested.",
                "Before you use it",
                "RevoHelper can coexist with the official control center without disabling it. OEM fan presets are usually read-only; use Custom to edit curves. Power and clock changes can cause instability. Save your work before changing GPU output and restart manually afterwards. The charge limit uses the firmware's own hold feature and leaves the platform state alone. Minimizing or hiding to the tray keeps limiting active. Actual exit attempts restoration. Once enabled it is remembered and resumes when RevoHelper starts; if the limit has been reached at shutdown it stays applied for up to 3 days, and it does not limit while RevoHelper is not running. Switching it off stops auto-resume; it may not work on every model.",
                "How it is developed",
                "RevoHelper is a Vibe Coding project, with code mainly written with AI assistance. The developer is responsible for product logic, approving designs and changes, UI design, real-device testing and iteration.",
                "Feedback",
                "Please include your laptop model, CPU/GPU, Windows version, the affected feature, steps and screenshots. Confirmation that a feature works is useful too. Do not upload full system reports containing personal information.",
                "This page is bundled and never fetches announcements. Update checks only read the latest version number from GitHub and can be turned off in Settings. Instructions and licenses come with the release package.",
                "Mirror 1", "Mirror 2",
                "Third-party relays of the GitHub release list; if one does not open, try the other. Ads there are not ours. Check the SHA256.")
            : new("关于与公告", "版本、更新和使用提醒", "当前版本", version,
                "更新日期", UpdateDate, "产品介绍",
                DeveloperNoticeChinese,
                "GitHub 项目", "下载与更新", "问题反馈", "返回设置",
                "发布与开源",
                "自有代码采用 MIT 协议，第三方组件保留各自许可。公开版本以 GitHub Releases 为准。本版没有 GPU 功耗解锁，也不代表机型硬件兼容性认证。",
                "适用范围",
                "需要 Windows 11 64 位及 .NET 10 Desktop Runtime。部分机型已通过开发者实测或用户反馈验证，具体功能以机型实际支持为准；并非所有 Intel、AMD 机型的全部功能都已验证。",
                "使用提醒",
                "可以与官方控制台共存，不会停用或禁用它。官方预设风扇曲线通常只供参考，自定义模式可以调整。调整功耗与频率可能导致不稳定；切换显卡输出前请保存工作，切换后需手动重启。充电上限使用固件自带的保持功能，不改变平台状态；最小化或隐藏到托盘继续限充，真正退出时尝试恢复。开启后会记住，下次打开 RevoHelper 自动接续；关机时已达上限的最多再保持 3 天，RevoHelper 未运行时不限充。手动关闭后不再自动开启，不能保证在所有机型上生效。",
                "开发方式声明",
                "本产品属于 Vibe Coding 产物，代码主要由 AI 辅助编写。开发者负责产品逻辑、方案与改动审批、UI 设计、真机测试和迭代改进等工作。",
                "反馈说明",
                "欢迎提供机型、CPU/GPU、Windows 版本、所用功能、复现步骤和截图；确认某项功能正常也很有帮助。请勿上传包含个人信息的完整系统报告。",
                "本页内容随版本提供，不会联网获取公告。检查更新只读取 GitHub 上的最新版本号，不下载任何内容，可在设置中关闭自动检查。使用说明与第三方许可随发布包提供。",
                "加速线路 1", "加速线路 2",
                "两条线路都打开第三方加速站的版本列表，转发 GitHub 上的文件，可自己选择版本。不同网络下不一定都能打开，可逐个尝试；页面广告与本项目无关。下载后可核对 SHA256。");
}
