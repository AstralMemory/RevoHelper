using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RevoHelper.App.Presentation;

namespace RevoHelper.App.Tests.Presentation;

public sealed class HomeVisualMarkupTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    // A user at 130 % window scale saw blurry text. An effect on the panel renders all of its text
    // through a bitmap without ClearType, so the shadow lives on a separate layer behind it.
    [Fact]
    public void TheWindowShadowIsNotAppliedToThePanelThatHoldsTheText()
    {
        var document = LoadMainWindowXaml();
        var root = FindNamedElement(document, "WindowLogicalRoot");
        var shadow = FindNamedElement(document, "WindowShadow");
        Assert.DoesNotContain(root.Elements(), element => element.Name.LocalName == "Border.Effect");
        Assert.Equal("Enabled", (string?)root.Attribute("RenderOptions.ClearTypeHint"));
        Assert.Contains(shadow.Elements(), element => element.Name.LocalName == "Border.Effect");
        Assert.Same(root.Parent, shadow.Parent);
        Assert.True(shadow.ElementsAfterSelf().Contains(root), "The shadow must sit behind the panel.");
        Assert.Equal((string?)root.Attribute("CornerRadius"), (string?)shadow.Attribute("CornerRadius"));
        Assert.Equal("False", (string?)shadow.Attribute("IsHitTestVisible"));
    }

    [Fact]
    public void September28_GpuSuperPerformanceControlsAndSliderStepsMatchTheContract()
    {
        var document = LoadMainWindowXaml();
        Assert.Equal("{Binding CanEditGpuPower}", (string?)FindNamedElement(document, "GpuManualPowerPanel").Attribute("IsEnabled"));
        Assert.Equal("{Binding CanEditGpuClockOffsets}", (string?)FindNamedElement(document, "GpuClockOffsetsPanel").Attribute("IsEnabled"));
        Assert.Contains("开启后可调整 TGP、Dynamic Boost 与频率偏移", FindNamedElement(document, "GpuManualPowerPanel").Parent!.ToString(), StringComparison.Ordinal);
        foreach (var name in new[] { "PerformancePl1Slider", "PerformancePl2Slider", "CustomCpuPl4Slider", "GpuTgpSlider", "GpuDynamicBoostSlider" })
        {
            var slider = FindNamedElement(document, name);
            Assert.Equal("5", (string?)slider.Attribute("SmallChange"));
            Assert.Equal("5", (string?)slider.Attribute("LargeChange"));
        }
        foreach (var name in new[] { "GpuCoreOffsetSlider", "GpuMemoryOffsetSlider" })
        {
            var slider = FindNamedElement(document, name);
            Assert.Equal("20", (string?)slider.Attribute("SmallChange"));
            Assert.Equal("20", (string?)slider.Attribute("LargeChange"));
            Assert.Equal("20", (string?)slider.Attribute("TickFrequency"));
            Assert.NotNull(slider.Attribute("Tag"));
        }
        var source = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml.cs"));
        Assert.DoesNotContain("ViewModel.ApplyCustomPerformanceAsync", source);
        Assert.Contains("ViewModel.ApplyCustomPerformanceSettingAsync", source);
    }

    [Fact]
    public void GpuOffsetEditorsUseDedicatedCommandsAndRedGuidanceWithShortDynamicRules()
    {
        var document = LoadMainWindowXaml();
        foreach (var name in new[] { "GpuCoreOffsetSlider", "GpuMemoryOffsetSlider" })
        {
            var slider = FindNamedElement(document, name);
            Assert.Equal("GpuClockOffsetSlider_ValueChanged", (string?)slider.Attribute("ValueChanged"));
            Assert.Contains("{Binding", (string?)slider.Attribute("Maximum"));
        }
        foreach (var name in new[] { "GpuCoreOffsetWarning", "GpuMemoryOffsetWarning" })
            Assert.Equal("#D9363E", (string?)FindNamedElement(document, name).Attribute("Foreground"));
        var rules = (string?)FindNamedElement(document, "DynamicPowerRulesText").Attribute("Text");
        Assert.InRange(rules!.Length, 1, 30);
    }

    [Fact]
    public void MoreProfilesDrawerFocusesOnCrossModeDynamicSavingWithoutDuplicateCustomProfiles()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "MoreProfilesDrawerContent");
        var markup = drawer.ToString();

        Assert.DoesNotContain("自定义档案", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("MoreCustomProfile_Click", markup, StringComparison.Ordinal);
        Assert.Contains("适用于所有性能档位", markup, StringComparison.Ordinal);
        Assert.Contains("最近 10 分钟", markup, StringComparison.Ordinal);
        Assert.Contains("{Binding Experiments.DynamicProgress}", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void LightingCommands_GoThroughTheViewModelQueueInsteadOfTheWindow()
    {
        var source = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml.cs"));
        Assert.Contains("ViewModel.QueueSelectedLightingEdit(powerChange: true)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("lightingAutoApplyLock", source, StringComparison.Ordinal);
        Assert.DoesNotContain("pendingLightingEdits", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PerformanceModeStyles_ShowAnExplicitDisabledState()
    {
        var document = LoadMainWindowXaml();

        foreach (var key in new[] { "ProfileRadioStyle", "StrategyRadioStyle" })
        {
            var style = document.Descendants().Single(element =>
                element.Name.LocalName == "Style" &&
                (string?)element.Attribute(XamlNamespace + "Key") == key);
            var disabledTrigger = style.Descendants().SingleOrDefault(element =>
                element.Name.LocalName == "Trigger" &&
                (string?)element.Attribute("Property") == "IsEnabled" &&
                (string?)element.Attribute("Value") == "False");

            Assert.NotNull(disabledTrigger);
            Assert.Contains(disabledTrigger!.Descendants(), element =>
                element.Name.LocalName == "Setter" &&
                (string?)element.Attribute("Property") == "Opacity");
            Assert.Contains(disabledTrigger.Descendants(), element =>
                element.Name.LocalName == "Setter" &&
                (string?)element.Attribute("Property") == "Cursor" &&
                (string?)element.Attribute("Value") == "Arrow");
        }
    }

    [Fact]
    public void GpuOutputDrawer_ProvidesThreeCapabilityGatedModesAndExplicitApply()
    {
        var document = LoadMainWindowXaml();

        Assert.NotNull(document.Descendants().SingleOrDefault(element =>
            (string?)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "GpuOutputDrawerContent"));
        Assert.Contains("SupportsHybridGpuMode", document.ToString(), StringComparison.Ordinal);
        Assert.Contains("SupportsDiscreteGpuMode", document.ToString(), StringComparison.Ordinal);
        Assert.Contains("SupportsIntegratedGpuMode", document.ToString(), StringComparison.Ordinal);
        Assert.Contains("ApplyGpuOutputMode_Click", document.ToString(), StringComparison.Ordinal);
        Assert.Contains("不会自动重启", document.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void DisplayTabsAreCapabilityGatedInsteadOfShowingUnsupportedMiniLedControls()
    {
        var document = LoadMainWindowXaml();
        var tabs = FindNamedElement(document, "DisplaySettingsTabs");
        var colorTab = FindNamedElement(tabs, "DisplayColorCalibrationTab");
        var featureTab = FindNamedElement(tabs, "DisplayFeatureTab");
        var refreshTab = FindNamedElement(tabs, "DisplayRefreshRateTab");

        Assert.Equal("{Binding DisplaySettingsTabCount}", (string?)tabs.Attribute("Columns"));
        Assert.Contains("SupportsDisplayColorManagement", colorTab.ToString(), StringComparison.Ordinal);
        Assert.Contains("SupportsMiniLedLocalDimming", featureTab.ToString(), StringComparison.Ordinal);
        Assert.Contains("SupportsDisplayRefreshRate", refreshTab.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void OptionalSystemAndPowerRowsUseRuntimeCapabilityVisibility()
    {
        var document = LoadMainWindowXaml();
        var expectedBindings = new Dictionary<string, string>
        {
            ["TouchpadControlCard"] = "SupportsTouchpadToggle",
            ["WebcamControlCard"] = "SupportsWebcamToggle",
            ["CopilotControlRow"] = "SupportsCopilotKeyToggle",
            ["AcAutoBootControlRow"] = "SupportsAcAutoBoot"
        };

        foreach (var (name, binding) in expectedBindings)
            Assert.Contains(binding, FindNamedElement(document, name).ToString(), StringComparison.Ordinal);
    }

    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void Radar_KeepsAxisLabelsAndProvidesDashedReferenceGuides()
    {
        var document = LoadMainWindowXaml();
        var radar = FindNamedElement(document, "RadarCanvas");
        var title = FindNamedElement(document, "RadarTitle");

        var labels = radar
            .Descendants()
            .Where(element => element.Name.LocalName == "TextBlock")
            .Select(element => (string?)element.Attribute("Text"))
            .OfType<string>()
            .ToArray();

        Assert.Equal([
            "{Binding UiCopy.NoiseLabel}",
            "{Binding UiCopy.PerformanceLabel}",
            "{Binding UiCopy.TemperatureLabel}"
        ], labels);
        Assert.Equal("Left", (string?)title.Attribute("HorizontalAlignment"));
        Assert.NotNull(FindNamedElement(radar, "RadarGuideInner"));
        Assert.NotNull(FindNamedElement(radar, "RadarGuideMiddle"));
        Assert.All(
            [FindNamedElement(radar, "RadarGuideInner"), FindNamedElement(radar, "RadarGuideMiddle")],
            guide => Assert.False(string.IsNullOrWhiteSpace((string?)guide.Attribute("StrokeDashArray"))));
        Assert.All(
            ["RadarAxisNoise", "RadarAxisPerformance", "RadarAxisTemperature"],
            name => Assert.False(string.IsNullOrWhiteSpace(
                (string?)FindNamedElement(radar, name).Attribute("StrokeDashArray"))));
    }

    [Fact]
    public void FanEntry_UsesCenteredFanSeparatorAndTextWithoutPurpleCurve()
    {
        var document = LoadMainWindowXaml();
        var content = FindNamedElement(document, "FanEntryContent");
        var icon = FindNamedElement(content, "FanEntryIcon");

        Assert.Equal("Center", (string?)content.Attribute("HorizontalAlignment"));
        Assert.Equal(["|", "{Binding UiCopy.FanAdjustmentTitle}"], content
            .Elements()
            .Where(element => element.Name.LocalName == "TextBlock")
            .Select(element => (string?)element.Attribute("Text"))
            .OfType<string>()
            .ToArray());
        Assert.DoesNotContain(icon.Descendants(), element =>
            element.Name.LocalName == "Path" &&
            string.Equals((string?)element.Attribute("Stroke"), "#8B3DDB", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FanChannelBindings_AreOneWayBecauseSelectionPropertiesAreReadOnly()
    {
        var document = LoadMainWindowXaml();

        foreach (var name in new[] { "CpuFanRadio", "GpuFanRadio" })
        {
            var binding = (string?)FindNamedElement(document, name).Attribute("IsChecked");
            Assert.Contains("Mode=OneWay", binding, StringComparison.Ordinal);
        }
    }

    // S11: the rows take the space the blank band under the entry tiles used to hold, and the wider right padding
    // keeps the readings off the right edge.
    [Fact]
    public void DeviceRows_UseTheirHeightSpacingAndRightInset()
    {
        var document = LoadMainWindowXaml();
        var row = FindNamedElement(document, "DeviceRowBorder");

        Assert.Equal("56", (string?)row.Attribute("Height"));
        Assert.Equal("0,0,0,6", (string?)row.Attribute("Margin"));
        Assert.Equal("9,4,20,4", (string?)row.Attribute("Padding"));
    }

    // S11: the four mode cards are only 5 px taller than in v1.0.9 (two 63 rows instead of 58) and fill the band, so
    // their edges line up with the radar and the status card; the real layout is checked in HomeLayoutRenderTests.
    [Fact]
    public void ModeCards_FillTheBandWithOnlySlightlyTallerRows()
    {
        var group = FindNamedElement(LoadMainWindowXaml(), "ProfileModeGroup");
        var cards = group.Elements().Single(element => element.Name.LocalName == "Grid");
        Assert.Equal("126", (string?)group.Attribute("Height"));
        Assert.Equal(("126", "Center"), ((string?)cards.Attribute("Height"), (string?)cards.Attribute("VerticalAlignment")));
        var rows = cards.Elements().Single(element => element.Name.LocalName == "Grid.RowDefinitions").Elements()
            .Select(row => (string?)row.Attribute("Height")).ToArray();
        Assert.Equal(new[] { "63", "63" }, rows);
    }

    [Fact]
    public void HomeCopy_UsesRevisedPerformanceModeWordingAndMutedCardDescriptions()
    {
        var document = LoadMainWindowXaml();

        Assert.DoesNotContain(document.Descendants(), element =>
            element.Name.LocalName == "TextBlock" &&
            (string?)element.Attribute("Text") == "{Binding UiCopy.HomeTitle}");
        Assert.Equal("{Binding UiCopy.HomeTitle}",
            (string?)FindNamedElement(document, "ProfileModeGroup").Attribute("AutomationProperties.Name"));
        Assert.Contains(document.Descendants(), element =>
            element.Name.LocalName == "RadioButton" &&
            (string?)element.Attribute("Tag") == "balanced" &&
            (string?)element.Attribute("ToolTip") == "{Binding BalancedModeTooltip}" &&
            (string?)element.Attribute("AutomationProperties.HelpText") == "{Binding BalancedModeDescription}");

        var description = FindNamedElement(document, "ProfileDescription");
        Assert.Equal("{DynamicResource ProfileDescriptionBrush}", (string?)description.Attribute("Foreground"));
    }

    [Fact]
    public void HomeProfileArea_UsesCompactCustomPlanPillsAndKeepsEditingInsideCustomMode()
    {
        var document = LoadMainWindowXaml();
        var text = string.Concat(document.DescendantNodes().OfType<XText>().Select(node => node.Value));
        var customEntry = FindNamedElement(document, "CustomProfileSelector");
        var descriptions = document.Descendants()
            .Where(element => element.Name.LocalName == "TextBlock" &&
                              (string?)element.Attribute(XamlNamespace + "Name") == "ProfileDescription")
            .ToArray();

        Assert.DoesNotContain("四个档位 · 狂暴包含两种策略", text, StringComparison.Ordinal);
        Assert.Equal("StackPanel", customEntry.Name.LocalName);
        Assert.Equal("Horizontal", (string?)customEntry.Attribute("Orientation"));
        var planPills = customEntry.Elements()
            .Where(element => element.Name.LocalName == "RadioButton")
            .ToArray();
        // S13: five slots, like the official console.
        Assert.Equal(5, planPills.Length);
        Assert.Equal(["1", "2", "3", "4", "5"], planPills
            .Select(element => (string?)element.Attribute("Content"))
            .OfType<string>()
            .ToArray());
        Assert.All(planPills, pill =>
            Assert.Equal("{StaticResource CustomPlanRadioStyle}", (string?)pill.Attribute("Style")));
        var customProfile = document.Descendants().Single(element =>
            element.Name.LocalName == "RadioButton" && (string?)element.Attribute("Tag") == "custom");
        Assert.Equal("{Binding CustomModeTooltip}", (string?)customProfile.Attribute("ToolTip"));
        Assert.Equal("{Binding UiCopy.CustomDescription}", (string?)customProfile.Attribute("AutomationProperties.HelpText"));
        Assert.DoesNotContain(document.Descendants(), element =>
            (string?)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) ==
            "CustomProfileSettingsButton");
        Assert.DoesNotContain(document.Descendants(), element =>
            element.Name.LocalName == "TextBlock" && (string?)element.Attribute("Text") == "方案设置");
        var codeBehind = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml.cs"));
        Assert.Contains("OpenPerformanceAsync", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("CustomProfileSettings_Click", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("PreviewQuickAction", codeBehind, StringComparison.Ordinal);
        Assert.NotEmpty(descriptions);
    }

    [Fact]
    public void HomeProfileDescriptionsUseDedicatedLighterMutedBrush()
    {
        var document = LoadMainWindowXaml();
        var descriptionBrush = document.Descendants().Single(element =>
            element.Name.LocalName == "SolidColorBrush" &&
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Key" && attribute.Value == "ProfileDescriptionBrush"));

        Assert.Equal("#8592A5", (string?)descriptionBrush.Attribute("Color"));
    }

    [Fact]
    public void RadarHelp_ShowsTradeoffExplanationNextToReferenceTitle()
    {
        var document = LoadMainWindowXaml();
        var title = FindNamedElement(document, "RadarTitle");
        var help = FindNamedElement(document, "RadarHelp");
        var tooltipText = FindNamedElement(help, "RadarHelpTooltipText");
        var tooltip = (string?)tooltipText.Attribute("Text");

        Assert.Equal("{Binding UiCopy.ProfileTendencyTitle}", (string?)title.Attribute("Text"));
        Assert.Equal("Wrap", (string?)tooltipText.Attribute("TextWrapping"));
        Assert.Contains("不可能三角", tooltip, StringComparison.Ordinal);
        Assert.Contains("水冷", tooltip, StringComparison.Ordinal);
        Assert.Contains("风压式散热器", tooltip, StringComparison.Ordinal);
        Assert.Contains("仅供大致参考", tooltip, StringComparison.Ordinal);
        Assert.Contains("风扇曲线上微调", tooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void RadarHelp_IsCompactAndTheSmallerRadarSitsAtTheRight()
    {
        var document = LoadMainWindowXaml();
        var help = FindNamedElement(document, "RadarHelp");
        var radar = FindNamedElement(document, "RadarCanvas");
        var scale = radar.Descendants().Single(element => element.Name.LocalName == "ScaleTransform");

        Assert.Equal("11", (string?)help.Attribute("Width"));
        Assert.Equal("11", (string?)help.Attribute("Height"));
        Assert.Equal("Right", (string?)radar.Attribute("HorizontalAlignment"));
        Assert.Equal(("102", "67"), ((string?)radar.Attribute("Width"), (string?)radar.Attribute("Height")));
        // Only the drawing shrinks; the axis names keep their font size outside the scaled part.
        Assert.Equal(("0.5", "0.5"), ((string?)scale.Attribute("ScaleX"), (string?)scale.Attribute("ScaleY")));
        Assert.All(new[] { "RadarPerformanceLabel", "RadarTemperatureLabel" }, name =>
            Assert.Equal("{StaticResource TypeMini}", (string?)FindNamedElement(radar, name).Attribute("FontSize")));
    }

    [Fact]
    public void HomeQuickControls_ExposeInteractiveCoreAndSecondaryEntryCards()
    {
        var document = LoadMainWindowXaml();
        var panel = FindNamedElement(document, "HomeQuickControlsPanel");
        var expectedNames = new[]
        {
            "GpuOutputQuickEntry", "LightingQuickEntry", "WaterCoolingQuickEntry", "KeyboardQuickEntry",
            "BatteryHealthQuickEntry", "DisplayColorQuickEntry", "OtherQuickEntry"
        };

        Assert.All(expectedNames, name =>
        {
            var entry = FindNamedElement(panel, name);
            Assert.Null(entry.Attribute("IsHitTestVisible"));
            Assert.Equal("QuickAction_Click", (string?)entry.Attribute("Click"));
            Assert.Equal("{StaticResource QuickActionCardStyle}", (string?)entry.Attribute("Style"));
            var content = entry.Elements().Single();
            Assert.Equal("Grid", content.Name.LocalName);
        });

        foreach (var name in expectedNames)
        {
            Assert.Equal("0", (string?)FindNamedElement(panel, name).Attribute("Grid.Row"));
        }

        Assert.All(expectedNames, name =>
            Assert.Equal("1", (string?)FindNamedElement(panel, name).Attribute("Grid.ColumnSpan")));

        var labels = panel.Descendants()
            .Where(element => element.Name.LocalName == "TextBlock")
            .Select(element => (string?)element.Attribute("Text"))
            .OfType<string>()
            .ToArray();
        Assert.Contains("{Binding UiCopy.GpuOutputTitle}", labels);
        Assert.Contains("{Binding UiCopy.LightingTitle}", labels);
        Assert.Contains("{Binding UiCopy.LiquidCoolingTitle}", labels);
        Assert.Contains("{Binding UiCopy.KeyboardTitle}", labels);
        Assert.Contains("{Binding UiCopy.BatteryTitle}", labels);
        Assert.Contains("{Binding UiCopy.DisplayTitle}", labels);
        Assert.Contains("{Binding UiCopy.OtherTitle}", labels);
        Assert.Equal("电源", (string?)FindNamedElement(panel, "BatteryHealthQuickEntry").Attribute("ToolTip"));
        Assert.All(
            new[] { "GpuOutputQuickTitle", "LightingQuickTitle", "WaterCoolingQuickTitle", "KeyboardQuickTitle", "BatteryHealthQuickTitle", "DisplayColorQuickTitle", "OtherQuickTitle" },
            name =>
            {
                var title = FindNamedElement(panel, name);
                Assert.Equal("{StaticResource QuickActionTitleStyle}", (string?)title.Attribute("Style"));
            });

        // Microsoft YaHei has no semibold, so SemiBold would turn the small Chinese titles bold.
        var titleStyle = document.Descendants().Single(element => (string?)element.Attribute(XamlNamespace + "Key") == "QuickActionTitleStyle");
        Assert.Contains(titleStyle.Elements(), setter => (string?)setter.Attribute("Property") == "FontWeight" && (string?)setter.Attribute("Value") == "Medium");

        var row = panel.Descendants().First(element => element.Name.LocalName == "RowDefinition");
        Assert.True(double.Parse((string?)row.Attribute("Height") ?? "0") >= 64);
        var waterIcon = FindNamedElement(panel, "WaterCoolingQuickIcon");
        Assert.Equal("Path", waterIcon.Name.LocalName);
    }

    [Fact]
    public void QuickControlDrawers_ExposeFiveWorkingPanelsAndHandlers()
    {
        var document = LoadMainWindowXaml();
        var codeBehind = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "RevoHelper.App", "MainWindow.xaml.cs"));

        Assert.All(
            new[] { "LightingDrawerContent", "LiquidCoolingDrawerContent", "KeyboardDrawerContent", "BatteryDrawerContent", "DisplayColorDrawerContent" },
            name => Assert.Equal("Collapsed", (string?)FindNamedElement(document, name).Attribute("Visibility")));
        Assert.Contains("OpenLightingAsync", codeBehind, StringComparison.Ordinal);
        Assert.Contains("OpenLiquidCoolingAsync", codeBehind, StringComparison.Ordinal);
        Assert.Contains("OpenKeyboardControlsAsync", codeBehind, StringComparison.Ordinal);
        Assert.Contains("OpenBatteryAsync", codeBehind, StringComparison.Ordinal);
        Assert.Contains("OpenDisplayAsync", codeBehind, StringComparison.Ordinal);
        Assert.Contains("LightingZonePower_Click", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("KeyboardLighting_Click", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("KeyboardLighting_Checked", codeBehind, StringComparison.Ordinal);
        Assert.Contains("LiquidFan_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("BatteryMode_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("DisplayColor_Click", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void LightingDrawer_ExposesCompleteWorkingEditorInsteadOfSingleToggle()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "LightingDrawerContent");
        var text = string.Join(" ", drawer.Descendants().Select(element =>
            (string?)element.Attribute("Text") ?? (string?)element.Attribute("Content")));
        var codeBehind = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "RevoHelper.App", "MainWindow.xaml.cs"));

        foreach (var name in new[]
                 {
                     "LightingKeyboardTab", "LightingCoastTab", "LightingLogoTab", "LightingWaterTab",
                     "LightingEffectChips", "LightingStatusLine", "LightingColorHexBox", "LightingBrightnessSlider", "LightingSpeedSlider",
                     "LightingZonePowerToggle", "LightingSleepTimerSelector", "KeyboardLightingProfilesSection",
                     "KeyboardLightingProfileActionsSection", "SaveLightingProfileButton", "ImportLightingProfileButton",
                     "ExportLightingProfileButton"
                 })
            FindNamedElement(drawer, name);
        foreach (var label in new[]
                 {
                     "键盘灯光方案", "机器最初始默认背光", "耀世流光", "冰海呼吸", "静夜微光",
                     "键盘与灯带自动熄灯",
                     "保存为我的方案"
                 })
            Assert.Contains(label, text, StringComparison.Ordinal);
        Assert.Contains("官方协议与状态回读均使用秒值",
            (string?)FindNamedElement(drawer, "LightingSleepTimerSelector").Attribute("ToolTip"), StringComparison.Ordinal);
        Assert.DoesNotContain("多区联动", text, StringComparison.Ordinal);
        Assert.Contains("LightingZoneTab_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("LightingZonePower_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("LightingEffect_SelectionChanged", codeBehind, StringComparison.Ordinal);
        Assert.Contains("LightingSlider_ValueChanged", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("ApplyLighting_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("LightingSleepTimer_SelectionChanged", codeBehind, StringComparison.Ordinal);
        Assert.Contains("ImportLightingProfile_Click", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("if (!IsLoaded || !ViewModel.CanApplyLighting) return;", codeBehind, StringComparison.Ordinal);
        Assert.Contains("comboBox.IsDropDownOpen", codeBehind, StringComparison.Ordinal);
        Assert.Contains("{Binding LightingEditorApplyHint}", drawer.ToString(), StringComparison.Ordinal);
        Assert.Contains("var profileIndex = ViewModel.SelectedCustomProfileIndex;", codeBehind, StringComparison.Ordinal);
        Assert.Contains("profileIndex == ViewModel.SelectedCustomProfileIndex", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("if (!IsLoaded || !ViewModel.IsPerformanceApplyEnabled) return;", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("if (!IsLoaded || !ViewModel.CanEditFanSettings) return;", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void LightingDrawer_UserSelectionsCommitNewValueBeforeAutoApply()
    {
        var codeBehind = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "RevoHelper.App", "MainWindow.xaml.cs"));
        var effectHandler = SliceMethod(codeBehind, "private void LightingEffect_SelectionChanged", "private void LightingDirection_SelectionChanged");
        var directionHandler = SliceMethod(codeBehind, "private void LightingDirection_SelectionChanged", "private void LightingSlider_ValueChanged");
        var sleepHandler = SliceMethod(codeBehind, "private void LightingSleepTimer_SelectionChanged", "private bool IsUserComboBoxSelection");

        AssertAssignmentPrecedesApply(effectHandler, "ViewModel.SelectedLightingEffect = effect;", "ViewModel.QueueSelectedLightingEdit();");
        AssertAssignmentPrecedesApply(directionHandler, "ViewModel.SelectedLightingDirection = direction;", "ViewModel.QueueSelectedLightingEdit();");
        AssertAssignmentPrecedesApply(sleepHandler, "ViewModel.LightingSleepSeconds = seconds;", "ViewModel.QueueLightingSleepTimer();");
    }

    [Fact]
    public void LightingDrawer_SelectionsMadeByEditorSyncDoNotWrite()
    {
        var codeBehind = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "RevoHelper.App", "MainWindow.xaml.cs"));
        var effectHandler = SliceMethod(codeBehind, "private void LightingEffect_SelectionChanged", "private void LightingDirection_SelectionChanged");
        var directionHandler = SliceMethod(codeBehind, "private void LightingDirection_SelectionChanged", "private void LightingSlider_ValueChanged");
        var sleepHandler = SliceMethod(codeBehind, "private void LightingSleepTimer_SelectionChanged", "private bool IsUserComboBoxSelection");

        Assert.Contains("ViewModel.IsSynchronizingLightingEditor", effectHandler, StringComparison.Ordinal);
        Assert.Contains("IsUserLightingComboBoxSelection(sender)", directionHandler, StringComparison.Ordinal);
        Assert.Contains("IsUserLightingComboBoxSelection(sender)", sleepHandler, StringComparison.Ordinal);
        Assert.Contains("comboBox.IsDropDownOpen || comboBox.IsKeyboardFocusWithin", codeBehind, StringComparison.Ordinal);
        Assert.Contains("!ViewModel.IsSynchronizingLightingEditor", codeBehind, StringComparison.Ordinal);
    }

    private static string SliceMethod(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"Unable to locate method slice {startMarker}.");
        return source[start..end];
    }

    [Fact]
    public void LightingDrawer_EffectsAreOneClickChipsWithoutInnerScrolling()
    {
        var document = LoadMainWindowXaml();
        var chips = FindNamedElement(document, "LightingEffectChips");
        Assert.Equal("{StaticResource LightingEffectChipStyle}", (string?)chips.Attribute("ItemContainerStyle"));
        Assert.Contains("ItemsPresenter", chips.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("ScrollViewer", chips.ToString(), StringComparison.Ordinal);
        Assert.Contains("UniformGrid", chips.ToString(), StringComparison.Ordinal);
        var source = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml.cs"));
        Assert.Contains("LightingColorHexBox.IsKeyboardFocusWithin", source);
    }

    private static void AssertAssignmentPrecedesApply(string method, string assignment, string apply)
    {
        var assignmentIndex = method.IndexOf(assignment, StringComparison.Ordinal);
        var applyIndex = method.IndexOf(apply, StringComparison.Ordinal);
        Assert.True(assignmentIndex >= 0, $"Missing explicit selection commit: {assignment}");
        Assert.True(applyIndex > assignmentIndex, $"{assignment} must occur before {apply}.");
    }

    [Fact]
    public void LightingDrawer_ActionButtonsUseCompactTypography()
    {
        var drawer = FindNamedElement(LoadMainWindowXaml(), "LightingDrawerContent");
        foreach (var name in new[]
                 {
                     "SaveLightingProfileButton",
                     "ExportLightingProfileButton", "ImportLightingProfileButton"
                 })
        {
            var button = FindNamedElement(drawer, name);
            Assert.Equal("{StaticResource TypeCaption}", (string?)button.Attribute("FontSize"));
        }
    }

    [Fact]
    public void LightingDrawer_ShowsOnlyTheColorSurfaceThatMatchesTheSelectedEffect()
    {
        var drawer = FindNamedElement(LoadMainWindowXaml(), "LightingDrawerContent");
        var colorEditor = FindNamedElement(drawer, "LightingColorEditor");
        var firmwarePalette = FindNamedElement(drawer, "FirmwareLightingPalettePreview");
        var oemNotice = FindNamedElement(drawer, "OemDefaultLightingNotice");
        var waterNotice = FindNamedElement(drawer, "WaterDynamicColorNotice");

        Assert.Null((string?)colorEditor.Attribute("IsEnabled"));
        Assert.Contains("CanEditLightingColor", colorEditor.ToString(), StringComparison.Ordinal);
        Assert.Contains("IsFirmwarePaletteLightingEffectSelected", firmwarePalette.ToString(), StringComparison.Ordinal);
        Assert.Equal(7, firmwarePalette.Descendants().Count(element =>
            element.Name.LocalName == "Border" &&
            ((string?)element.Attribute("Tag"))?.StartsWith("#", StringComparison.Ordinal) == true));
        Assert.Contains("IsOemDefaultLightingEffectSelected", oemNotice.ToString(), StringComparison.Ordinal);
        Assert.Contains("不会应用下方自选参数", (string?)oemNotice.Attribute("Text"), StringComparison.Ordinal);
        Assert.Equal("此水冷灯效使用固定颜色，不能自选配色。",
            (string?)waterNotice.Attribute("Text"));
    }

    [Fact]
    public void LightingDrawer_HidesIrrelevantParametersInsteadOfRenderingDisabledControls()
    {
        var drawer = FindNamedElement(LoadMainWindowXaml(), "LightingDrawerContent");
        var parameters = FindNamedElement(drawer, "LightingEffectParameterEditor");
        var direction = FindNamedElement(drawer, "LightingDirectionEditor");

        Assert.Contains("IsOemDefaultLightingEffectSelected", parameters.ToString(), StringComparison.Ordinal);
        Assert.Contains("CanSelectLightingDirection", direction.ToString(), StringComparison.Ordinal);
        Assert.Null((string?)direction.Attribute("IsEnabled"));
    }

    [Fact]
    public void QuickControlCheckBoxes_BindReadOnlyViewModelStateOneWay()
    {
        var document = LoadMainWindowXaml();
        var checkBoxes = document.Descendants().Where(element => element.Name.LocalName == "CheckBox").ToArray();

        Assert.All(
            new[] { "IsWinKeyEnabled", "IsFnKeyEnabled", "IsOsdEnabled" },
            propertyName =>
            {
                var checkBox = Assert.Single(
                    checkBoxes,
                    element => ((string?)element.Attribute("IsChecked"))?.Contains(propertyName, StringComparison.Ordinal) == true);
                Assert.Contains("Mode=OneWay", (string?)checkBox.Attribute("IsChecked"), StringComparison.Ordinal);
            });
    }

    [Fact]
    public void KeyboardLightingKeepsOnlyTheZoneEditorPowerToggleAndPreservesProfiles()
    {
        var document = LoadMainWindowXaml();
        Assert.DoesNotContain(document.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "KeyboardLightingToggle");
        var drawer = FindNamedElement(document, "LightingDrawerContent");
        var power = Assert.Single(drawer.Descendants(), element =>
            element.Name.LocalName == "CheckBox" && (string?)element.Attribute("Click") == "LightingZonePower_Click");
        Assert.Equal("LightingZonePowerToggle", (string?)power.Attribute(Xaml + "Name"));
        Assert.Contains("IsSelectedLightingZoneEnabled", (string?)power.Attribute("IsChecked"));
        Assert.Equal("{Binding CanToggleSelectedLightingZonePower}", (string?)power.Attribute("IsEnabled"));
        Assert.DoesNotContain(power.Ancestors(), element =>
            ((string?)element.Attribute("IsEnabled"))?.Contains("CanApplyLighting", StringComparison.Ordinal) == true);
        var profiles = FindNamedElement(document, "KeyboardLightingProfilesSection");
        Assert.DoesNotContain(profiles.Descendants(), element => element.Name.LocalName == "CheckBox");
        Assert.Contains(profiles.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "OemDefaultLightingButton");
        Assert.Equal(new[] { "revo-flow", "ice-breath", "quiet-night" },
            profiles.Descendants().Where(element => (string?)element.Attribute("Click") == "LightingPreset_Click")
                .Select(element => (string?)element.Attribute("Tag")));
    }

    [Fact]
    public void KeyboardDrawer_RestoresAllOfficialSystemAndKeyControls()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "KeyboardDrawerContent");
        var text = string.Join(" ", drawer.Descendants().Select(element =>
            (string?)element.Attribute("Text") ?? (string?)element.Attribute("Content")));

        foreach (var label in new[] { "Wi-Fi 开关", "蓝牙开关", "触摸板开关", "网络摄像头开关", "Win 键", "OSD 开关", "Fn 功能键", "Copilot 键" })
            Assert.Contains(label, text, StringComparison.Ordinal);
        AssertDrawerContentUsesSymmetricStretchLayout(FindNamedElement(document, "KeyboardControlsStack"));
    }

    [Fact]
    public void KeyboardAndPowerDrawers_RenderLabelsOutsideToggleOnlyTemplates()
    {
        var document = LoadMainWindowXaml();
        var toggleStyle = document.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            (string?)element.Attribute(XamlNamespace + "Key") == "SettingsToggleStyle");
        Assert.DoesNotContain(toggleStyle.Descendants(), element => element.Name.LocalName == "ContentPresenter");

        foreach (var name in new[]
                 {
                     "WifiSettingLabel", "BluetoothSettingLabel", "TouchpadSettingLabel", "WebcamSettingLabel",
                     "WinKeySettingLabel", "OsdSettingLabel", "FnSettingLabel", "CopilotSettingLabel",
                     "UsbChargingSettingLabel", "AcAutoBootSettingLabel", "HighPerformanceSettingLabel", "DeepSleepSettingLabel"
                 })
            Assert.Equal("TextBlock", FindNamedElement(document, name).Name.LocalName);

        var keyboard = FindNamedElement(document, "KeyboardDrawerContent");
        var power = FindNamedElement(document, "BatteryDrawerContent");
        Assert.All(keyboard.Descendants().Concat(power.Descendants()).Where(element =>
                element.Name.LocalName == "CheckBox" &&
                ((string?)element.Attribute("Style"))?.Contains("SettingsToggleStyle", StringComparison.Ordinal) == true),
            toggle => Assert.Null((string?)toggle.Attribute("Content")));
        Assert.DoesNotContain(power.Descendants(), element =>
            (string?)element.Attribute(XamlNamespace + "Name") == "ApplyBatteryChargeLimitButton");
    }

    [Fact]
    public void PowerDrawer_CoversOfficialFeaturesWithoutExposingUnsupportedChargeCeiling()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "BatteryDrawerContent");
        var text = string.Join(" ", drawer.Descendants().Select(element =>
            (string?)element.Attribute("Text") ?? (string?)element.Attribute("Content")));

        foreach (var label in new[] { "关机下使用 USB 供电", "来电自动开机", "Windows 电源模式跟随", "深度睡眠", "长效模式", "均衡模式", "工作站模式" })
            Assert.Contains(label, text, StringComparison.Ordinal);
        Assert.DoesNotContain("充电上限", text, StringComparison.Ordinal);
        Assert.DoesNotContain(drawer.Descendants(), element =>
            (string?)element.Attribute(XamlNamespace + "Name") is "BatteryChargeLimitCard" or "BatteryChargeLimitSlider");
        AssertDrawerContentUsesSymmetricStretchLayout(FindNamedElement(document, "PowerControlsStack"));
    }

    // V1.0.8 Snapshot 6: the option is a row of the general card, the first thing settings shows.
    // A section of its own pushed the window scale selector out of view.
    // Snapshot 8, option B as the user chose it: a pill that is both the status and the one-time
    // exit, red while the official window or tray runs, and the long-term switch as its own row.
    [Fact]
    public void SettingsDrawer_PutsTheOfficialConsoleExitInTheGeneralCard()
    {
        var document = LoadMainWindowXaml();
        var children = FindNamedElement(document, "SettingsDrawerContent").Elements().Single().Elements().ToList();
        var general = children.FindIndex(element => (string?)element.Attribute("Text") == "常规");
        var row = FindNamedElement(document, "OfficialConsoleExitRow");
        var longTerm = FindNamedElement(document, "LongTermOfficialConsoleExitRow");

        Assert.Equal(0, general);
        Assert.Contains(children[general + 1].Descendants(), element => element == row);
        Assert.Contains(children[general + 1].Descendants(), element => element == longTerm);
        Assert.Equal("界面与窗口", (string?)children[general + 2].Attribute("Text"));

        var pill = FindNamedElement(row, "ExitOfficialConsoleButton");
        Assert.Contains("OfficialConsoleExitButtonText", (string?)pill.Attribute("Content"), StringComparison.Ordinal);
        Assert.Equal("ExitOfficialConsole_Click", (string?)pill.Attribute("Click"));
        Assert.Equal("{Binding CanExitOfficialConsoleNow}", (string?)pill.Attribute("IsEnabled"));
        var style = pill.Descendants().Single(element => element.Name.LocalName == "Style");
        Assert.Equal("{StaticResource StatusPillButtonStyle}", (string?)style.Attribute("BasedOn"));
        var running = style.Descendants().Single(element => element.Name.LocalName == "DataTrigger");
        Assert.Equal("{Binding IsOfficialFrontendRunning}", (string?)running.Attribute("Binding"));
        Assert.Equal("{DynamicResource DangerTextBrush}", (string?)running.Elements()
            .Single(setter => (string?)setter.Attribute("Property") == "Foreground").Attribute("Value"));

        var toggle = FindNamedElement(longTerm, "ExitOfficialConsoleToggle");
        Assert.Equal("{Binding ExitOfficialConsole, Mode=TwoWay}", (string?)toggle.Attribute("IsChecked"));
        // Its focus ring comes from the switch style, like every other settings switch.
        Assert.Equal("{StaticResource SettingsToggleStyle}", (string?)toggle.Attribute("Style"));
        Assert.Null(toggle.Attribute("FocusVisualStyle"));

        // Snapshot 9: no line between the rows, and a grey title, since long-term exit belongs to the row above.
        Assert.Same(longTerm, row.ElementsAfterSelf().First());
        var longTermTitle = longTerm.Descendants().First(element => element.Name.LocalName == "TextBlock");
        Assert.Equal("长期退出", (string?)longTermTitle.Attribute("Text"));
        Assert.Equal("{DynamicResource MutedBrush}", (string?)longTermTitle.Attribute("Foreground"));
        Assert.Null(longTermTitle.Attribute("FontWeight"));

        // Both explain themselves on hovering a question mark, like the update check above them.
        Assert.Contains("后台服务和 OSD 热键保留", HelpIconText(row, "OfficialConsoleExitHelpIcon"), StringComparison.Ordinal);
        Assert.Contains("打开时也会马上退出一次", HelpIconText(longTerm, "LongTermOfficialConsoleExitHelpIcon"), StringComparison.Ordinal);
    }

    private static string HelpIconText(XElement scope, string name)
    {
        var icon = FindNamedElement(scope, name);
        Assert.Equal(PresentationNamespace + "HelpMark", icon.Name);
        return string.Join(" ", icon.Descendants().Select(element => (string?)element.Attribute("Text")).OfType<string>());
    }

    private static readonly XNamespace PresentationNamespace = "clr-namespace:RevoHelper.App.Presentation";

    // Snapshot 9: without the dotted box, keyboard users saw no focus at all. The pill and every
    // settings switch draw their own ring instead, and only when focus came from the keyboard.
    [Theory]
    [InlineData("StatusPillButtonStyle")]
    [InlineData("SettingsToggleStyle")]
    public void PillAndSwitches_ShowAFocusRingForTheKeyboardOnly(string key)
    {
        var style = FindStyle(LoadMainWindowXaml(), key);

        Assert.Equal("{x:Null}", SetterValue(style, "FocusVisualStyle"));
        Assert.Equal("True", SetterValue(style, "presentation:KeyboardFocusCue.IsEnabled"));
        Assert.Equal("Collapsed", (string?)FindNamedElement(style, "FocusRing").Attribute("Visibility"));
        var shown = style.Descendants().Single(element => element.Name.LocalName == "Trigger" &&
            (string?)element.Attribute("Property") == "presentation:KeyboardFocusCue.IsShown");
        Assert.Equal("True", (string?)shown.Attribute("Value"));
        var reveal = Assert.Single(shown.Elements());
        Assert.Equal("FocusRing", (string?)reveal.Attribute("TargetName"));
        Assert.Equal("Visibility", (string?)reveal.Attribute("Property"));
        Assert.Equal("Visible", (string?)reveal.Attribute("Value"));
    }

    // Snapshot 9: every question mark is centred by its ink, since its line box left it about a pixel
    // low, and Tab stops on it, so its explanation opens from the keyboard as well as on hovering. Each
    // is a HelpMark named for its row, so a screen reader reads more than "?". V1.0.8: the text fills
    // its circle and centres its line, which lands to a fraction of a pixel; a centred box did not.
    [Fact]
    public void QuestionMarks_SitInTheMiddleAndOpenFromTheKeyboard()
    {
        var document = LoadMainWindowXaml();
        var marks = document.Descendants().Where(element =>
            element.Name.LocalName == "TextBlock" && (string?)element.Attribute("Text") == "?").ToList();

        Assert.Equal(11, marks.Count);
        foreach (var mark in marks)
        {
            Assert.Equal("True", (string?)mark.Attribute(PresentationNamespace + "InkCenter.IsEnabled"));
            Assert.Equal("Center", (string?)mark.Attribute("TextAlignment"));
            Assert.Null(mark.Attribute("HorizontalAlignment"));
            var icon = mark.Parent!;
            Assert.Equal(PresentationNamespace + "HelpMark", icon.Name);
            Assert.Null(icon.Attribute("Style"));
            Assert.False(string.IsNullOrWhiteSpace((string?)icon.Attribute("AutomationProperties.Name")));
            Assert.True(icon.Attribute("ToolTip") is not null ||
                        icon.Elements().Any(element => element.Name.LocalName == "Border.ToolTip"));
        }
        Assert.DoesNotContain(document.Descendants(), element =>
            (string?)element.Attribute("Style") == "{StaticResource HelpIconStyle}");

        var style = Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "Style" && (string?)element.Attribute("TargetType") == "presentation:HelpMark");
        Assert.Null(style.Attribute(XamlNamespace + "Key"));
        Assert.Equal("Help", SetterValue(style, "Cursor"));
        Assert.Equal("True", SetterValue(style, "Focusable"));
        Assert.Equal("True", SetterValue(style, "ToolTipService.ShowsToolTipOnKeyboardFocus"));
        Assert.Equal("{StaticResource HelpIconFocusVisualStyle}", SetterValue(style, "FocusVisualStyle"));
        Assert.Contains(FindStyle(document, "HelpIconFocusVisualStyle").Descendants(),
            element => element.Name.LocalName == "Ellipse");
    }

    private static XElement FindStyle(XDocument document, string key) =>
        document.Descendants().Single(element =>
            element.Name.LocalName == "Style" && (string?)element.Attribute(XamlNamespace + "Key") == key);

    private static string? SetterValue(XElement style, string property) =>
        (string?)style.Elements().SingleOrDefault(setter =>
            setter.Name.LocalName == "Setter" && (string?)setter.Attribute("Property") == property)?.Attribute("Value");

    // The user asked for the update check details to show only on hovering a question mark.
    [Fact]
    public void SettingsDrawer_ShowsTheUpdateCheckDetailsOnHoveringTheQuestionMark()
    {
        var document = LoadMainWindowXaml();
        var icon = FindNamedElement(document, "AutomaticUpdateCheckHelpIcon");

        var details = Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute("Text") == "{Binding UiCopy.AutomaticUpdateCheckDescription}");
        Assert.Contains(details, icon.Descendants());
        Assert.Equal(PresentationNamespace + "HelpMark", icon.Name);
        // The tooltip binds to the window's data only once it opens, so the screen reader text is set here.
        Assert.Equal("{Binding UiCopy.AutomaticUpdateCheckDescription}", (string?)icon.Attribute("AutomationProperties.HelpText"));
    }

    // Snapshot 9 review: the P/E switch waits for the overall frequency limit, but its question mark
    // must stay reachable, so only the switch is disabled and the title greys meanwhile. S10: it also waits for a
    // value, since "不限" is only offered as one cap for every core.
    [Fact]
    public void SeparateCoreLimit_DisablesOnlyItsSwitchUntilTheOverallLimitIsOn()
    {
        var row = FindNamedElement(LoadMainWindowXaml(), "SeparateCoreFrequencyLimitRow");
        var toggle = FindNamedElement(row, "SeparateCoreFrequencyLimitToggle");

        Assert.Null(row.Attribute("IsEnabled"));
        Assert.Equal("{Binding CanToggleSeparateCoreFrequencyLimits}", (string?)toggle.Attribute("IsEnabled"));
        Assert.Equal([toggle], row.Descendants().Where(element => element.Attribute("IsEnabled") is not null));
        var title = row.Descendants().First(element =>
            element.Name.LocalName == "TextBlock" && (string?)element.Attribute("Text") == "分别限制 P 核与 E 核");
        Assert.Null(title.Attribute("Foreground"));
        var dim = title.Descendants().Single(element => element.Name.LocalName == "DataTrigger");
        Assert.Equal("{Binding CanToggleSeparateCoreFrequencyLimits}", (string?)dim.Attribute("Binding"));
        Assert.Equal("False", (string?)dim.Attribute("Value"));
        Assert.Equal("{DynamicResource MutedBrush}", (string?)dim.Elements().Single().Attribute("Value"));
        Assert.Equal(PresentationNamespace + "HelpMark", title.ElementsAfterSelf().Single().Name);
    }

    [Fact]
    public void SettingsDrawer_DistinguishesOfficialConsoleFromIntelPlatformServices()
    {
        var document = LoadMainWindowXaml();
        var panel = FindNamedElement(document, "ConflictServicesPanel");
        var text = string.Join(" ", panel.Descendants().Select(element =>
            (string?)element.Attribute("Text") ?? (string?)element.Attribute("Content")));

        Assert.NotNull(FindNamedElement(panel, "OfficialConsoleConflictCard"));
        Assert.Contains("CCUWinUI", text, StringComparison.Ordinal);
        // Snapshot 4 replaces duplicate coexistence paragraphs with one concrete reminder.
        Assert.Contains("RevoHelper 可以与官方控制台共存。请保留 GCUBridge、GCUService 和 OSD 热键后台运行。", text, StringComparison.Ordinal);
        Assert.DoesNotContain("主动让出", text, StringComparison.Ordinal);
        Assert.Contains("GCUBridge", text, StringComparison.Ordinal);
        Assert.Contains("GCUService", text, StringComparison.Ordinal);
        Assert.Contains("请保留", text, StringComparison.Ordinal);
        Assert.Contains("后台运行", text, StringComparison.Ordinal);
        Assert.DoesNotContain("只关闭官方前台", text, StringComparison.Ordinal);
    }

    [Fact]
    public void LiquidCoolingDrawer_CoversOfficialDeviceMonitorAndThermalStrategySurface()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "LiquidCoolingDrawerContent");
        var drawerText = string.Join(" ", drawer.Descendants().Select(element => (string?)element.Attribute("Text") ?? (string?)element.Attribute("Content")));

        Assert.Equal("Grid", FindNamedElement(document, "LiquidCoolingMonitorSection").Name.LocalName);
        Assert.Equal("Border", FindNamedElement(document, "LiquidCoolingDeviceSection").Name.LocalName);
        Assert.Equal("Border", FindNamedElement(document, "LiquidCoolingStrategySection").Name.LocalName);
        Assert.Contains("风扇设定", drawerText, StringComparison.Ordinal);
        Assert.Contains("水泵设定", drawerText, StringComparison.Ordinal);
        Assert.Contains("蓝牙设备", drawerText, StringComparison.Ordinal);
        Assert.Contains("连接", drawerText, StringComparison.Ordinal);
        Assert.Contains("断开", drawerText, StringComparison.Ordinal);
        Assert.Contains("注水模式", drawerText, StringComparison.Ordinal);
        Assert.Contains("重设", drawerText, StringComparison.Ordinal);
        Assert.Contains("登录后与睡眠唤醒时自动连接上次设备", drawerText, StringComparison.Ordinal);
        Assert.Equal("CheckBox", FindNamedElement(document, "LiquidCoolingAutoConnectToggle").Name.LocalName);

        var strategy = FindNamedElement(document, "LiquidCoolingStrategySection");
        Assert.DoesNotContain(strategy.Descendants(), element => element.Name.LocalName == "RadioButton");
        Assert.Equal(new[] { "智慧控制", "更安静", "安静", "均衡", "最大" },
            strategy.Descendants().Where(element => element.Name.LocalName == "TextBlock").Select(element => (string?)element.Attribute("Text")));
        var slider = FindNamedElement(document, "LiquidCoolingManualStrategySlider");
        Assert.Equal("0", (string?)slider.Attribute("Minimum"));
        Assert.Equal("3", (string?)slider.Attribute("Maximum"));
        Assert.Equal("1", (string?)slider.Attribute("TickFrequency"));
        Assert.Equal("True", (string?)slider.Attribute("IsSnapToTickEnabled"));
        Assert.Null(slider.Attribute("ValueChanged"));
        var ticks = FindNamedElement(document, "LiquidCoolingManualStrategyTicks");
        Assert.Equal("TickBar", ticks.Name.LocalName);
        Assert.Equal("0", (string?)ticks.Attribute("Minimum"));
        Assert.Equal("3", (string?)ticks.Attribute("Maximum"));
        Assert.Equal("1", (string?)ticks.Attribute("TickFrequency"));
        Assert.Equal("5", (string?)ticks.Attribute("Height"));
        Assert.Equal("10", (string?)ticks.Attribute("ReservedSpace"));
        var sections = FindNamedElement(document, "LiquidCoolingContentStack").Elements().ToList();
        Assert.Equal(1, sections.IndexOf(strategy));
        foreach (var later in new[] { "LiquidCoolingMonitorSection", "LiquidCoolingDeviceSection", "BootWaterSection" })
            Assert.True(sections.IndexOf(strategy) < sections.IndexOf(FindNamedElement(document, later)));

        var codeBehind = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml.cs"));
        Assert.Contains("ScanLiquidCooling_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("ConnectLiquidCooling_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("DisconnectLiquidCooling_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("PrimeLiquidCooling_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("ResetLiquidCooling_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("LiquidCoolingAutoConnect_Click", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void LiquidCoolingDrawer_DoesNotExposePumpNoiseOrWaterTankLightingControls()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "LiquidCoolingDrawerContent");

        Assert.DoesNotContain(drawer.Descendants(), element => (string?)element.Attribute("Click") == "LiquidPump_Click");
        Assert.DoesNotContain("水箱灯", drawer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void LiquidCoolingDrawer_UsesAlignedTypographyAndCompactSmartToggle()
    {
        var document = LoadMainWindowXaml();
        var content = FindNamedElement(document, "LiquidCoolingContentStack");
        var fanValue = FindNamedElement(document, "LiquidCoolingFanValueText");
        var pumpValue = FindNamedElement(document, "LiquidCoolingPumpValueText");
        var drawer = FindNamedElement(document, "LiquidCoolingDrawerContent");

        Assert.Equal("7,6,7,10", (string?)content.Attribute("Margin"));
        Assert.Equal("{StaticResource TypeTitle}", (string?)fanValue.Attribute("FontSize"));
        Assert.Equal("{StaticResource TypeTitle}", (string?)pumpValue.Attribute("FontSize"));
        var smart = FindNamedElement(document, "LiquidCoolingSmartToggle");
        Assert.Equal("{StaticResource SettingsToggleStyle}", (string?)smart.Attribute("Style"));
        Assert.Equal("{Binding IsLiquidCoolingSmartStrategy, Mode=OneWay}", (string?)smart.Attribute("IsChecked"));
        Assert.Equal("{Binding CanChooseLiquidCoolingManualStrategy}",
            (string?)FindNamedElement(document, "LiquidCoolingManualStrategyControls").Attribute("IsEnabled"));
        Assert.Equal("扫描", (string?)FindNamedElement(document, "LiquidCoolingScanButton").Attribute("Content"));
    }

    [Fact]
    public void LiquidCoolingMonitor_UsesCenteredVectorFanAndStateSpecificPumpIcons()
    {
        var document = LoadMainWindowXaml();
        var fanIndicator = FindNamedElement(document, "LiquidCoolingFanIndicator");
        var fanIcon = FindNamedElement(document, "LiquidCoolingFanIcon");
        var pumpIndicator = FindNamedElement(document, "LiquidCoolingPumpIndicator");
        var runningIcon = FindNamedElement(document, "LiquidCoolingPumpRunningIcon");
        var warningIcon = FindNamedElement(document, "LiquidCoolingPumpWarningIcon");

        Assert.Equal("Center", (string?)fanIndicator.Attribute("HorizontalAlignment"));
        Assert.Equal("Center", (string?)fanIndicator.Attribute("VerticalAlignment"));
        Assert.Equal("Viewbox", fanIcon.Name.LocalName);
        Assert.Equal("Center", (string?)pumpIndicator.Attribute("HorizontalAlignment"));
        Assert.Equal("Center", (string?)pumpIndicator.Attribute("VerticalAlignment"));
        Assert.Equal("Viewbox", runningIcon.Name.LocalName);
        Assert.Equal("Viewbox", warningIcon.Name.LocalName);
        Assert.Contains("LiquidCoolingPumpStatusText", pumpIndicator.ToString(), StringComparison.Ordinal);
        // The green check follows the pump card's "on" wording, so renaming that value must move these triggers too.
        foreach (var element in new[] { pumpIndicator, runningIcon, warningIcon })
            Assert.Contains("Value=\"已开启\"", element.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("❋", fanIndicator.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("↻", pumpIndicator.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void LiquidCoolingDrawer_UsesCenteredOemLabelsAndWaterDropIdentity()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "LiquidCoolingDrawerContent");
        var drawerMarkup = drawer.ToString();
        var codeBehind = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml.cs"));

        Assert.DoesNotContain("监视器", drawerMarkup, StringComparison.Ordinal);
        Assert.Contains("水冷箱风扇设定", drawerMarkup, StringComparison.Ordinal);
        Assert.Contains("智慧控制", drawerMarkup, StringComparison.Ordinal);
        Assert.Equal("CheckBox", FindNamedElement(document, "LiquidCoolingSmartToggle").Name.LocalName);
        Assert.Equal("Slider", FindNamedElement(document, "LiquidCoolingManualStrategySlider").Name.LocalName);
        Assert.DoesNotContain("仅调节水冷风扇噪音与散热倾向", drawerMarkup, StringComparison.Ordinal);
        Assert.Equal("Viewbox", FindNamedElement(document, "LiquidCoolingDrawerHeaderIcon").Name.LocalName);
        Assert.Equal("{StaticResource ModernComboBoxStyle}",
            (string?)FindNamedElement(document, "LiquidCoolingDeviceSelector").Attribute("Style"));
        Assert.Contains("liquidCoolingRefreshTimer", codeBehind, StringComparison.Ordinal);
        Assert.Contains("RefreshLiquidCoolingStatusAsync", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void DisplayDrawer_ContainsThreeCenteredFunctionalPages()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "DisplayColorDrawerContent");
        var markup = drawer.ToString();

        Assert.Equal("{Binding UiCopy.DisplayTitle}", (string?)FindNamedElement(document, "DisplayColorQuickTitle").Attribute("Text"));
        Assert.Equal("显示", (string?)FindNamedElement(document, "DisplayColorQuickEntry").Attribute("Tag"));
        Assert.Contains("色彩校正", markup, StringComparison.Ordinal);
        Assert.Contains("显示功能", markup, StringComparison.Ordinal);
        Assert.Contains("刷新率", markup, StringComparison.Ordinal);
        Assert.Contains("Mini LED 局部调光", markup, StringComparison.Ordinal);
        Assert.Contains("当前显示器", markup, StringComparison.Ordinal);
        Assert.Contains("选择刷新率 (Hz)", markup, StringComparison.Ordinal);
        Assert.Equal("UniformGrid", FindNamedElement(document, "DisplaySettingsTabs").Name.LocalName);
        Assert.NotNull(FindNamedElement(document, "DisplayColorCalibrationPage"));
        Assert.NotNull(FindNamedElement(document, "DisplayFeaturePage"));
        Assert.NotNull(FindNamedElement(document, "DisplayRefreshRatePage"));
        Assert.Equal("Viewbox", FindNamedElement(document, "DisplayDrawerHeaderIcon").Name.LocalName);
        var refreshSelector = FindNamedElement(document, "DisplayRefreshRateSelector");
        Assert.Equal("{Binding DisplayRefreshRates}", (string?)refreshSelector.Attribute("ItemsSource"));
        Assert.Equal("{Binding SelectedDisplayRefreshRateHz, Mode=OneWay}", (string?)refreshSelector.Attribute("SelectedItem"));
        Assert.Equal("{}{0} Hz", (string?)refreshSelector.Attribute("ItemStringFormat"));
        Assert.Null(refreshSelector.Attribute("DisplayMemberPath"));
        Assert.Null(refreshSelector.Attribute("SelectedValuePath"));
        var colorArtwork = FindNamedElement(document, "DisplayColorArtwork");
        Assert.Equal("Border", colorArtwork.Name.LocalName);
        Assert.Contains("LinearGradientBrush", colorArtwork.ToString(), StringComparison.Ordinal);
        Assert.Contains("StartPoint=\"0,1\"", colorArtwork.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void HomeBrand_UsesSingleBoldRAndSlightlyLowerModeTintedBetaV1Badge()
    {
        var document = LoadMainWindowXaml();
        var logo = FindNamedElement(document, "HomeBrandLogo");
        var badge = FindNamedElement(document, "ReleaseStatusBadge");
        var status = FindNamedElement(document, "ReleaseStatusText");

        Assert.Equal("R", (string?)logo.Attribute("Text"));
        Assert.Equal("Bold", (string?)logo.Attribute("FontWeight"));
        Assert.Equal("Center", (string?)logo.Attribute("HorizontalAlignment"));
        Assert.Equal("Center", (string?)logo.Attribute("VerticalAlignment"));
        Assert.Equal("0,-1,0,1", (string?)logo.Attribute("Margin"));
        Assert.Equal("{Binding ReleaseBadgeText}", (string?)status.Attribute("Text"));
        Assert.Equal("Center", (string?)status.Attribute("HorizontalAlignment"));
        Assert.Equal("Center", (string?)status.Attribute("VerticalAlignment"));
        Assert.Equal("Center", (string?)badge.Attribute("VerticalAlignment"));
        Assert.Equal("9,4,0,0", (string?)badge.Attribute("Margin"));
        Assert.Equal("72", (string?)badge.Attribute("MinWidth"));
        Assert.Equal("{StaticResource TypeBody}", (string?)status.Attribute("FontSize"));
        Assert.Equal("{Binding PerformanceAccentSurfaceColor}", (string?)badge.Attribute("Background"));
        Assert.Equal("{Binding PerformanceAccentColor}", (string?)status.Attribute("Foreground"));
    }

    [Fact]
    public void ApplicationLogoGenerator_UsesSingleBoldRWithoutReticleLines()
    {
        var script = File.ReadAllText(LocateRepositoryFile("tools", "Generate-AppIcon.ps1"));
        var svg = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "Assets", "RevoHelperLogo.svg"));

        Assert.DoesNotContain("DrawLine", script, StringComparison.Ordinal);
        Assert.Contains("[Drawing.FontStyle]::Bold", script, StringComparison.Ordinal);
        Assert.DoesNotContain("<path", svg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("font-weight=\"700\"", svg, StringComparison.Ordinal);
        Assert.Contains("#FFFFFF", svg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#00A9D6", svg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[Drawing.Color]::White", script, StringComparison.Ordinal);
        Assert.Contains("#00A9D6", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$size * 0.015", script, StringComparison.Ordinal);
        Assert.Contains("y=\"182\"", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void DrawerHeaders_KeepEveryFeatureIconAtTheSameLeftOrigin()
    {
        var document = LoadMainWindowXaml();

        foreach (var name in new[]
                 {
                     "FanDrawerHeaderIcon", "PerformanceDrawerHeaderIcon", "SettingsDrawerHeaderIcon",
                     "GpuOutputDrawerHeaderIcon", "LightingDrawerHeaderIcon", "KeyboardDrawerHeaderIcon", "BatteryDrawerHeaderIcon",
                     "LiquidCoolingDrawerHeaderIcon", "DisplayDrawerHeaderIcon"
                 })
            Assert.Equal("Left", (string?)FindNamedElement(document, name).Attribute("HorizontalAlignment"));
    }

    private static void AssertDrawerContentUsesSymmetricStretchLayout(XElement stack)
    {
        Assert.Null(stack.Attribute("Width"));
        Assert.Null(stack.Attribute("HorizontalAlignment"));
        var margin = ((string?)stack.Attribute("Margin") ?? string.Empty).Split(',');
        Assert.Equal(4, margin.Length);
        Assert.Equal(margin[0], margin[2]);
    }

    [Fact]
    public void HomeWindow_IsSlightlyNarrowerAndHidesDuplicateFootersWhileAnnouncementsKeepVersion()
    {
        var document = LoadMainWindowXaml();
        var window = document.Root!;
        Assert.Equal("580", (string?)window.Attribute("Width"));
        Assert.Equal("{Binding AppVersionText}", (string?)FindNamedElement(document, "HomeVersionFooter").Attribute("Text"));
        Assert.Equal("Collapsed", (string?)FindNamedElement(document, "HomeVersionFooter").Attribute("Visibility"));
        Assert.Contains("免费使用", File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "Presentation", "LocalizedUiCopy.cs")), StringComparison.Ordinal);
        var footer = FindNamedElement(document, "SettingsVersionFooter");
        Assert.Equal("{Binding AppVersionText}", (string?)footer.Attribute("Text"));
        Assert.Equal("0,6,10,3", (string?)footer.Attribute("Margin"));
        Assert.Equal("Collapsed", (string?)footer.Attribute("Visibility"));
        Assert.Equal("{Binding Announcements.Version}",
            (string?)FindNamedElement(document, "AnnouncementVersionText").Attribute("Text"));
    }

    [Fact]
    public void Footer_PutsMonitorBeforeDynamicPerformanceAndFanEntries()
    {
        var document = LoadMainWindowXaml();
        var monitor = FindNamedElement(document, "MonitorEntryButton");
        var performance = FindNamedElement(document, "PerformanceEntryButton");
        var fan = FindNamedElement(document, "FanEntryButton");

        Assert.Equal("1", (string?)monitor.Attribute("Grid.Column"));
        Assert.Equal("2", (string?)performance.Attribute("Grid.Column"));
        Assert.Equal("3", (string?)fan.Attribute("Grid.Column"));
        Assert.Equal("PerformanceMonitor_Click", (string?)monitor.Attribute("Click"));
        Assert.Equal("{Binding UiCopy.MonitorEntryTitle}",
            (string?)FindNamedElement(monitor, "MonitorEntryTitle").Attribute("Text"));
        Assert.Equal("性能监控", LocalizedUiCopy.For("zh-CN").MonitorEntryTitle);
        Assert.Equal("{Binding FanAccentSurfaceColor}", (string?)performance.Attribute("Background"));
        Assert.Equal("{Binding FanAccentColor}", (string?)performance.Attribute("BorderBrush"));
        Assert.Equal("Performance_Click", (string?)performance.Attribute("Click"));
    }

    [Fact]
    public void PerformanceDrawer_ExposesLivePowerAndBoostControls()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "PerformanceDrawerContent");
        var text = string.Concat(drawer.Descendants().Select(element => (string?)element.Attribute("Text")));

        Assert.Contains("PL1", text, StringComparison.Ordinal);
        Assert.Contains("PL2", text, StringComparison.Ordinal);
        var details = FindNamedElement(drawer, "PerformanceReadbackDetails");
        Assert.Equal("False", (string?)details.Attribute("IsExpanded"));
        Assert.Contains(details.Descendants(), element =>
            (string?)element.Attribute("Text") == "{Binding PerformanceReadbackText}");
        Assert.NotNull(FindNamedElement(drawer, "PerformancePl1Editor"));
        Assert.NotNull(FindNamedElement(drawer, "PerformancePl2Editor"));
        Assert.NotNull(FindNamedElement(drawer, "CustomPowerLimitEditorPanel"));
        Assert.NotNull(FindNamedElement(drawer, "FirmwareManagedPowerLimitNotice"));
        var boost = FindNamedElement(drawer, "ProcessorBoostModeSelector");
        Assert.Equal("{Binding ProcessorBoostModes}", (string?)boost.Attribute("ItemsSource"));
        Assert.Equal(
            "{Binding SelectedProcessorBoostMode, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
            (string?)boost.Attribute("SelectedValue"));
        Assert.DoesNotContain(drawer.Descendants(), element =>
            (string?)element.Attribute("Click") == "ApplyPerformancePolicy_Click");
        Assert.Equal("PerformanceBoost_SelectionChanged", (string?)boost.Attribute("SelectionChanged"));
        Assert.Contains("PerformanceApplyHintText", text, StringComparison.Ordinal);
    }

    [Fact]
    public void PerformanceDrawer_WarnsThatOemPresetPowerCanOnlyBeReducedReliably()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "PerformanceDrawerContent");
        var warning = FindNamedElement(drawer, "OemPresetPowerLimitWarning");
        var pl1 = FindNamedElement(drawer, "PerformancePl1Editor");
        var descendants = drawer.Descendants().ToList();

        Assert.Equal("#D9363E", (string?)warning.Attribute("Foreground"));
        Assert.Equal("Wrap", (string?)warning.Attribute("TextWrapping"));
        Assert.Contains("机械革命官方预设", (string?)warning.Attribute("Text"), StringComparison.Ordinal);
        Assert.Contains("平衡模式默认最高 85 W", (string?)warning.Attribute("Text"), StringComparison.Ordinal);
        Assert.Contains("可以向下调整", (string?)warning.Attribute("Text"), StringComparison.Ordinal);
        Assert.Contains("狂暴模式", (string?)warning.Attribute("Text"), StringComparison.Ordinal);
        Assert.Contains("自定义模式方案", (string?)warning.Attribute("Text"), StringComparison.Ordinal);
        Assert.True(descendants.IndexOf(warning) < descendants.IndexOf(pl1));
    }

    [Fact]
    public void FanEditor_UsesFourCompactColumnsAndCelsiusLabels()
    {
        var document = LoadMainWindowXaml();
        var fanContent = FindNamedElement(document, "FanDrawerContent");
        var uniformGrid = fanContent.Descendants().Single(element => element.Name.LocalName == "UniformGrid");
        Assert.Equal("4", (string?)uniformGrid.Attribute("Columns"));
        var pointLabel = fanContent.Descendants().Single(element =>
            element.Name.LocalName == "TextBlock" &&
            (string?)element.Attribute("Text") == "{Binding TemperatureLabel}");
        Assert.Equal("{Binding TemperatureLabel}", (string?)pointLabel.Attribute("Text"));
    }

    [Fact]
    public void GpuBadge_UsesGpuTitleWithIntegratedOrDiscreteSubtitle()
    {
        var document = LoadMainWindowXaml();
        var badge = FindNamedElement(document, "DeviceBadge");
        var label = FindNamedElement(badge, "DeviceLabel");
        var kind = FindNamedElement(badge, "GpuKindLabel");

        Assert.Equal("GPU", (string?)label.Attribute("Text"));
        Assert.Equal("Collapsed", (string?)kind.Attribute("Visibility"));

        var triggerValues = document.Descendants()
            .Where(element => element.Name.LocalName == "Setter" &&
                              (string?)element.Attribute("TargetName") == "GpuKindLabel")
            .Select(element => (string?)element.Attribute("Value"))
            .OfType<string>()
            .ToArray();
        Assert.Contains("独立", triggerValues);
        Assert.Contains("集成", triggerValues);
    }

    [Fact]
    public void CloseButtons_UseCenteredVectorIconsInsteadOfFontGlyphs()
    {
        var document = LoadMainWindowXaml();

        foreach (var name in new[] { "MainCloseButton", "DrawerCloseButton" })
        {
            var button = FindNamedElement(document, name);
            Assert.Null(button.Attribute("Content"));
            var icon = button.Descendants().Single(element =>
                (string?)element.Attribute(XamlNamespace + "Name") == $"{name}Icon");
            Assert.Equal("Center", (string?)icon.Attribute("HorizontalAlignment"));
            Assert.Equal("Center", (string?)icon.Attribute("VerticalAlignment"));
        }
    }

    [Fact]
    public void FanEditor_RemovesIndependentPresetsAndUsesClearOemDefaultAction()
    {
        var document = LoadMainWindowXaml();
        var text = string.Concat(document.DescendantNodes().OfType<XText>().Select(node => node.Value));
        var restore = FindNamedElement(document, "RestoreOemFanCurveButton");

        Assert.DoesNotContain("本地预设", text, StringComparison.Ordinal);
        Assert.DoesNotContain(document.Descendants(), element =>
            ((string?)element.Attribute("Click")) is "QuietFanPreset_Click" or
                "BalancedFanPreset_Click" or "CoolingFanPreset_Click");
        Assert.Equal("恢复该档位原厂默认曲线", (string?)restore.Attribute("Content"));
    }

    [Fact]
    public void PerformanceCards_UseFullModeNames()
    {
        var document = LoadMainWindowXaml();
        var labels = document.Descendants()
            .Where(element => element.Name.LocalName == "RadioButton" &&
                              (string?)element.Attribute("GroupName") == "PerformanceProfile")
            .Select(element => (string?)element.Attribute("Content"))
            .OfType<string>()
            .ToArray();

        Assert.Equal([
            "{Binding OfficeModeTitle}",
            "{Binding BalancedModeTitle}",
            "{Binding UiCopy.TurboTitle}",
            "{Binding UiCopy.CustomTitle}"
        ], labels);
    }

    [Fact]
    public void FanDrawer_BindsCurrentModeBadgeAndTintsReferenceSurface()
    {
        var document = LoadMainWindowXaml();
        var titleRow = FindNamedElement(document, "FanDrawerTitleRow");
        var badge = FindNamedElement(document, "CurrentFanProfileBadge");
        var badgeText = FindNamedElement(badge, "CurrentFanProfileText");
        var surface = FindNamedElement(document, "FanCurveChartSurface");

        Assert.Equal("Horizontal", (string?)titleRow.Attribute("Orientation"));
        Assert.Same(titleRow, badge.Parent);
        Assert.Equal("{Binding FanAccentSurfaceColor}", (string?)badge.Attribute("Background"));
        Assert.Equal("{Binding FanAccentColor}", (string?)badge.Attribute("BorderBrush"));
        Assert.Equal("{Binding CurrentFanProfileLabel}", (string?)badgeText.Attribute("Text"));
        Assert.Equal("{Binding FanAccentSurfaceColor}", (string?)surface.Attribute("Background"));
    }

    [Fact]
    public void FanDrawer_UsesDraggableChartAndKeepsNumericInputs()
    {
        var document = LoadMainWindowXaml();
        var chart = FindNamedElement(document, "FanCurveChart");
        var fanContent = FindNamedElement(document, "FanDrawerContent");

        Assert.Equal("{Binding FanPoints}", (string?)chart.Attribute("ItemsSource"));
        Assert.Equal("{Binding FanAccentColor}", (string?)chart.Attribute("AccentBrush"));
        Assert.Contains(fanContent.Descendants(), element =>
            element.Name.LocalName == "TextBox" &&
            ((string?)element.Attribute("Text"))?.Contains("DutyPercent", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void FanDrawer_ProvidesWiderEditingSurfaceAndRoomForAxisLabels()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "DrawerPanel");
        var chart = FindNamedElement(document, "FanCurveChartSurface");

        Assert.Equal("360", (string?)drawer.Attribute("MinWidth"));
        Assert.True(double.Parse((string?)chart.Attribute("Height") ?? "0") >= 160);
    }

    [Fact]
    public void FanDrawer_PresentsResponseControlsBeforeChannelSelectionAndCurveTable()
    {
        var document = LoadMainWindowXaml();
        var fanContent = FindNamedElement(document, "FanDrawerContent");
        var descendants = fanContent.Descendants().ToList();
        var responseIndex = descendants.IndexOf(FindNamedElement(fanContent, "FanResponseControls"));
        var chartIndex = descendants.IndexOf(FindNamedElement(fanContent, "FanCurveChartSurface"));
        var channelIndex = descendants.IndexOf(FindNamedElement(fanContent, "CpuFanRadio"));
        var editorsIndex = descendants.IndexOf(FindNamedElement(fanContent, "FanPointEditors"));

        Assert.True(chartIndex >= 0);
        Assert.True(responseIndex >= 0 && responseIndex < channelIndex);
        Assert.True(channelIndex < chartIndex && chartIndex < editorsIndex);
    }

    [Fact]
    public void FanDrawer_PutsIndependentOutputBeforeSensitivityAndKeepsSensitivityReadable()
    {
        var document = LoadMainWindowXaml();
        var panel = FindNamedElement(document, "FanResponseControls");
        var independentLabel = FindNamedElement(panel, "FanIndependentOutputLabel");
        var sensitivityLabel = FindNamedElement(panel, "FanTransitionSensitivityLabel");
        var sensitivityValue = FindNamedElement(panel, "FanTransitionSensitivityValue");

        Assert.Equal("0", (string?)independentLabel.Attribute("Grid.Row"));
        Assert.Equal("1", (string?)sensitivityLabel.Attribute("Grid.Row"));
        Assert.Equal("2", (string?)sensitivityValue.Parent?.Attribute("Grid.Row"));
        Assert.Equal("Wrap", (string?)sensitivityLabel.Attribute("TextWrapping"));
    }

    [Fact]
    public void FanDrawer_ChannelControlsAndHeaderUseCurrentModeAccent()
    {
        var document = LoadMainWindowXaml();
        var fanIcon = FindNamedElement(document, "FanDrawerHeaderIcon");

        foreach (var name in new[] { "CpuFanRadio", "GpuFanRadio" })
        {
            var radio = FindNamedElement(document, name);
            Assert.Equal("{StaticResource FanChannelRadioStyle}", (string?)radio.Attribute("Style"));
            Assert.Equal("{Binding FanAccentColor}", (string?)radio.Attribute("BorderBrush"));
            Assert.Null((string?)radio.Attribute("Foreground"));
        }

        Assert.Contains(fanIcon.Descendants(), element =>
            element.Name.LocalName == "Path" &&
            (string?)element.Attribute("Fill") == "{Binding FanAccentColor}");
    }

    [Fact]
    public void FanDrawer_ChannelControlsKeepReadableTextWhenSelected()
    {
        var document = LoadMainWindowXaml();
        var style = document.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Key" && attribute.Value == "FanChannelRadioStyle"));

        Assert.Contains(style.Descendants(), element =>
            element.Name.LocalName == "Setter" &&
            (string?)element.Attribute("Property") == "Foreground" &&
            (string?)element.Attribute("Value") == "White");
    }

    [Fact]
    public void FanDrawer_BindsResponseControlsForImmediateApplyAndKeepsExplicitRestore()
    {
        var document = LoadMainWindowXaml();
        var panel = FindNamedElement(document, "FanResponseControls");
        var sensitivityToggle = FindNamedElement(panel, "FanTransitionSensitivityToggle");
        var sensitivitySlider = FindNamedElement(panel, "FanTransitionSensitivitySlider");
        var independentToggle = FindNamedElement(panel, "FanIndependentOutputToggle");
        var restore = FindNamedElement(document, "RestoreOemFanCurveButton");

        var panelText = string.Concat(panel.Descendants().Select(element => (string?)element.Attribute("Text")));
        Assert.Contains("风扇转换延迟", panelText, StringComparison.Ordinal);
        Assert.Contains("独立输出", panelText, StringComparison.Ordinal);
        Assert.Equal("{Binding IsFanTransitionSensitivityEnabled, Mode=TwoWay}", (string?)sensitivityToggle.Attribute("IsChecked"));
        Assert.Equal("{Binding IsFanTransitionSensitivityEnabled}", (string?)sensitivitySlider.Attribute("IsEnabled"));
        Assert.Equal("{Binding FanTransitionSensitivity, Mode=TwoWay}", (string?)sensitivitySlider.Attribute("Value"));
        Assert.Equal("0", (string?)sensitivitySlider.Attribute("Minimum"));
        Assert.Equal("5000", (string?)sensitivitySlider.Attribute("Maximum"));
        Assert.Equal("100", (string?)sensitivitySlider.Attribute("TickFrequency"));
        Assert.Equal("100", (string?)sensitivitySlider.Attribute("SmallChange"));
        Assert.Equal("100", (string?)sensitivitySlider.Attribute("LargeChange"));
        Assert.Equal("True", (string?)sensitivitySlider.Attribute("IsSnapToTickEnabled"));
        Assert.Contains("0.5%", (string?)sensitivitySlider.Attribute("ToolTip"), StringComparison.Ordinal);
        Assert.Contains("5000 ms", (string?)sensitivitySlider.Attribute("ToolTip"), StringComparison.Ordinal);
        Assert.Equal("{Binding IsFanIndependentOutputEnabled, Mode=TwoWay}", (string?)independentToggle.Attribute("IsChecked"));
        Assert.Equal("FanResponseToggle_Click", (string?)independentToggle.Attribute("Click"));
        Assert.Equal("FanResponseToggle_Click", (string?)sensitivityToggle.Attribute("Click"));
        Assert.Equal("FanResponseSlider_ValueChanged", (string?)sensitivitySlider.Attribute("ValueChanged"));
        Assert.DoesNotContain(document.Descendants(), element =>
            (string?)element.Attribute("Click") == "ApplyFanCurve_Click");
        Assert.Equal("RestoreOemFanCurve_Click", (string?)restore.Attribute("Click"));
        Assert.Equal("{Binding FanEditingAvailabilityText}",
            (string?)FindNamedElement(document, "FanEditingAvailabilityText").Attribute("Text"));
    }

    [Fact]
    public void FanDrawer_DisablesFirmwareLockedPresetEditingAndLabelsDelayInMilliseconds()
    {
        var document = LoadMainWindowXaml();
        var chart = FindNamedElement(document, "FanCurveChartSurface");
        var response = FindNamedElement(document, "FanResponseControls");
        var delayValue = FindNamedElement(response, "FanTransitionSensitivityValue");
        var availability = FindNamedElement(document, "FanEditingAvailabilityText");

        Assert.Equal("{Binding CanEditFanSettings}", (string?)chart.Attribute("IsEnabled"));
        Assert.Equal("{Binding CanEditFanSettings}", (string?)response.Attribute("IsEnabled"));
        Assert.Equal("{Binding FanTransitionSensitivityText}", (string?)delayValue.Attribute("Text"));
        Assert.Equal("{Binding FanEditingAvailabilityText}", (string?)availability.Attribute("Text"));
    }

    [Fact]
    public void FanDrawer_TintsReadOnlyReferenceUsingCurrentProfileColors()
    {
        var document = LoadMainWindowXaml();
        var chart = FindNamedElement(document, "FanCurveChartSurface");
        var heading = FindNamedElement(document, "FanCurveModeHeading");

        Assert.Equal("{Binding FanAccentSurfaceColor}", (string?)chart.Attribute("Background"));
        Assert.Equal("{Binding FanCurveSurfaceOpacity}", (string?)chart.Attribute("Opacity"));
        Assert.Equal("{Binding FanCurveModeHeading}", (string?)heading.Attribute("Text"));
    }

    [Fact]
    public void PerformanceDrawer_BoostSelectionCommitsImmediatelyToViewModel()
    {
        var document = LoadMainWindowXaml();
        var selector = FindNamedElement(document, "ProcessorBoostModeSelector");

        Assert.Equal(
            "{Binding SelectedProcessorBoostMode, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
            (string?)selector.Attribute("SelectedValue"));
    }

    [Fact]
    public void PerformanceFrequencyLimit_UsesSupportedRangeAndWarnsAboutDelayedEffect()
    {
        var document = LoadMainWindowXaml();
        var slider = FindNamedElement(document, "ProcessorFrequencyLimitSlider");
        var warning = FindNamedElement(document, "ProcessorFrequencyDelayWarning");

        Assert.Equal("1000", (string?)slider.Attribute("Minimum"));
        // 6000 is the last real cap; the notch after it is "不限", while one cap covers every core.
        Assert.Equal("{Binding ProcessorFrequencySliderMaximum}", (string?)slider.Attribute("Maximum"));
        Assert.Equal(6000, MainWindowViewModel.MaximumFrequencyCapMhz);
        Assert.Equal(6100, MainWindowViewModel.UnlimitedFrequencyPosition);
        // Maximum comes before Value, so loading a "不限" profile never clamps it to 6000.
        var attributes = slider.Attributes().Select(attribute => attribute.Name.LocalName).ToList();
        Assert.True(attributes.IndexOf("Maximum") < attributes.IndexOf("Value"));
        Assert.Equal("{Binding ProcessorFrequencyLimitEditorText, Mode=TwoWay, UpdateSourceTrigger=LostFocus}",
            (string?)FindNamedElement(document, "ProcessorFrequencyLimitEditor").Attribute("Text"));
        // The delay note has its own line, away from the switch.
        var lines = warning.Elements().Where(element => element.Name.LocalName == "Run")
            .Select(element => (string?)element.Attribute("Text") ?? "").ToArray();
        Assert.Equal(2, lines.Length);
        Assert.DoesNotContain("5–10", lines[0], StringComparison.Ordinal);
        Assert.Contains("5–10 秒", lines[1], StringComparison.Ordinal);
        Assert.Contains(warning.Elements(), element => element.Name.LocalName == "LineBreak");
        Assert.Equal("#D9363E", (string?)warning.Attribute("Foreground"));
        Assert.Equal("{StaticResource TypeCaption}", (string?)warning.Attribute("FontSize"));
    }

    [Fact]
    public void CustomPerformancePanel_IsCustomOnlyAndUsesImmediateApplySurface()
    {
        var document = LoadMainWindowXaml();
        var panel = FindNamedElement(document, "CustomAdvancedPerformancePanel");
        var text = string.Join(" ", panel.Descendants().Select(element =>
            (string?)element.Attribute("Text") ?? (string?)element.Attribute("Content")));

        foreach (var label in new[]
                 {
                     "CPU 温度墙", "瞬时高负载功耗墙 (PL4)", "CPU 高级性能菜单",
                     "GPU 超性能开关", "Configurable TGP Target", "Dynamic Boost",
                     "核心频率偏移", "显存频率偏移"
                 })
            Assert.Contains(label, text, StringComparison.Ordinal);
        Assert.Contains(panel.Descendants(), element =>
            (string?)element.Attribute("IsEnabled") == "{Binding CanEditAdvancedPerformance}");
        Assert.DoesNotContain(panel.Descendants(), element =>
            (string?)element.Attribute("Click") == "ApplyCustomPerformance_Click");
        Assert.Contains("仅在自定义模式", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsDrawer_OffersSelectionStopAndRestoreForIntelPlatformServices()
    {
        var document = LoadMainWindowXaml();
        var panel = FindNamedElement(document, "ConflictServicesPanel");
        var list = FindNamedElement(panel, "ConflictServicesList");
        var stopButton = FindNamedElement(panel, "StopConflictServicesButton");
        var restoreButton = FindNamedElement(panel, "RestoreConflictServicesButton");

        Assert.Equal("{Binding ConflictServices}", (string?)list.Attribute("ItemsSource"));
        Assert.Contains(list.Descendants(), element =>
            element.Name.LocalName == "CheckBox" &&
            (string?)element.Attribute("IsChecked") == "{Binding IsSelected, Mode=TwoWay}");
        Assert.Equal("{Binding CanStopSelectedConflictServices}", (string?)stopButton.Attribute("IsEnabled"));
        Assert.Equal("StopSelectedConflictServices_Click", (string?)stopButton.Attribute("Click"));
        Assert.Equal("{Binding CanRestoreSelectedConflictServices}", (string?)restoreButton.Attribute("IsEnabled"));
        Assert.Equal("RestoreSelectedConflictServices_Click", (string?)restoreButton.Attribute("Click"));
        Assert.Contains("官方控制台与 Intel 平台服务", panel.ToString(), StringComparison.Ordinal);
        Assert.Contains("不会修改开机启动类型", document.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void FinalPolish_RadarHelpLeadsWithPracticalGuidanceAndBalancedPerformanceIsRetracted()
    {
        var document = LoadMainWindowXaml();
        var tooltip = (string?)FindNamedElement(document, "RadarHelpTooltipText").Attribute("Text");
        var codeBehind = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml.cs"));

        Assert.StartsWith("仅供大致参考。用户可在风扇曲线上微调", tooltip, StringComparison.Ordinal);
        Assert.Contains("tradeoff.Performance - 8", codeBehind, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GpuOutputQuickIconTile", "GpuOutputDrawerHeaderIcon")]
    [InlineData("LightingQuickIconTile", "LightingDrawerHeaderIcon")]
    [InlineData("WaterCoolingQuickIconTile", "LiquidCoolingDrawerHeaderIcon")]
    [InlineData("KeyboardQuickIconTile", "KeyboardDrawerHeaderIcon")]
    [InlineData("BatteryQuickIconTile", "BatteryDrawerHeaderIcon")]
    [InlineData("DisplayQuickIconTile", "DisplayDrawerHeaderIcon")]
    [InlineData("OtherQuickIconTile", "OtherDrawerHeaderIcon")]
    [InlineData("MonitorEntryIcon", "PerformanceMonitorDrawerHeaderIcon")]
    [InlineData("PerformanceEntryIcon", "PerformanceDrawerHeaderIcon")]
    [InlineData("FanEntryIcon", "FanDrawerHeaderIcon")]
    public void DrawerHeaders_DrawTheSameIconAsTheEntryThatOpensThem(string entry, string header)
    {
        var document = LoadMainWindowXaml();
        var entryElement = FindNamedElement(document, entry);
        var headerElement = FindNamedElement(document, header);
        static string[] Icons(XElement element) => element.Descendants()
            .Select(child => (string?)child.Attribute("Data"))
            .OfType<string>()
            .Where(data => data.StartsWith("{StaticResource", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(Icons(entryElement));
        Assert.Equal(Icons(entryElement), Icons(headerElement));
        if ((string?)entryElement.Attribute("Background") is { } tile)
        {
            Assert.Contains(headerElement.Descendants(), child =>
                child.Name.LocalName == "Border" && (string?)child.Attribute("Background") == tile);
        }
    }

    [Fact]
    public void FinalPolish_QuickEntriesUseFeatureSpecificColoredIconsAndHeaders()
    {
        var document = LoadMainWindowXaml();
        var expectedIconSurfaces = new Dictionary<string, string>
        {
            ["GpuOutputQuickIconTile"] = "#EAF4FF",
            ["LightingQuickIconTile"] = "#F2ECFF",
            ["WaterCoolingQuickIconTile"] = "#E8F5FF",
            ["KeyboardQuickIconTile"] = "#EEF0FF",
            ["BatteryQuickIconTile"] = "#FFF2E5",
            ["DisplayQuickIconTile"] = "#F0EEFF",
            ["OtherQuickIconTile"] = "#EAF4FF"
        };

        foreach (var (name, background) in expectedIconSurfaces)
            Assert.Equal(background, (string?)FindNamedElement(document, name).Attribute("Background"));

        foreach (var name in new[] { "LightingDrawerHeaderIcon", "KeyboardDrawerHeaderIcon", "BatteryDrawerHeaderIcon" })
            Assert.NotNull(FindNamedElement(document, name));

        var codeBehind = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml.cs"));
        Assert.DoesNotContain("HomeDrawer.Lighting or\r\n            HomeDrawer.Keyboard or HomeDrawer.Battery", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void FinalPolish_SelectorsUseOneRoundedFocusNeutralStyle()
    {
        var document = LoadMainWindowXaml();
        var style = document.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            (string?)element.Attribute(XamlNamespace + "Key") == "ModernComboBoxStyle");

        Assert.Contains(style.Elements(), setter =>
            setter.Name.LocalName == "Setter" &&
            (string?)setter.Attribute("Property") == "FocusVisualStyle" &&
            (string?)setter.Attribute("Value") == "{x:Null}");
        Assert.Contains(style.Descendants(), border =>
            border.Name.LocalName == "Border" && (string?)border.Attribute("CornerRadius") == "9");

        foreach (var name in new[]
                 {
                     "ProcessorBoostModeSelector", "LightingDirectionCombo",
                     "LightingSleepTimerSelector", "LiquidCoolingDeviceSelector", "DeepSleepMinuteSelector",
                     "DisplayRefreshRateSelector", "ShutdownMinuteSelector", "WindowScaleSelector"
                 })
            Assert.Equal("{StaticResource ModernComboBoxStyle}",
                (string?)FindNamedElement(document, name).Attribute("Style"));
    }

    [Fact]
    public void FinalPolish_ComboBoxesUseReadableType()
    {
        var document = LoadMainWindowXaml();
        var comboStyle = document.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            (string?)element.Attribute(XamlNamespace + "Key") == "ModernComboBoxStyle");
        var itemStyle = document.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            (string?)element.Attribute(XamlNamespace + "Key") == "LiquidCoolingDeviceComboItemStyle");

        Assert.Contains(comboStyle.Elements(), setter =>
            setter.Name.LocalName == "Setter" &&
            (string?)setter.Attribute("Property") == "FontSize" &&
            (string?)setter.Attribute("Value") == "{StaticResource TypeBody}");
        Assert.Contains(itemStyle.Elements(), setter =>
            setter.Name.LocalName == "Setter" &&
            (string?)setter.Attribute("Property") == "FontSize" &&
            (string?)setter.Attribute("Value") == "{StaticResource TypeBody}");

        foreach (var name in new[]
                 {
                     "ProcessorBoostModeSelector", "LightingDirectionCombo",
                     "LightingSleepTimerSelector", "LiquidCoolingDeviceSelector", "DeepSleepMinuteSelector",
                     "DisplayRefreshRateSelector", "ShutdownMinuteSelector", "WindowScaleSelector"
                 })
        {
            var localFontSize = (string?)FindNamedElement(document, name).Attribute("FontSize");
            Assert.True(localFontSize is null or "{StaticResource TypeBody}", $"{name} overrides the shared readable font size with {localFontSize}.");
        }
    }

    [Fact]
    public void FinalPolish_ComboBoxSelectionUsesDisplayMemberTemplateSelector()
    {
        var document = LoadMainWindowXaml();
        var comboStyle = document.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            (string?)element.Attribute(XamlNamespace + "Key") == "ModernComboBoxStyle");
        var selectionPresenter = comboStyle.Descendants().Single(element =>
            element.Name.LocalName == "ContentPresenter" &&
            (string?)element.Attribute("Content") == "{TemplateBinding SelectionBoxItem}");

        Assert.Equal("{TemplateBinding ItemTemplateSelector}",
            (string?)selectionPresenter.Attribute("ContentTemplateSelector"));
    }

    [Fact]
    public void PartialEnglish_PrimaryHomeAndSettingsCopyUseLocalizedBindings()
    {
        var document = LoadMainWindowXaml();

        Assert.Equal("{Binding UiCopy.HomeTitle}",
            (string?)FindNamedElement(document, "ProfileModeGroup").Attribute("AutomationProperties.Name"));
        Assert.Equal("{Binding OfficeModeTitle}",
            (string?)FindNamedElement(document, "OfficeProfileRadio").Attribute("Content"));
        Assert.Equal("{Binding UiCopy.GpuOutputTitle}",
            (string?)FindNamedElement(document, "GpuOutputQuickTitle").Attribute("Text"));
        Assert.Equal("{Binding UiCopy.PerformanceEntryTitle}",
            (string?)FindNamedElement(document, "PerformanceEntryTitle").Attribute("Text"));

        var language = FindNamedElement(document, "UiLanguageSelector");
        Assert.Equal("{Binding UiLanguageOptions}", (string?)language.Attribute("ItemsSource"));
        Assert.Equal("{Binding SelectedUiLanguageCode, Mode=TwoWay}",
            (string?)language.Attribute("SelectedValue"));
        Assert.Equal("Label", (string?)language.Attribute("DisplayMemberPath"));
        Assert.Equal("Code", (string?)language.Attribute("SelectedValuePath"));
    }

    [Fact]
    public void FinalPolish_ComboBoxesUseTransparentDropDownToggle()
    {
        var document = LoadMainWindowXaml();
        var comboStyle = document.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            (string?)element.Attribute(XamlNamespace + "Key") == "ModernComboBoxStyle");

        var dropDownToggle = comboStyle.Descendants().Single(element =>
            element.Name.LocalName == "ToggleButton");
        var toggleTemplate = dropDownToggle.Elements().Single(element =>
            element.Name.LocalName == "ToggleButton.Template");
        Assert.Contains(toggleTemplate.Descendants(), element =>
            element.Name.LocalName == "Border" &&
            (string?)element.Attribute("Background") == "Transparent");
    }

    [Fact]
    public void FinalPolish_ComboBoxCandidatesUseNeutralFeedbackColors()
    {
        var document = LoadMainWindowXaml();
        var itemStyle = document.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            (string?)element.Attribute(XamlNamespace + "Key") == "LiquidCoolingDeviceComboItemStyle");
        var setterValues = itemStyle.Descendants()
            .Where(element => element.Name.LocalName == "Setter")
            .Select(element => (string?)element.Attribute("Value"))
            .ToArray();

        Assert.Contains("#F3F6FA", setterValues);
        Assert.Contains("#E9EEF5", setterValues);
        Assert.DoesNotContain("#EAF4FF", setterValues);
        Assert.DoesNotContain("#DCEEFF", setterValues);
    }

    [Fact]
    public void FinalPolish_KeyboardCardsAreCompactEnoughForSixRowsPerViewport()
    {
        var document = LoadMainWindowXaml();

        foreach (var name in new[] { "WifiControlCard", "BluetoothControlCard", "TouchpadControlCard", "WebcamControlCard" })
        {
            var card = FindNamedElement(document, name);
            Assert.Equal("54", (string?)card.Attribute("Height"));
            Assert.Equal("8", (string?)card.Attribute("Padding"));
        }

        Assert.Equal("0,0,0,5", (string?)FindNamedElement(document, "WifiControlCard").Attribute("Margin"));
    }

    [Fact]
    public void FinalPolish_LightingColorEditorUsesRoundedFocusNeutralChrome()
    {
        var document = LoadMainWindowXaml();
        var editor = FindNamedElement(document, "LightingColorHexBox");
        var style = document.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            (string?)element.Attribute(XamlNamespace + "Key") == "ModernTextBoxStyle");

        Assert.Equal("{StaticResource ModernTextBoxStyle}", (string?)editor.Attribute("Style"));
        Assert.Contains(style.Elements(), setter =>
            setter.Name.LocalName == "Setter" &&
            (string?)setter.Attribute("Property") == "FocusVisualStyle" &&
            (string?)setter.Attribute("Value") == "{x:Null}");
        Assert.Contains(style.Descendants(), border =>
            border.Name.LocalName == "Border" && (string?)border.Attribute("CornerRadius") == "8");
    }

    [Fact]
    public void FinalPolish_OtherAndLiquidCoolingTypographyKeepAQuietHierarchy()
    {
        var document = LoadMainWindowXaml();
        var other = FindNamedElement(document, "OtherDrawerContent");
        var schedule = FindNamedElement(other, "ScheduleShutdownButton");
        var cancel = FindNamedElement(other, "CancelShutdownButton");
        var countdown = FindNamedElement(other, "ShutdownCountdownText");
        var pump = FindNamedElement(document, "LiquidCoolingPumpValueText");

        Assert.Equal("{StaticResource TypeCaption}", (string?)schedule.Attribute("FontSize"));
        Assert.Equal("{StaticResource TypeCaption}", (string?)cancel.Attribute("FontSize"));
        Assert.Contains(countdown.Descendants(), setter =>
            setter.Name.LocalName == "Setter" &&
            (string?)setter.Attribute("Property") == "FontSize" &&
            (string?)setter.Attribute("Value") == "16");
        Assert.Equal("{StaticResource TypeTitle}", (string?)pump.Attribute("FontSize"));
    }

    [Fact]
    public void PostReview_ChargeLimitImplementationRemainsInSourceButNotInPublishedUi()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "BatteryDrawerContent");
        Assert.DoesNotContain("BatteryChargeLimit", drawer.ToString(), StringComparison.Ordinal);

        var controller = File.ReadAllText(LocateRepositoryFile(
            "src", "RevoHelper.Hardware.Windows", "OemControl", "GcuQuickControlsController.cs"));
        Assert.Contains("SetBatteryChargeLimitAsync", controller, StringComparison.Ordinal);
        Assert.Contains("BatteryChargingLimit", controller, StringComparison.Ordinal);
    }

    [Fact]
    public void PostReview_ReadOnlyFanAreaIsMutedAsOneUnit()
    {
        var document = LoadMainWindowXaml();

        foreach (var name in new[] { "FanCurveChartSurface", "FanPointEditors", "FanResponseControls" })
            Assert.Equal("{Binding FanCurveSurfaceOpacity}",
                (string?)FindNamedElement(document, name).Attribute("Opacity"));
    }

    [Fact]
    public void PostReview_HomeSecondaryEntriesHaveDescriptionsAndFooterIsQuieter()
    {
        var document = LoadMainWindowXaml();
        var block = FindNamedElement(document, "HomeStatusBlock");

        Assert.Equal("{Binding UiCopy.BatterySubtitle}", (string?)FindNamedElement(document, "BatteryHealthQuickSubtitle").Attribute("Text"));
        Assert.Equal("{Binding UiCopy.DisplaySubtitle}", (string?)FindNamedElement(document, "DisplayColorQuickSubtitle").Attribute("Text"));
        Assert.Equal("Bottom", (string?)block.Attribute("VerticalAlignment"));
        Assert.Equal("0,0,0,3", (string?)block.Attribute("Margin"));
        Assert.Equal("#8795A8", (string?)FindNamedElement(document, "HomeStatusText").Attribute("Foreground"));
        Assert.Equal("#AAB4C2", (string?)FindNamedElement(document, "HomeVersionFooter").Attribute("Foreground"));
    }

    [Fact]
    public void PostReview_ProductLogoUsesRoundedTileAndTransparentAssetCorners()
    {
        var document = LoadMainWindowXaml();
        var script = File.ReadAllText(LocateRepositoryFile("tools", "Generate-AppIcon.ps1"));

        Assert.Equal("11", (string?)FindNamedElement(document, "HomeBrandLogoTile").Attribute("CornerRadius"));
        Assert.Contains("Color]::Transparent", script, StringComparison.Ordinal);
        Assert.Contains("AddArc", script, StringComparison.Ordinal);
        Assert.Contains("FillPath", script, StringComparison.Ordinal);
    }

    // 2026-12-07: the home page drew fourteen sizes from 8.2 to 20.5, six of them between 9.3 and 10.8, all in the
    // Display face that is meant for titles. It now uses six named sizes and the Text face. Only the brand and its
    // logo keep Display. Three keep sizes of their own: the logo, the radar's "?" glyph, and the mode cards'
    // descriptions, whose English "Your own" needs the old 8.2 to stay clear of the five slot buttons. The drawers
    // added a seventh size, TypePage, for their titles only.
    [Fact]
    public void HomeText_UsesOnlyTheSixTypeLevels()
    {
        var document = LoadMainWindowXaml();
        var levels = document.Descendants()
            .Where(element => element.Name.LocalName == "Double" &&
                              ((string?)element.Attribute(Xaml + "Key"))?.StartsWith("Type", StringComparison.Ordinal) == true)
            .ToDictionary(element => (string)element.Attribute(Xaml + "Key")!, element => element.Value);
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["TypeMini"] = "9", ["TypeCaption"] = "10", ["TypeBody"] = "11",
                ["TypeValue"] = "12", ["TypeTitle"] = "14", ["TypeBrand"] = "18", ["TypePage"] = "22"
            },
            levels);

        const string display = "Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI";
        Assert.Equal("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI", (string?)document.Root!.Attribute("FontFamily"));
        Assert.Equal(display, (string?)FindNamedElement(document, "HomeBrandTitle").Attribute("FontFamily"));
        Assert.Equal(display, (string?)FindNamedElement(document, "HomeBrandLogo").Attribute("FontFamily"));

        var level = new Regex(@"^\{StaticResource Type(Mini|Caption|Body|Value|Title|Brand)\}$", RegexOptions.CultureInvariant);
        var home = FindNamedElement(document, "HomeBrandTitle").Ancestors()
            .First(element => element.Name.LocalName == "Grid" && (string?)element.Attribute("Margin") == "18,14,18,12");
        var sized = home.Descendants().Where(element => element.Attribute("FontSize") is not null).ToArray();
        Assert.True(sized.Length >= 40, $"Only {sized.Length} home elements set a size; the home markup moved.");
        foreach (var element in sized)
        {
            var name = (string?)element.Attribute(Xaml + "Name") ?? (string?)element.Attribute("Text") ?? element.Name.LocalName;
            if (name is "HomeBrandLogo" or "?") continue;
            var size = (string?)element.Attribute("FontSize") ?? "";
            Assert.True(level.IsMatch(size), $"{name} uses {size} instead of a home type level.");
        }

        foreach (var key in new[] { "ProfileRadioStyle", "StrategyRadioStyle", "CustomPlanRadioStyle", "QuickActionTitleStyle", "QuickActionSubtitleStyle" })
        {
            var style = document.Descendants().Single(element => (string?)element.Attribute(Xaml + "Key") == key);
            var size = (string?)style.Elements().Single(setter =>
                setter.Name.LocalName == "Setter" && (string?)setter.Attribute("Property") == "FontSize").Attribute("Value") ?? "";
            Assert.True(level.IsMatch(size), $"{key} uses {size} instead of a home type level.");
        }
        Assert.Equal("8.2", (string?)FindNamedElement(document, "ProfileDescription").Attribute("FontSize"));
    }

    // 2026-12-07, drawer type: the drawers drew about thirty sizes from 8.1 to 25.5, and their semibold row titles
    // turned bold in Chinese (Microsoft YaHei has no semibold) while the English words in them stayed semibold, as in
    // "随 Windows 启动". They now use the home sizes plus TypePage for their titles, and row titles take the regular
    // RowTitleWeight, as in Windows Settings. Kept as they were: glyphs, the key-tile marks, the colour banner, the
    // refresh-rate figure and the Consolas countdown.
    [Fact]
    public void DrawerText_UsesTheTypeLevels()
    {
        var document = LoadMainWindowXaml();
        var weight = document.Descendants().Single(element =>
            element.Name.LocalName == "FontWeight" && (string?)element.Attribute(Xaml + "Key") == "RowTitleWeight");
        Assert.Equal("Normal", weight.Value);
        var title = FindNamedElement(document, "DrawerTitleText");
        Assert.Equal("{StaticResource TypePage}", (string?)title.Attribute("FontSize"));
        Assert.Equal("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI", (string?)title.Attribute("FontFamily"));

        var level = new Regex(@"^\{StaticResource Type(Mini|Caption|Body|Value|Title|Page)\}$", RegexOptions.CultureInvariant);
        var kept = new HashSet<string>(StringComparer.Ordinal) { "?", "◉", "▦", "⚙", "›", "Wi", "BT", "TP", "CAM", "OSD", "Fn", "Co", "COLOR" };
        var drawer = FindNamedElement(document, "DrawerPanel");
        var sized = drawer.Descendants().Where(element => element.Attribute("FontSize") is not null).ToArray();
        Assert.True(sized.Length >= 250, $"Only {sized.Length} drawer elements set a size; the drawer markup moved.");
        foreach (var element in sized)
        {
            var text = (string?)element.Attribute("Text") ?? "";
            if (kept.Contains(text) || text.Contains("CurrentDisplayRefreshRateText", StringComparison.Ordinal)) continue;
            var name = (string?)element.Attribute(Xaml + "Name") ?? (text.Length > 0 ? text : element.Name.LocalName);
            var size = (string?)element.Attribute("FontSize") ?? "";
            Assert.True(level.IsMatch(size), $"{name} uses {size} instead of a type level.");
        }
        var setters = drawer.Descendants().Where(element =>
            element.Name.LocalName == "Setter" && (string?)element.Attribute("Property") == "FontSize").ToArray();
        Assert.Equal(["16", "{StaticResource TypeTitle}"], setters.Select(setter => (string?)setter.Attribute("Value") ?? "").ToArray());

        foreach (var key in new[]
                 {
                     "ModernComboBoxStyle", "LiquidCoolingDeviceComboItemStyle", "StatusPillButtonStyle", "FanChannelRadioStyle",
                     "LiquidCoolingStrategyRadioStyle", "DisplayTabRadioStyle", "DisplayColorPresetRadioStyle"
                 })
        {
            var style = document.Descendants().Single(element => (string?)element.Attribute(Xaml + "Key") == key);
            var size = (string?)style.Elements().Single(setter =>
                setter.Name.LocalName == "Setter" && (string?)setter.Attribute("Property") == "FontSize").Attribute("Value") ?? "";
            Assert.True(level.IsMatch(size), $"{key} uses {size} instead of a type level.");
        }

        // Row titles that mix Chinese and English words are regular, so both scripts have one weight.
        foreach (var text in new[] { "{Binding UiCopy.StartWithWindowsTitle}", "Windows 处理器 Boost 策略", "关机下使用 USB 供电", "Mini LED 局部调光" })
        {
            var row = drawer.Descendants().Single(element => (string?)element.Attribute("Text") == text);
            Assert.Equal("{StaticResource TypeValue}", (string?)row.Attribute("FontSize"));
            Assert.Equal("{StaticResource RowTitleWeight}", (string?)row.Attribute("FontWeight"));
        }
    }

    private static XDocument LoadMainWindowXaml()
    {
        var document = XDocument.Load(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml"));
        // These historical structural contracts inspect copy, binding paths, base typography
        // and light-mode neutral colors. Snapshot 3's runtime translation/font growth/theme
        // are checked on real WPF elements by the dedicated localization and visual tests.
        // Unwrap only the actual presentation extensions and registered neutral aliases:
        // unknown markup/resources stay untouched and therefore cannot satisfy old literals.
        foreach (var attribute in document.Descendants().Attributes())
            attribute.Value = LogicalPresentationValue(attribute.Value);
        return document;
    }

    [Theory]
    [InlineData("{presentation:UiText '测试'}", "测试")]
    [InlineData("{presentation:UiText Value={Binding Label}}", "{Binding Label}")]
    [InlineData("{presentation:UiText Value={Binding Label, Mode=OneWay}}", "{Binding Label, Mode=OneWay}")]
    [InlineData("{presentation:UiFont 9.2}", "9.2")]
    [InlineData("{DynamicResource Neutral8795A8Brush}", "#8795A8")]
    [InlineData("{presentation:UiText Value={Binding Label}", "{presentation:UiText Value={Binding Label}")]
    [InlineData("{presentation:UiText Value={Unknown Label}}", "{presentation:UiText Value={Unknown Label}}")]
    [InlineData("{other:UiText '测试'}", "{other:UiText '测试'}")]
    [InlineData("{presentation:UiFont invalid}", "{presentation:UiFont invalid}")]
    [InlineData("{DynamicResource NeutralNOTREGISTEREDBrush}", "{DynamicResource NeutralNOTREGISTEREDBrush}")]
    [InlineData("{DynamicResource CpuBrush}", "{DynamicResource CpuBrush}")]
    [InlineData("{StaticResource Neutral8795A8Brush}", "{StaticResource Neutral8795A8Brush}")]
    public void LogicalMarkupView_OnlyUnwrapsKnownExactPresentationForms(string raw, string expected) =>
        Assert.Equal(expected, LogicalPresentationValue(raw));

    private static string LogicalPresentationValue(string value)
    {
        const string literalPrefix = "{presentation:UiText '";
        if (value.StartsWith(literalPrefix, StringComparison.Ordinal) && value.EndsWith("'}", StringComparison.Ordinal))
        {
            var literal = value[literalPrefix.Length..^2];
            if (!literal.Contains('\'')) return literal;
        }

        const string bindingPrefix = "{presentation:UiText Value=";
        if (value.StartsWith(bindingPrefix, StringComparison.Ordinal) && value.EndsWith("}}", StringComparison.Ordinal))
        {
            var binding = value[bindingPrefix.Length..^1];
            if ((binding == "{Binding}" || binding.StartsWith("{Binding ", StringComparison.Ordinal)) &&
                BalancedBraces(binding)) return binding;
        }

        var font = Regex.Match(value, @"^\{presentation:UiFont (?<size>\d+(?:\.\d+)?)\}$", RegexOptions.CultureInvariant);
        if (font.Success && double.TryParse(font.Groups["size"].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var size) && double.IsFinite(size))
            return font.Groups["size"].Value;

        foreach (var (color, key) in AppTheme.NeutralBrushKeys)
            if (value == $"{{DynamicResource {key}}}") return color;
        return value;
    }

    private static bool BalancedBraces(string value)
    {
        var depth = 0;
        foreach (var character in value)
        {
            if (character == '{') depth++;
            else if (character == '}' && --depth < 0) return false;
        }
        return depth == 0;
    }

    private static string LocateRepositoryFile(params string[] relativePath)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine([directory.FullName, .. relativePath]);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException($"Could not locate {Path.Combine(relativePath)} from the test workspace.");
    }

    private static XElement FindNamedElement(XContainer container, string name) =>
        container.Descendants().Single(element => (string?)element.Attribute(XamlNamespace + "Name") == name);
}
