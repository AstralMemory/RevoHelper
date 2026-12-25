using System.Xml.Linq;

namespace RevoHelper.App.Tests.Presentation;

public sealed class ReleasePresentationTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void PerformanceReadback_IsOptionalDiagnosticDetails()
    {
        var details = Named(LoadWindow(), "PerformanceReadbackDetails");
        Assert.Equal("Expander", details.Name.LocalName);
        // Closed until opened: the page expander's style starts closed and nothing here opens it.
        Assert.Null(details.Attribute("IsExpanded"));
        Assert.Equal("{StaticResource PageExpanderStyle}", (string?)details.Attribute("Style"));
        Assert.Equal("读取详情", (string?)details.Elements().Single(e => e.Name.LocalName == "Expander.Header").Elements().Single().Attribute("Text"));
        Assert.Single(details.Descendants(), e => (string?)e.Attribute("Text") == "{Binding PerformanceReadbackText}");
        Assert.DoesNotContain(details.Descendants(), e => e.Name.LocalName is "Button" or "Slider" or "ComboBox" or "CheckBox");
    }

    [Fact]
    public void PerformanceValidation_OnlyShowsInvalidDraftsInRed()
    {
        var notice = Named(LoadWindow(), "PerformanceValidationNotice");
        Assert.Equal("Border", notice.Name.LocalName);
        Assert.Null(notice.Attribute("Visibility"));
        var style = notice.Elements().Single(e => e.Name.LocalName == "Border.Style").Elements().Single();
        // Shown unless the draft is valid, or there is nothing to edit.
        Assert.DoesNotContain(style.Elements(), e => (string?)e.Attribute("Property") == "Visibility");
        Assert.Contains(style.Descendants(), e => e.Name.LocalName == "DataTrigger" && (string?)e.Attribute("Binding") == "{Binding CanEditPowerLimits}" && (string?)e.Attribute("Value") == "False");
        var valid = style.Descendants().Single(e => e.Name.LocalName == "DataTrigger" && (string?)e.Attribute("Binding") == "{Binding IsPerformanceDraftValid}");
        Assert.Equal("True", (string?)valid.Attribute("Value"));
        Assert.Contains(valid.Elements(), e => (string?)e.Attribute("Property") == "Visibility" && (string?)e.Attribute("Value") == "Collapsed");
        var message = notice.Elements().Single(e => e.Name.LocalName == "TextBlock");
        Assert.Equal("{Binding PerformanceValidationText}", (string?)message.Attribute("Text"));
        Assert.Equal("{DynamicResource DangerTextBrush}", (string?)message.Attribute("Foreground"));
    }

    // V1.1.1 S5: red is kept for failures and invalid values. What limits a preset is a note right under its two limits,
    // with the full explanation in the question mark above them, and never inside something that has to be opened.
    [Fact]
    public void PresetLimitNote_StaysInViewWithItsFullExplanationOneHoverAway()
    {
        var window = LoadWindow();
        var note = Named(window, "OemPresetPowerLimitWarning");
        Assert.Equal("超过官方预设的部分不会生效；想突破请用狂暴或自定义模式。", (string?)note.Attribute("Text"));
        Assert.DoesNotContain(note.Ancestors(), e => e.Name.LocalName == "Expander");
        Assert.Same(Named(window, "PowerLimitCard"), note.ElementsBeforeSelf().Last());
        Assert.Equal("可能无法调节超过机械革命官方预设的功耗 PL 值。例如平衡模式默认最高 85 W，该限制无法被突破，但可以向下调整。若想尝试自定义调整，请使用狂暴模式，或在自定义模式方案中细调。",
            (string?)Named(window, "PowerLimitHelp").Attribute("ToolTip"));
    }

    [Fact]
    public void FrequencyDelayNote_SaysHowLongItLastsAndHowLateItShows()
    {
        var row = Named(LoadWindow(), "ProcessorFrequencyLimitToggle").Parent!;
        Assert.Equal("SettingRow", row.Name.LocalName);
        Assert.Equal("仅本次运行有效，退出后恢复；约 5–10 秒生效", (string?)row.Attribute("Note"));
        Assert.DoesNotContain(row.Ancestors(), element => element.Name.LocalName == "Expander");
    }

    [Fact]
    public void AdvancedPerformance_UsesOneCompactReasonAndLocksEveryPart()
    {
        var performance = Named(LoadWindow(), "PerformanceDrawerContent");
        var reason = Named(performance, "PresetAdvancedPerformanceLockNotice");
        Assert.Equal(new[] { "当前档位的显卡功耗由官方预设管理", "切换到自定义模式后，可以调整 TGP、动态加速和频率偏移。" },
            reason.Descendants().Where(e => e.Name.LocalName == "TextBlock").Select(e => (string?)e.Attribute("Text")));
        foreach (var name in new[] { "CustomCpuPl4Row", "CustomCpuTemperatureRow", "CustomCpuMenuRow", "CustomGpuAdvancedPart" })
            Assert.Equal("{Binding CanEditAdvancedPerformance}", (string?)Named(performance, name).Attribute("IsEnabled"));
    }

    [Fact]
    public void DrawerCopy_DeduplicatesAutoApplyAndMovesProtocolToLocalHints()
    {
        var window = LoadWindow();
        var performance = Named(window, "PerformanceDrawerContent");
        // One hint for the whole page, in its header; it names the AMD curve only when that card is shown.
        Assert.Contains("Facts(CurrentFanProfileLabel, PerformanceApplyHintText)",
            File.ReadAllText(Locate("src", "RevoHelper.App", "Presentation", "MainWindowViewModel.PageHeader.cs")), StringComparison.Ordinal);
        Assert.DoesNotContain(performance.Descendants(), e => (string?)e.Attribute("Text") == "{Binding PerformanceApplyHintText}");
        Assert.DoesNotContain(performance.Descendants(), e => (string?)e.Attribute("Text") == "调整后自动应用");
        Assert.DoesNotContain(performance.Descendants(), e => ((string?)e.Attribute("Text") ?? "").Contains("连续拖动", StringComparison.Ordinal));
        var sleep = Named(window, "LightingSleepTimerSelector");
        Assert.Contains("秒值", (string?)sleep.Attribute("ToolTip"), StringComparison.Ordinal);
        Assert.DoesNotContain(window.Descendants(), e => ((string?)e.Attribute("Text") ?? "").StartsWith("官方协议与状态回读", StringComparison.Ordinal));
        Assert.DoesNotContain(performance.Descendants(), e =>
            ((string?)e.Attribute("Text") ?? "").Contains("充电上限", StringComparison.Ordinal));
    }

    // V1.1.1 S5: what a page's last action did is in its header, which every page shares: a success under the title, a
    // failure or anything unconfirmed in full in the notice above the page. Neither can be folded away.
    [Fact]
    public void OperationFeedback_IsInTheHeaderOfEveryPage()
    {
        var window = LoadWindow();
        var drawer = Named(window, "DrawerPanel");
        foreach (var (name, binding) in new[] { ("DrawerSubtitleText", "DrawerSubtitle"), ("DrawerNoticeText", "DrawerNotice") })
        {
            var text = Named(drawer, name);
            Assert.Equal($"{{Binding {binding}}}", (string?)text.Attribute("Text"));
            Assert.DoesNotContain(text.Ancestors(), e => e.Name.LocalName is "Expander" or "ToolTip" or "ScrollViewer");
        }
        Assert.Equal("{Binding HasDrawerNotice, Converter={StaticResource ModeVisibilityConverter}}", (string?)Named(drawer, "DrawerNoticePanel").Attribute("Visibility"));
        // The whole notice shows, whatever its length; the line under the title is cut only with its full text on hovering.
        Assert.Null(Named(drawer, "DrawerNoticeText").Attribute("TextTrimming"));
        Assert.Equal("{Binding DrawerSubtitle}", (string?)Named(drawer, "DrawerSubtitleText").Attribute("ToolTip"));
        var header = File.ReadAllText(Locate("src", "RevoHelper.App", "Presentation", "MainWindowViewModel.PageHeader.cs"));
        foreach (var page in new[] { "Performance", "Fan", "GpuOutput", "Lighting", "LiquidCooling", "Keyboard", "Battery", "DisplayColor" })
            Assert.Contains($"[HomeDrawer.{page}] = new(", header, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ProcessorFrequencyLimitStatusText", false)]
    [InlineData("Experiments.DynamicMessage", false)]
    [InlineData("ShutdownStatusText", false)]
    [InlineData("FanBoostStatusText", false)]
    // The Intel services are a rarely needed part that opens on demand, with their feedback beside their buttons.
    [InlineData("ConflictServiceOperationStatusText", true)]
    [InlineData("Experiments.BootWaterMessage", true)]
    public void OperationFeedback_BesideItsControlsIsNotHiddenOnItsOwn(string binding, bool insideExpander)
    {
        var status = LoadWindow().Descendants().Single(e => (string?)e.Attribute("Text") == "{Binding " + binding + "}");
        Assert.DoesNotContain(status.Ancestors(), e => e.Name.LocalName == "ToolTip");
        Assert.Equal(insideExpander, status.Ancestors().Any(e => e.Name.LocalName == "Expander"));
    }

    [Fact]
    public void ReleaseBranding_UsesUndatedVersion()
    {
        var window = LoadWindow();
        Assert.Equal("{Binding ReleaseBadgeText}", (string?)Named(window, "ReleaseStatusText").Attribute("Text"));
        Assert.Equal("{Binding AppVersionText}", (string?)Named(window, "SettingsVersionFooter").Attribute("Text"));
        var source = File.ReadAllText(Locate("src", "RevoHelper.App", "Presentation", "MainWindowViewModel.cs"));
        Assert.Contains("public string ReleaseVersionText => \"V1.1.1\";", source, StringComparison.Ordinal);
        Assert.Contains("public string ReleaseBadgeText => ReleaseVersionText.Replace(", source, StringComparison.Ordinal);
        Assert.Contains("public string AppVersionText => $\"RevoHelper {ReleaseVersionText} · {UiCopy.OpenSourceAndFree}\";", source, StringComparison.Ordinal);
        foreach (var old in new[] { "BETA · V1", "Beta v1 ·", "Beta v0.0.1", "界面预览 v23" })
        {
            Assert.DoesNotContain(old, window.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(old, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void HomeVersionBadge_UsesACompactBackgroundWithoutShrinkingTheVersionText()
    {
        var window = LoadWindow();
        var badge = Named(window, "ReleaseStatusBadge");
        Assert.Equal("72", (string?)badge.Attribute("MinWidth"));
        Assert.Equal("22", (string?)badge.Attribute("Height"));
        Assert.Equal("8,2", (string?)badge.Attribute("Padding"));
        Assert.Equal("{StaticResource TypeBody}", (string?)Named(window, "ReleaseStatusText").Attribute("FontSize"));
        Assert.Equal("{Binding ReleaseBadgeText}", (string?)Named(window, "ReleaseStatusText").Attribute("Text"));
    }

    [Fact]
    public void HomeSwitchDelayNotice_TakesThePlaceOfTheStatusOnlyWhileSwitching()
    {
        var window = LoadWindow();
        var notice = Named(window, "PlatformSwitchDelayNotice");
        var status = Named(window, "HomeStatusText");
        Assert.Same(status.Parent, notice.Parent);
        Assert.Equal((string?)status.Attribute("Grid.Column"), (string?)notice.Attribute("Grid.Column"));
        Assert.Equal("切换可能需要几秒，请稍候", (string?)notice.Attribute("Text"));
        Assert.Equal("{Binding IsPlatformSwitchPending, Converter={StaticResource ModeVisibilityConverter}}", (string?)notice.Attribute("Visibility"));
        var pending = status.Descendants().Single(e => e.Name.LocalName == "DataTrigger" && (string?)e.Attribute("Binding") == "{Binding IsPlatformSwitchPending}");
        Assert.Equal("True", (string?)pending.Attribute("Value"));
        Assert.Contains(pending.Elements(), e => (string?)e.Attribute("Property") == "Visibility" && (string?)e.Attribute("Value") == "Collapsed");
        // The sensors' own line stays while switching.
        Assert.DoesNotContain("IsPlatformSwitchPending", Named(window, "HomeTelemetryStatusText").ToString(), StringComparison.Ordinal);
        Assert.Equal("Switching can take a few seconds.",
            RevoHelper.App.Presentation.UiTextCatalog.Translate("切换可能需要几秒，请稍候", "en-US"));
    }

    [Fact]
    public void GpuControls_OmitTheExtraPowerExplanationAndDriverCeilingCard()
    {
        var window = LoadWindow();
        Assert.DoesNotContain(window.Descendants(), e => (string?)e.Attribute(Xaml + "Name") == "GpuPowerFeedbackCard");
        Assert.DoesNotContain(window.Descendants(), e => (string?)e.Attribute("Text") == "{Binding GpuPowerStatusText}");
        Assert.DoesNotContain(window.Descendants(), e => ((string?)e.Attribute("Text") ?? "").Contains("松开滑块后应用", StringComparison.Ordinal));
    }

    [Fact]
    public void ReleaseMetadata_UsesV111()
    {
        var project = XDocument.Load(Locate("src", "RevoHelper.App", "RevoHelper.App.csproj"));
        Assert.Equal("1.1.1", project.Descendants("Version").Single().Value);
        Assert.Equal("1.1.1.0", project.Descendants("AssemblyVersion").Single().Value);
        // Above every V1.1.1 snapshot (S8 was 1.1.1.8), so the startup task moves to the release.
        Assert.Equal("1.1.1.10", project.Descendants("FileVersion").Single().Value);
        Assert.Equal("1.1.1+20261225", project.Descendants("InformationalVersion").Single().Value);
        Assert.Empty(project.Descendants("Content"));
    }

    // S10 went out as file version 1.1.0.10 with a badge that still said S9: the label is typed by
    // hand, so it must follow the project version that every export bumps. A release has no snapshot.
    [Fact]
    public void ReleaseLabel_FollowsTheProjectVersion()
    {
        var version = XDocument.Load(Locate("src", "RevoHelper.App", "RevoHelper.App.csproj")).Descendants("Version").Single().Value;
        var beta = version.Split("-beta.");
        var expected = beta.Length == 2 ? $"Beta V{beta[0]} Snapshot {beta[1]}" : $"V{version}";
        var source = File.ReadAllText(Locate("src", "RevoHelper.App", "Presentation", "MainWindowViewModel.cs"));
        Assert.Contains($"public string ReleaseVersionText => \"{expected}\";", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SharedBuildMetadata_UsesTheSameReleaseForCurrentAssemblies()
    {
        var defaults = XDocument.Load(Locate("Directory.Build.props"));
        Assert.Equal("1.1.1", defaults.Descendants("Version").Single().Value);
        Assert.Equal("1.1.1+20261225", defaults.Descendants("InformationalVersion").Single().Value);
        Assert.Equal("Astral Memory", defaults.Descendants("Authors").Single().Value);
    }

    [Fact]
    public void SecondaryDrawers_KeepShortUserCopyInsteadOfImplementationDescriptions()
    {
        var window = LoadWindow();
        foreach (var verbose in new[] { "控制器转接", "OEM 状态接口", "刷新率由 Windows 当前显示路径实时枚举", "系统启动项会回读确认", "Mini LED 局部调光技术的运用" })
            Assert.DoesNotContain(window.Descendants(), e => $"{(string?)e.Attribute("Text")}{(string?)e.Attribute("Title")}{(string?)e.Attribute("Note")}".Contains(verbose, StringComparison.Ordinal));
        // A note is one short line: what does not fit belongs in the row's question mark.
        Assert.All(window.Descendants().Where(e => e.Name.LocalName == "SettingRow").Select(e => (string?)e.Attribute("Note") ?? ""),
            note => Assert.True(note.StartsWith("{Binding ", StringComparison.Ordinal) || note.Length <= 36, note));
    }

    [Fact]
    public void GpuRestartWarning_PreservesSaveWorkAndManualRestartProminently()
    {
        var warning = Named(LoadWindow(), "GpuOutputRestartWarning");
        Assert.Equal("切换后请点“重启”才会生效；开着快速启动时，关机再开机不会生效。请先保存工作，RevoHelper 不会自动重启。", (string?)warning.Attribute("Text"));
        // An amber notice with a warning sign, right above the button that applies the change.
        Assert.Equal("{StaticResource PageNoticeTextStyle}", (string?)warning.Attribute("Style"));
        var notice = warning.Ancestors().First(e => e.Name.LocalName == "Border");
        Assert.Equal("{StaticResource PageNoticeStyle}", (string?)notice.Attribute("Style"));
        Assert.Equal("ApplyGpuOutputModeButton", (string?)notice.ElementsAfterSelf().First().Attribute(Xaml + "Name"));
        Assert.Null(warning.Attribute("Visibility"));
        Assert.DoesNotContain(warning.Ancestors(), e => e.Name.LocalName is "Expander" or "ToolTip");
    }

    [Fact]
    public void HomeFooter_LongStatusRemainsVisibleAndFullTextIsAvailableOnHover()
    {
        var status = Named(LoadWindow(), "HomeStatusText");
        // A line of its own, as wide as the sensors' line beside it leaves.
        Assert.Contains(status.Descendants(), e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == "Text" && (string?)e.Attribute("Value") == "{Binding StatusMessage}");
        Assert.Equal("{Binding StatusMessage}", (string?)status.Attribute("ToolTip"));
        Assert.Equal("CharacterEllipsis", (string?)status.Attribute("TextTrimming"));
        var columns = status.Parent!.Elements().Single(e => e.Name.LocalName == "Grid.ColumnDefinitions").Elements().Select(e => (string?)e.Attribute("Width")).ToArray();
        Assert.Equal("*", columns[int.Parse((string?)status.Attribute("Grid.Column") ?? "0")]);
    }

    private static XDocument LoadWindow()
    {
        var window = XDocument.Load(Locate("src", "RevoHelper.App", "MainWindow.xaml"));
        // Existing safety-copy checks inspect the original display text/binding.
        // Localization wraps these values without changing their control semantics.
        foreach (var attribute in window.Descendants().Attributes())
        {
            var value = attribute.Value;
            const string bindingPrefix = "{presentation:UiText Value=";
            const string textPrefix = "{presentation:UiText '";
            if (value.StartsWith(bindingPrefix, StringComparison.Ordinal))
                attribute.Value = value[bindingPrefix.Length..^1];
            else if (value.StartsWith(textPrefix, StringComparison.Ordinal))
                attribute.Value = value[textPrefix.Length..^2];
        }
        return window;
    }
    private static XElement Named(XContainer container, string name) => container.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == name);

    private static string Locate(params string[] path)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine([directory.FullName, .. path]);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException(Path.Combine(path));
    }
}
