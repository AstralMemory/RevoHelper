# RevoHelper

<p align="center"><a href="https://github.com/AstralMemory/RevoHelper#revohelper">简体中文</a> &nbsp;|&nbsp; <strong>English</strong></p>

RevoHelper is a lightweight, free, open-source third-party control panel for MECHREVO laptops. It builds on the official control panel with more features, faster startup and lower resource use.

**Latest version · [V1.1.2 stable release](./docs/release/V1.1.2.md)**

**Windows 11 x64 recommended.** Windows 10 x64 has limited support. It has not been fully tested and some features may not work as expected.

## Product preview

These screenshots show the Chinese interface. You can switch to English in Settings.

<table>
  <tr>
    <td align="center"><a href="./docs/images/preview-v111-light.png"><img src="./docs/images/preview-v111-light.png" width="410" alt="RevoHelper in light mode"></a></td>
    <td align="center"><a href="./docs/images/preview-v111-dark.png"><img src="./docs/images/preview-v111-dark.png" width="410" alt="RevoHelper in dark mode"></a></td>
  </tr>
</table>

## Features and improvements over the official control panel

- **CPU power, frequency and boost.** Start with the official performance presets and adjust CPU power limits, frequency caps and boost policies within your laptop’s limits. Each mode saves its own frequency caps. On hybrid processors, you can set separate caps for P-cores and E-cores. The optional “Dynamic power saving” setting under More temporarily caps the CPU at 3 GHz if the laptop has been idle for at least 90% of the last 10 minutes. The cap lifts as soon as the laptop gets busy or you switch modes. Your saved settings stay intact. This feature is off by default.
- **Core assignment.** Under Performance, see a usage graph for each logical processor and choose which cores a program can use. One rule covers all processes with the same executable name, including new ones. A game may inherit its launcher’s limits, so you can give it a separate rule.
- **Switch to Office when idle.** Enable this under More to save power when you step away. It is off by default. RevoHelper switches to Office after 5 minutes without keyboard or mouse input if the CPU and GPU are also mostly idle. It skips the switch if the laptop is busy or the foreground app is in full screen. Your previous mode does not resume automatically when you return.
- **AMD Curve Optimizer (Beta).** On select Ryzen HX configurations of the Jiaolong 16 Pro series, Canglong 16 Pro, Canglong 18 Pro and Canglong 16 Ultra, you can set a single curve offset for all cores under Performance. See the [V1.1.0 release notes](./docs/release/V1.1.0.md) for the processor list. Install the PawnIO driver first. RevoHelper sends the offset only when you click Apply. Exiting leaves it in place, and restarting the laptop restores the BIOS settings. **Save your work first.** This feature has yet to be tested on an AMD laptop, and tuning may cause freezes or restarts.
- **Fan control.** In Custom mode, drag the CPU and GPU fan curves independently, set a delay for speed changes or restore the factory curves with one click. Under Other, “Full-speed fans” temporarily runs the fans at maximum speed. Turn it off to return to your previous mode.
- **Performance monitor.** Choose which readings to show in a separate, optionally always-on-top window. Available readings include FPS and 1% low, CPU and GPU temperatures, utilization, power and clock speeds, and memory usage. It works with games and other apps without injecting code. Choose one row, two rows or a column, or show the monitor only in full screen. FPS can follow the active app, or you can select a running window or an executable file. You can also adjust the font size, background opacity and position.
- **GPU output and display.** Switch between hybrid and dedicated GPU output with a restart prompt, and choose from more refresh rates. On the Display page, “Automatic refresh rate” switches to the lowest rate on battery and restores your chosen rate on AC power. It is off by default. The same page offers MECHREVO color presets and Mini LED local dimming on supported displays. Available options depend on the laptop and screen.
- **Keys and devices.** Toggle Wi-Fi, Bluetooth, the touchpad and the camera. Control the Windows key to avoid accidental presses during games, Fn key behavior, on-screen notifications and the Copilot key. RevoHelper reflects changes made with hotkeys or in the official control panel immediately. Options vary by model.
- **Lighting.** Adjust the lighting on supported keyboards, light bars, logos and liquid coolers in one place. More customization options are in development.
- **Charge limit.** Enable this at the top of the Power page and choose 60%, 80% or 100%. The 100% option leaves charging to the laptop’s built-in policy. Turning the switch off disables the feature. RevoHelper remembers your choice and resumes charge limiting the next time it starts. You can try it on any model, though some laptops may ignore the limit.
- **Liquid cooling and reconnection.** Choose Auto to let the cooler adjust to temperature, or select one of four manual levels. If the connection drops unexpectedly, RevoHelper tries to reconnect to the same cooler for up to 10 minutes, waiting at least 3 seconds between attempts. Disconnecting manually, changing devices, priming or resetting the cooler cancels the retries. With “Connect after sign-in” enabled, RevoHelper also reconnects after sleep if the official service still reports a connection but Windows confirms that Bluetooth has disconnected.
- **Automatic cooler connection on AC power.** When you plug in the laptop, RevoHelper tries to connect to the saved cooler. You can turn this off on the Cooling page.
- **Exit the official control panel.** Under Settings → General, “Exit official console” closes the official Control Center window and tray icon. Enable “Always exit” to do this whenever RevoHelper starts and whenever the tray icon reappears after waking, unlocking or turning the screen back on. Keep Control Center installed. Its background services stay running and provide the controls for performance modes, fans and lighting.
- **Power and other tools.** The Power page offers USB power while shut down, automatic startup when AC power returns, deep sleep and the official battery modes (Battery life, Balanced and Workstation). On the Other page, schedule a shutdown with the standard Windows notification. Options vary by model.
- **Appearance and startup.** Choose Simplified Chinese or English, light or dark mode, window scaling and whether to keep the window on top. RevoHelper can start with Windows and stay in the system tray. Opening a newer version automatically updates the startup entry.
- **Lower memory use.** On the developer’s laptop, V1.1.1 used about half as much memory as V1.1.0. Task Manager showed about 100 MB just after startup and as little as 50 MB while idle in the background, down from about 200 MB and 100 MB respectively. Those figures include the charge-limit helper. Usage varies with activity and increases when the performance monitor is open.
- **Home dashboard.** Switch between Office, Balanced, Turbo and Custom modes with one click on the home screen or from the tray menu. You can save up to five custom profiles. The dashboard shows utilization, temperature, power, voltage and clock speeds for the CPU and both discrete and integrated GPUs. Hybrid CPUs show P-core and E-core clocks separately. You can also see memory usage, battery level and, on battery power, the discharge rate. RevoHelper follows mode changes made in the official control panel or its tray menu.

