# RevoHelper

轻量、免费且开源的机械革命笔记本第三方控制台。在官方控制台的功能基础上拓展更多功能，且性能开销更低、启动更快。

**当前最新版本：V1.1.0 正式版**

## 产品预览

以下为产品界面预览：

<table>
  <tr>
    <td align="center"><a href="./docs/images/preview-v104-about.png"><img src="./docs/images/preview-v104-about.png" width="410" alt="RevoHelper 浅色界面"></a></td>
    <td align="center"><a href="./docs/images/preview-v104-dark.png"><img src="./docs/images/preview-v104-dark.png" width="410" alt="RevoHelper 深色界面"></a></td>
  </tr>
</table>

## 主要功能与改进（相较官方控制台含独有功能）

- **性能调度与功耗调整**：切换办公、平衡、狂暴和自定义模式（最多 5 个自定义方案）；在机型允许的范围内，基于官方性能预设调整 CPU 功耗上限、限制 CPU 频率（每个档位分别保存，处理器有大小核时可分别限制 P 核与 E 核），以及修改 CPU 睿频（Boost）策略。
- **AMD 曲线优化（Beta）**：部分搭载 AMD 锐龙 HX 处理器的机型（蛟龙 16 Pro 系列、苍龙 16 Pro、苍龙 18 Pro 和苍龙 16 Ultra，具体处理器见 V1.1.0 更新日志）可以在“性能调整”里给所有核心统一设置曲线偏移。需要电脑上已经装好 PawnIO 驱动；只在点“应用”时发送，不会自动应用，退出 RevoHelper 也不会还原，重启电脑后回到 BIOS 的设置。目前还没有在 AMD 笔记本上实测，调校可能引起死机或重启，请先保存工作。
- **性能监控横条**：通过可置顶的外置小横条显示 FPS，以及 CPU / GPU 的温度、使用率、功耗和频率；不向游戏或程序注入代码，也不限于在游戏中使用。
- **显卡输出与屏幕设置**：优化显卡输出模式切换后的重启交互，并提供更多刷新率档位；可在“显示 → 刷新率”打开“自动刷新率”，用电池时切到最低刷新率，接电后恢复所选刷新率（默认关闭）。具体选项取决于机型与屏幕支持情况。
- **灯光与常用设置**：集中调整支持的键盘、灯带、LOGO 和水冷灯光，已开始制作面向自定义的设计（灯光这项还在开发）
- **充电上限**：在“电源”页底部手动开启，提供 60% / 80% / 100% 三档；100% 不设置限充，按笔记本原生策略充电，关闭开关则退出本功能。开启后会记住，下次打开 RevoHelper 自动开启。不按型号预先拒绝，可手动尝试；不保证每台实际生效。
- **水冷控制智能重连**：已连接设备意外断开后，最多保留 10 分钟的同设备重连机会，尝试间隔至少 3 秒。主动断开、更换设备或注水／重置会取消对应重连。
- **来电后自动连接水冷**：通电时，自动尝试连接已保存的水冷设备，不用再手动点连接；可在水冷页关闭自动连接。
- **更低的性能开销**：本机观察中，启动时内存占用峰值约 200 MB，转入后台数小时后约为 90 MB；实际占用随运行状态而变化。
- **退出官方控制台**：在“设置 → 常规”一键退出官方控制中心的窗口和托盘，也可以打开“长期退出”，每次启动时自动退出。只退出界面，后台服务保留，整机模式、风扇、灯光照常可用；不推荐卸载官方控制中心，这些功能需要它的后台服务。
- **其他工具**：支持定时关机、动态节能（动态省电模式）等功能。

## 使用前请留意

- **并不与官方控制台冲突**：两边同时修改同一设置时，以电脑实际生效的结果为准，通常可以同步更新。RevoHelper也完全可以在退出官方控制台后继续使用。可使用设置内的长期退出官方控制台功能。
- **风扇曲线**：官方的预设通常无法调整风扇曲线，所以仅作参考；需要修改时请使用支持的自定义模式。
- **电池保护与限充**：官方保护模式与“任意指定充电百分比上限”不是同一功能。充电上限默认关闭，开启或切换需要几秒钟。电量高于上限时保持当前电量，不会放电；比上限低 3% 以上时恢复充电，充到上限再停。最小化或隐藏到托盘时继续；拔电或睡眠时暂停，接电或唤醒后继续；真正退出时恢复正常充电。
- **限充方式与边界**：使用固件自带的保持功能，不改变平台状态，不影响风扇、功耗和按键。关机时如果已达上限，限充最多再保持 3 天，这期间电池不会充电，打开 RevoHelper 即恢复正常管理；RevoHelper 没有运行时不限充，意外结束后最多保持约 30 分钟。已在耀世开发机实测，不代表每台机器均有效。
- **显卡输出切换**：需要重启电脑，重启前请先保存工作；RevoHelper 不会强制或突然重启电脑。
- **参数调整**：功耗与频率受机型限制，超频可能导致不稳定。手动 CPU 频率限制在程序运行期间生效，正常退出时恢复。
- **登录前连接水冷**：不安装也会在登录后自动连接水冷。需要开机登录前就连上时，在水冷页点击“安装／修复”，RevoHelper 会把自身复制到系统目录并创建开机任务；不再内嵌或释放其它程序。
- **联网与检查更新**：从 V1.0.4 起，除了与本机官方服务的本地通信，RevoHelper 只在检查更新时访问互联网。程序启动约 2 分钟后，读取本仓库 GitHub Releases 上最新正式版的版本号；成功后每天最多检查一次，失败则约 3 小时后重试。请求不带账号信息，不发送设备、硬件或使用数据，也不会下载、安装或运行任何内容。
  - 发现新版本时，主页版本号旁会出现提示，点击打开“关于与公告”页，可选择 GitHub 下载或国内加速线路，是否更新由你决定。主页的刷新图标和“关于与公告”页可以随时手动检查。
  - “关于与公告”页的“加速线路 1”和“加速线路 2”分别打开第三方加速站 gh-proxy.com 和 gh-proxy.org 的版本列表，可自己选择版本和文件；不同网络下不一定都能打开，可逐个尝试。文件都转发自本仓库的 GitHub Releases，第三方页面上的广告与本项目无关。只有点击按钮时才会打开，检查更新不会经过这些服务。下载后可对照 Release 中的 SHA256 核对。
  - 部分网络无法连接 GitHub，此时检查会失败，但不影响其它功能，也不会弹出提示。如果当前版本已使用 15 天，且这段时间一直没能连上 GitHub，主页会提示一次“可能有新版本”。
  - 可在“设置 → 常规”关闭自动检查，关闭后程序不会自动联网。实现代码见 [`src/RevoHelper.App/Updates`](./src/RevoHelper.App/Updates)。
- **诊断报告**：如遇到问题，在“设置 → 故障排查”生成简短或完整的诊断报告，方便反馈问题。简短报告不超过 500 字，可以直接发 B 站私信或评论；报告不含用户名、电脑名、文件夹路径和网络地址，生成后先显示全文，复制或保存由你决定。

## 快速开始：下载与运行