## Before you start

- **Using both control panels.** RevoHelper and the official control panel can run together. If both change the same setting, the value the laptop accepts takes effect and both interfaces usually reflect it. RevoHelper also works with the official interface closed. See “Always exit” in Settings.
- **Fan curves.** The official presets usually have read-only curves. Switch to a supported Custom mode to edit them.
- **Battery protection and charge limits.** The official battery protection modes and a specific charge percentage limit are separate features. Charge limiting is off by default and takes a few seconds to enable or change. If the battery is already above the limit, RevoHelper holds the current level without forcing a discharge. Charging resumes at least 3 percentage points below the limit and stops at the limit. The feature stays active when minimized or hidden in the tray, pauses on battery power or during sleep, and resumes when you plug in or wake the laptop. Exiting normally restores regular charging.
- **How long a limit lasts.** RevoHelper uses the firmware’s built-in charge hold, leaving the platform state, fans, power settings and keys unchanged. If the battery has reached the limit at shutdown, the firmware can keep charging paused for up to 3 days. Opening RevoHelper resumes normal charge management. RevoHelper cannot actively enforce a limit while closed. After an unexpected exit, a hold can persist for up to about 30 minutes. The developer tested this on a YAOSHI laptop. Results may vary on other models.
- **GPU output.** Changing GPU output requires a restart. Save your work first. RevoHelper leaves the timing of the restart to you.
- **Tuning.** Power and frequency limits depend on the laptop. Overclocking can cause instability. Manual CPU frequency caps apply while RevoHelper is running. A normal exit restores the previous settings.
- **Connecting the cooler before sign-in.** Automatic connection after sign-in works without additional setup. For a connection before sign-in, click “Install / Repair” on the Cooling page. RevoHelper copies itself to the system directory and creates a startup task. This feature does not bundle or unpack a separate program.
- **Cooler readings.** The pump and cooler fan settings show the values saved by the official service. Actual speeds may differ, and after sleep you may still see the previous settings.
- **Internet access and updates.** Since V1.0.4, RevoHelper uses the internet only to check for updates. Communication with the official services stays on your laptop. About 2 minutes after launch, RevoHelper checks GitHub Releases for the latest stable version. After a successful check it checks at most once a day. If the check fails, it retries about 3 hours later. The request includes no account, device, hardware or usage data. The check never downloads, installs or runs an update.
  - When an update is available, click the notice next to the version number on the home screen to open About & announcements. Choose whether to download from GitHub or a mirror. You can check manually at any time with the refresh icon on the home screen or from About & announcements.
  - “Mirror 1” and “Mirror 2” open the release lists on gh-proxy.com and gh-proxy.org respectively. Availability depends on your network. Choose the version and file you want. These third-party sites relay files from this repository’s GitHub Releases, and their ads are unrelated to RevoHelper. Only clicking the buttons opens these sites. Automatic checks go directly to GitHub. You can compare downloads against the SHA-256 value on GitHub.
  - If GitHub is unreachable, the check fails silently and other features keep working. After 15 days of using the current version without a successful connection to GitHub, the home screen displays a one-time reminder that a newer version may be available.
  - Turn off automatic checks under Settings → General to prevent automatic internet access. See the [update code](./src/RevoHelper.App/Updates).