1. 前往 [最新正式版](https://github.com/AstralMemory/RevoHelper/releases/latest)，下载运行包 `RevoHelper.v1.1.0.zip`，不要将 `Source Code` 源码包当作运行包。无法打开 GitHub 时，可在第三方加速站查看版本并下载：`https://gh-proxy.com/https://github.com/AstralMemory/RevoHelper`。
2. 解压后运行 `RevoHelper.exe`，建议以管理员身份运行。**RevoHelper是绿色免安装的。**
3. 系统需要 **Windows 11 64 位**和 [.NET 10 Desktop Runtime（桌面运行时）](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。若提示缺少运行库，请选择 **Desktop Runtime**，而不是普通 Runtime。

运行包内的 `先阅读我-README.txt` 提供使用说明，`Third-Party.txt` 集中列出第三方组件信息。每个版本的具体更新内容，请查看对应 Release 的更新日志。

## 开发与开源

开发与维护：[Astral Memory](https://github.com/AstralMemory)。

本项目采用 **Vibe Coding** 开发方式：仅代码主要由Agent（ChatGPT/Claude）辅助编写，开发者则完全负责产品逻辑、方案与改动审批、UI 设计、实际测试和迭代维护。

程序承诺永久免费使用。V1.1.0 应用源码已在本仓库公开，自有代码采用 [MIT 许可证](./LICENSE)，第三方组件遵循各自许可证，详见 [第三方声明](./THIRD_PARTY_NOTICES.md)。

开发者可直接浏览 [应用源码](./src)，构建、测试与目录说明见 [BUILDING.md](./BUILDING.md)。

## 反馈与交流

本项目在2026年8月12日左右开始开发，原本一直是打算自用的性质，在2026年10月4日对外发布，直到目前已做了大量迭代改进的工作。欢迎任何人参与反馈与改进。

一部分机型已通过开发者实测或用户反馈验证。目前收到的反馈涉及多种机械革命机型，以游戏本为主，也包括轻薄本，由于机型与固件版本较多，不承诺全型号、全部功能均可使用，具体以机型实际支持情况为准。

遇到问题欢迎通过 [Issues](https://github.com/AstralMemory/RevoHelper/issues)，或前往 [B站开发者主页](https://space.bilibili.com/3707006445684888) @Astral_Memory 直接反馈。

反馈时建议附上：

- 机型与年份、CPU / GPU 型号。
- RevoHelper 版本与 Windows 版本。
- 使用的是哪个功能，预期结果与实际结果。
- 能复现时的操作步骤，必要时附截图。
- 也可以附上“设置 → 故障排查 → 诊断报告”生成的简短报告，里面已经包含 RevoHelper 版本、机型、BIOS、处理器和显卡等信息。

正常使用的反馈同样有帮助；无需上传包含个人信息的完整系统报告。无论正面反馈或负面反馈都有价值。不过目前处于缺少负面反馈，开发者自己难以确定bug的存在。

---

## English

RevoHelper is a lightweight, free and open-source third-party control panel for MECHREVO laptops. It extends the functionality of the official control panel, with lower overhead and faster startup.

**Latest version: V1.1.0 — Stable Release**

### Product preview

The following images preview the application interface (The UI text in the image example is in Chinese. You can switch it to English in the settings.):

<table>
  <tr>
    <td align="center"><a href="./docs/images/preview-v104-about.png"><img src="./docs/images/preview-v104-about.png" width="410" alt="RevoHelper light theme"></a></td>
    <td align="center"><a href="./docs/images/preview-v104-dark.png"><img src="./docs/images/preview-v104-dark.png" width="410" alt="RevoHelper dark theme"></a></td>
  </tr>
</table>

### Main features and improvements (including features the official control panel lacks)

- **Performance scheduling and power adjustments:** Switch between Office, Balanced, Turbo and Custom modes (up to five custom plans). Within the limits supported by the laptop, adjust CPU power limits, limit CPU frequency (saved per mode, and separately for P-cores and E-cores on processors that have both) and change processor Boost policies based on the official performance presets.
- **AMD Curve Optimizer (Beta):** On some models with AMD Ryzen HX processors (the Jiaolong 16 Pro series, Canglong 16 Pro, Canglong 18 Pro and Canglong 16 Ultra; see the V1.1.0 changelog for the exact processors), one curve offset for all cores can be set under Performance. The PawnIO driver must already be installed. The offset is sent only when you click Apply and is never applied automatically; exiting RevoHelper does not undo it, and restarting the laptop returns to the BIOS setting. It has not yet been tested on an AMD laptop, and tuning can cause freezes or restarts, so save your work first.
- **Performance monitoring bar:** Display FPS and CPU / GPU temperatures, utilization, power and clock speeds in an external bar that can stay on top. It does not inject code into games or applications and is not limited to use in games.
- **GPU output and display settings:** Improved restart handling after switching GPU output modes, with more refresh-rate options. Turn on "Automatic refresh rate" under Display → Refresh rate to use the lowest rate on battery and return to your chosen rate on AC (off by default). Available options depend on the laptop and display.
- **Lighting and common settings:** Adjust supported keyboard, light-bar, logo and liquid-cooler lighting in one place, without being limited to the official default presets.
- **Charge limit:** Enable it manually at the bottom of the Power page and choose 60%, 80% or 100%. 100% sets no limit and follows the laptop's native charging policy; turning the switch off exits the feature. Once enabled it is remembered and resumes when RevoHelper starts. Models are not rejected in advance; you can try it manually, but effectiveness is not guaranteed on every laptop.
- **Liquid-cooling control and reconnection:** A Smart Control switch and four manual strategies—Quieter, Quiet, Balanced and Maximum—are available. After an unexpected disconnect, reconnection to the same previously connected device is attempted for up to 10 minutes, at intervals of at least 3 seconds. Manual disconnection, changing devices, priming or resetting cancels the corresponding reconnection attempt.
- **Automatic cooler connection when power returns:** When mains power is connected, RevoHelper tries to connect the saved liquid-cooling device automatically. This can be turned off on the liquid-cooling page.
- **Lower overhead:** On the developer's system, memory usage peaks at nearly 200 MB during startup and drops to around 70 MB in the background. Actual usage varies with operating conditions.
- **Exiting the official control panel:** Under Settings → General, “Exit official console” closes the official Control Center's window and tray icon with one click; turn on “Always exit” to close them every time RevoHelper starts. Only the interface is closed: its background services keep running, so modes, fans and lighting still work. Uninstalling the official Control Center is not recommended, since these features rely on its background services.
- **Other tools:** Scheduled shutdown, dynamic power saving and other features.

### Before you use RevoHelper

- **Coexistence with the official control panel:** If both applications change the same setting, the result that actually takes effect on the laptop is what matters, and the two usually stay in sync. RevoHelper also keeps working after the official control panel has been exited; you can use “Always exit” in Settings.
- **Fan curves:** Fan curves in the official preset modes usually cannot be adjusted and are therefore shown for reference only. Use a supported Custom mode to modify them.
- **Battery protection and charge limiting:** Official protection modes and setting an arbitrary charging-percentage limit are different features. The charge limit is off by default; switching or applying takes a few seconds. Above the limit the charge is held where it is and never discharged; three percent below the limit charging resumes and stops again at the limit. Limiting continues while minimized or hidden to the tray, pauses when unplugged or asleep and resumes afterwards; an actual exit returns to normal charging.
- **How the limit works and where it ends:** It uses the firmware's own hold feature, leaves the platform state alone and does not affect fans, power or keys. If the limit has been reached when Windows shuts down, it stays applied for up to 3 days; the battery does not charge during that time, and opening RevoHelper returns to normal management. It does not limit while RevoHelper is not running; after an unexpected end it holds for about 30 minutes at most. Tested on the developer's YAOSHI laptop, which does not establish effectiveness on every laptop.
- **GPU output switching:** A restart is required. Save your work before restarting; RevoHelper will not force or unexpectedly trigger a restart.
- **Parameter adjustments:** Power and frequency settings are subject to the laptop's limits. Overclocking can cause instability. Manual CPU frequency limits apply while the application is running and are restored on normal exit.
- **Connecting the cooler before sign-in:** the cooler connects after sign-in without any setup. To connect it before sign-in, click “Install / Repair” on the cooler page: RevoHelper copies itself to the system directory and creates a startup task. No other program is embedded or unpacked.
- **Internet access and update checks:** Starting with V1.0.4, apart from local communication with the official services on your laptop, RevoHelper goes online only to check for updates. About 2 minutes after launch, it reads the version number of the latest stable release from this repository's GitHub Releases. After a successful check it checks at most once a day; if a check fails, it retries about 3 hours later. The request carries no account information, sends no device, hardware or usage data, and never downloads, installs or runs anything.
  - When a new version is available, a notice appears next to the version number on the home screen. Clicking it opens the About page, where you can download from GitHub or through a mirror; whether to update is up to you. You can check manually at any time with the refresh icon on the home screen or on the About page.
  - On the About page, “Mirror 1” and “Mirror 2” open the release list on the third-party relays gh-proxy.com and gh-proxy.org, where you choose a version and file; they may not open on every network, so try each. The files come from this repository's GitHub Releases, and ads on those third-party pages are not ours. They open only when you click them; update checks never use them. You can compare the SHA256 listed in each Release.
  - Some networks cannot reach GitHub. The check then fails without affecting other features or showing a popup. If the current version has been in use for 15 days without ever reaching GitHub in that time, the home screen shows “Maybe a new version” once.
  - You can turn off automatic checks under Settings → General; the app then does not go online on its own. See [`src/RevoHelper.App/Updates`](./src/RevoHelper.App/Updates) for the implementation.
- **Diagnostic report:** If you run into a problem, generate a brief or full report under Settings → Troubleshooting for feedback. The brief report stays within 500 characters, so it fits in a Bilibili message or comment. Reports leave out user names, computer names, folder paths and network addresses; the full text is shown first, and copying or saving is up to you.

### Quick start: download and run

1. Go to the [latest stable release](https://github.com/AstralMemory/RevoHelper/releases/latest) and download the application package, `RevoHelper.v1.1.0.zip`. Do not use the `Source Code` archive as the application package. If GitHub is unreachable, releases can also be viewed and downloaded through a third-party mirror: `https://gh-proxy.com/https://github.com/AstralMemory/RevoHelper`.
2. Extract the archive and run `RevoHelper.exe`. Running as administrator is recommended. **RevoHelper is portable and requires no installation.**
3. You need **64-bit Windows 11** and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). If prompted to install a missing runtime, choose **Desktop Runtime**, not the standard Runtime.

The package includes `先阅读我-README.txt` for usage instructions and `Third-Party.txt` for third-party component information. See the changelog in each Release for the changes in that version.

### Development and open source

Developed and maintained by [Astral Memory](https://github.com/AstralMemory).

The project uses a **Vibe Coding** development workflow: code is primarily written with assistance from agents (ChatGPT/Claude), while the developer takes full responsibility for product logic, proposals and change approval, UI design, hands-on testing and ongoing maintenance.

The program is committed to remaining free permanently. The V1.1.0 application source code is available in this repository. The project's own code uses the [MIT License](./LICENSE); third-party components retain their respective licenses. See the [third-party notices](./THIRD_PARTY_NOTICES.md).

Developers can browse the [application source](./src). See [BUILDING.md](./BUILDING.md) for build and test instructions and a guide to the directory structure.

### Feedback and discussion

Development began around August 12, 2026, originally as a project for personal use. It was released publicly on October 4, 2026, and has since been open-sourced and extensively improved through successive iterations. Everyone is welcome to provide feedback and contribute improvements.

Some models have been verified through developer testing or user feedback. Feedback received so far covers various MECHREVO models, mainly gaming laptops but also thin-and-light laptops. With so many models and firmware versions, support for every model and every feature cannot be guaranteed; actual support depends on the laptop.

Report issues through [GitHub Issues](https://github.com/AstralMemory/RevoHelper/issues), or contact the developer directly through the [Bilibili profile](https://space.bilibili.com/3707006445684888) @Astral_Memory.

When providing feedback, please include:

- Laptop model and year, CPU and GPU.
- RevoHelper version and Windows version.
- The feature used, expected behavior and actual result.
- Steps to reproduce the issue, with screenshots if needed.
- Optionally, the brief report from Settings → Troubleshooting → Diagnostic report, which already includes the RevoHelper version, laptop model, BIOS, CPU and GPU.

Reports of normal operation are helpful too; there is no need to upload complete system reports containing personal information. Both positive and negative feedback are valuable. However, negative feedback is currently scarce, making it difficult for the developer alone to identify existing bugs.