- **Diagnostic reports.** Open Settings → Troubleshooting to generate a brief or full report. The brief version fits within 500 characters for a Bilibili message or comment. Reports omit usernames, computer names, folder paths and network addresses. You can review the entire report before deciding whether to copy or save it.

## Download and run RevoHelper

1. Download `RevoHelper.v1.1.2.zip` from the [latest stable release](https://github.com/AstralMemory/RevoHelper/releases/latest). The `Source Code` archives are for developers. If GitHub is unreachable, you can also use the third-party mirror at `https://gh-proxy.com/https://github.com/AstralMemory/RevoHelper`.
2. Extract the ZIP, run `RevoHelper.exe` and approve the Windows administrator prompt. RevoHelper requires administrator privileges at startup to read certain sensors and frame rates, adjust power limits, manage charging and start with Windows. **RevoHelper is portable and requires no installation.**
   - **Where to keep it.** Create a `RevoHelper` folder in `C:\Program Files`, copy the extracted files there and always run RevoHelper from that folder. Windows will ask for administrator approval. RevoHelper runs with elevated privileges and starts without another prompt when configured to launch with Windows. Other programs can replace files on the desktop or in Downloads without administrator privileges.
   - **Optional file verification.** In PowerShell, run `Get-FileHash "path\to\archive.zip"` using the path to your ZIP. Compare the result with the value after `sha256:` for that file on the GitHub release page. A match confirms that your file matches the published archive. This is especially useful for mirror downloads. Since V1.1.1, GitHub Actions has built and packaged releases from this repository. You can also verify the build provenance with the [GitHub CLI](https://cli.github.com/) by running `gh attestation verify "path\to\archive.zip" --repo AstralMemory/RevoHelper`.
3. **Windows 11 x64 is recommended.** Windows 10 x64 has limited support and may have compatibility issues. Both require the [x64 .NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). If Windows reports a missing runtime, choose **Desktop Runtime**. The standard .NET Runtime alone is insufficient.
4. To update, exit the old version from the tray and run the new one. Your settings carry over. If you enabled startup with Windows, the startup entry will point to the new version. If you use `C:\Program Files`, copy the new files into the existing folder before running them. Opening the new version elsewhere will redirect the startup entry there. Once you confirm the new version works, you can remove the old one.

The application package includes `先阅读我-README.txt` with usage instructions and `Third-Party.txt` with third-party notices. See each release’s notes for the changes in that version.

## Development and open source

Developed and maintained by [Astral Memory](https://github.com/AstralMemory).

This project uses a **Vibe Coding** workflow. ChatGPT and Claude assist primarily with writing code. The developer takes full responsibility for product decisions, design proposals, change approval, UI design, hands-on testing and ongoing maintenance.

RevoHelper will always be free. Its source code is public. Since V1.1.1, GitHub Actions has built and packaged releases from this repository and provided signed build provenance. The project’s own code uses the [MIT License](./LICENSE). Third-party components retain their respective licenses. See the [third-party notices](./THIRD_PARTY_NOTICES.md).

Browse the [application source](./src) or see [BUILDING.md](./BUILDING.md) for build and test instructions and a guide to the directory structure.

## Feedback and discussion

RevoHelper started as a personal project around August 12, 2026. It was released publicly on October 4, 2026 and has seen many improvements since then. Feedback and contributions are welcome.

The developer and users have verified some MECHREVO models. Most reports come from gaming laptops, with some from thin-and-light models. Features vary by model and firmware version, so full support across all configurations cannot be guaranteed.

Report problems through [GitHub Issues](https://github.com/AstralMemory/RevoHelper/issues) or contact [@Astral_Memory on Bilibili](https://space.bilibili.com/3707006445684888).

A helpful report includes the following details.

- Laptop model and year, CPU and GPU models.
- RevoHelper and Windows versions.
- The feature you used, what you expected and what happened.
- Steps to reproduce the issue, with screenshots if useful.
- Optionally, the brief report from Settings → Troubleshooting → Diagnostic report. It already includes the RevoHelper version, laptop model, BIOS, CPU and GPU.

Reports that everything works are helpful too. Please avoid sharing full system reports containing personal information. Reports of problems are particularly valuable because the developer has received few so far and cannot reproduce every setup on one laptop.
