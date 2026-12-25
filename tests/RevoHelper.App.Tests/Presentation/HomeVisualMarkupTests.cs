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
        // The switch says what it unlocks, and stands before everything it unlocks.
        var part = FindNamedElement(document, "CustomGpuAdvancedPart").Elements().ToList();
        Assert.Contains("开启后才能调整下面几项", part[0].ToString(), StringComparison.Ordinal);
        Assert.Contains(part[0].Descendants(), element => element == FindNamedElement(document, "GpuOverclockingToggle"));
        Assert.True(part.IndexOf(FindNamedElement(document, "GpuManualPowerPanel")) > 0);
        Assert.True(part.IndexOf(FindNamedElement(document, "GpuClockOffsetsPanel")) > 0);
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

    // V1.1.1 S5: red is kept for failures and invalid values. The suggested ceilings are notes beside each offset.
    [Fact]
    public void GpuOffsetEditorsUseDedicatedCommandsAndNameTheirSuggestedCeiling()
    {
        var document = LoadMainWindowXaml();
        foreach (var (name, note) in new[] { ("GpuCoreOffsetSlider", "建议不超过 +300 MHz"), ("GpuMemoryOffsetSlider", "建议不超过 +1000 MHz") })
        {
            var slider = FindNamedElement(document, name);
            Assert.Equal("GpuClockOffsetSlider_ValueChanged", (string?)slider.Attribute("ValueChanged"));
            Assert.Contains("{Binding", (string?)slider.Attribute("Maximum"));
            var row = slider.Ancestors().First(element => element.Name.LocalName == "SettingRow");
            Assert.Equal(note, (string?)row.Attribute("Note"));
        }
        Assert.NotNull(FindNamedElement(document, "GpuOffsetRange"));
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
    public void DisplayPartsAreCapabilityGatedInsteadOfShowingUnsupportedControls()
    {
        var document = LoadMainWindowXaml();
        foreach (var (section, support) in new[]
                 {
                     ("DisplayRefreshRateSection", "SupportsDisplayRefreshRate"),
                     ("DisplayColorSection", "SupportsDisplayColorManagement"),
                     ("DisplayPanelSection", "SupportsMiniLedLocalDimming")
                 })
            Assert.Equal($"{{Binding {support}, Converter={{StaticResource ModeVisibilityConverter}}}}",
                (string?)FindNamedElement(document, section).Attribute("Visibility"));
        Assert.Contains(FindNamedElement(document, "DisplayPanelSection").Descendants(), element => element == FindNamedElement(document, "MiniLedToggle"));
    }

    [Fact]
    public void OptionalSystemAndPowerRowsUseRuntimeCapabilityVisibility()
    {
        var document = LoadMainWindowXaml();
        var expectedBindings = new Dictionary<string, string>
        {
            ["WifiControlTile"] = "SupportsWifiToggle",
            ["BluetoothControlTile"] = "SupportsBluetoothToggle",
            ["TouchpadControlTile"] = "SupportsTouchpadToggle",
            ["WebcamControlTile"] = "SupportsWebcamToggle",
            ["CopilotControlRow"] = "SupportsCopilotKeyToggle",
            ["UsbChargingControlRow"] = "SupportsUsbChargingWhileOff",
            ["AcAutoBootControlRow"] = "SupportsAcAutoBoot",
            ["HighPerformancePowerControlRow"] = "SupportsHighPerformancePowerMode",
            ["DeepSleepControlRow"] = "SupportsDeepSleep",
            // A heading does not stay behind without anything under it.
            ["SystemToggleSection"] = "SupportsAnySystemToggle",
            ["PowerSettingsSection"] = "SupportsAnyPowerSetting"
        };

        foreach (var (name, binding) in expectedBindings)
            Assert.Equal($"{{Binding {binding}, Converter={{StaticResource ModeVisibilityConverter}}}}", (string?)FindNamedElement(document, name).Attribute("Visibility"));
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
    public void FanEntry_UsesACenteredFanAndTextWithoutPurpleCurve()
    {
        var document = LoadMainWindowXaml();
        var content = FindNamedElement(document, "FanEntryContent");
        var icon = FindNamedElement(content, "FanEntryIcon");

        Assert.Equal("Center", (string?)content.Attribute("HorizontalAlignment"));
        Assert.Equal(["{Binding UiCopy.FanAdjustmentTitle}"], content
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

    // V1.1.1 S5: one table with its column names in a header, so each row has room for a bar under the reading.
    [Fact]
    public void DeviceTable_NamesItsColumnsOnceAndLinesThemUpWithTheRows()
    {
        var document = LoadMainWindowXaml();
        var table = FindNamedElement(document, "DeviceTable");
        var header = FindNamedElement(table, "DeviceTableHeader");
        var row = FindNamedElement(table, "DeviceRowBorder");
        static string?[] Widths(XElement grid) => grid.Elements().Single(element => element.Name.LocalName == "Grid.ColumnDefinitions").Elements()
            .Select(column => (string?)column.Attribute("Width")).ToArray();

        // V1.1.1 S7: the space over the device names says what the table is.
        Assert.Equal(new[] { "硬件检测信息", "{Binding UiCopy.UsageLabel}", "{Binding UiCopy.TemperatureLabel}", "{Binding UiCopy.PowerUsageLabel}", "{Binding UiCopy.FrequencyLabel}" },
            header.Elements().Where(element => element.Name.LocalName == "TextBlock").Select(element => (string?)element.Attribute("Text")));
        Assert.DoesNotContain("Label}", string.Concat(row.Descendants().Select(element => (string?)element.Attribute("Text"))), StringComparison.Ordinal);
        Assert.Equal(new[] { "60", "60", "60", "92" }, Widths(header).TakeLast(4));
        Assert.Equal(Widths(header).TakeLast(4), Widths(row.Elements().Single()).TakeLast(4));
        Assert.Equal("48", (string?)row.Attribute("Height"));
    }

    // A device at its limit is worth noticing: the number and its bar turn red.
    [Fact]
    public void DeviceTable_ShowsAHotReadingInRed()
    {
        var hot = LoadMainWindowXaml().Descendants().Single(element => element.Name.LocalName == "DataTrigger" &&
            (string?)element.Attribute("Binding") == "{Binding Converter={StaticResource HotReadingConverter}}");
        Assert.Equal("True", (string?)hot.Attribute("Value"));
        Assert.Equal(new[] { "TemperatureValue.Foreground", "TemperatureBar.Fill" },
            hot.Elements().Select(setter => $"{(string?)setter.Attribute("TargetName")}.{(string?)setter.Attribute("Property")}"));
        Assert.All(hot.Elements(), setter => Assert.Equal("{DynamicResource DangerTextBrush}", (string?)setter.Attribute("Value")));
        // The last trigger that applies wins, so it stands after the ones that color each kind of device.
        Assert.DoesNotContain(hot.ElementsAfterSelf(), trigger => trigger.ToString().Contains("TemperatureValue", StringComparison.Ordinal));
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
    public void RadarHelp_ShowsTradeoffExplanationNextToReferenceTitle()
    {
        var document = LoadMainWindowXaml();
        var title = FindNamedElement(document, "RadarTitle");
        var help = FindNamedElement(document, "RadarHelp");
        var tooltip = (string?)help.Attribute("ToolTip");

        Assert.Equal("{Binding UiCopy.ProfileTendencyTitle}", (string?)title.Attribute("Text"));
        Assert.Same(title.Parent, help.Parent);
        Assert.StartsWith("仅供大致参考。用户可在风扇曲线上微调", tooltip, StringComparison.Ordinal);
        Assert.Contains("不可能三角", tooltip, StringComparison.Ordinal);
        Assert.Contains("水冷", tooltip, StringComparison.Ordinal);
        Assert.Contains("风压式散热器", tooltip, StringComparison.Ordinal);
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
            (string?)element.Attribute("Text") ?? (string?)element.Attribute("Content") ?? (string?)element.Attribute("Title")));
        var codeBehind = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "RevoHelper.App", "MainWindow.xaml.cs"));

        foreach (var name in new[]
                 {
                     "LightingKeyboardTab", "LightingCoastTab", "LightingLogoTab", "LightingWaterTab",
                     "LightingEffectChips", "LightingColorHexBox", "LightingBrightnessSlider", "LightingSpeedSlider",
                     "LightingZonePowerToggle", "LightingSleepTimerSelector", "KeyboardLightingProfilesSection",
                     "KeyboardLightingProfileActionsSection", "SaveLightingProfileButton", "ImportLightingProfileButton",
                     "ExportLightingProfileButton"
                 })
            FindNamedElement(drawer, name);
        foreach (var label in new[]
                 {
                     "一键方案", "出厂默认", "耀世流光", "冰海呼吸", "静夜微光", "我的方案", "保存当前", "不操作时自动熄灯"
                 })
            Assert.Contains(label, text, StringComparison.Ordinal);
        Assert.Contains("官方协议与状态回读均使用秒值",
            (string?)FindNamedElement(drawer, "LightingSleepTimerSelector").Attribute("ToolTip"), StringComparison.Ordinal);
        Assert.Equal("保存为我的方案", (string?)FindNamedElement(drawer, "SaveLightingProfileButton").Attribute("ToolTip"));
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

    // The user asked for wide swatches rather than small squares: a full-width row of seven, 28 high.
    [Fact]
    public void LightingDrawer_ColorSwatchesAreWideAndFillTheRow()
    {
        var document = LoadMainWindowXaml();
        var swatches = FindNamedElement(document, "LightingColorChips");
        Assert.Equal("EvenRow", swatches.Name.LocalName);
        Assert.Equal(7, swatches.Elements().Count(element => element.Name.LocalName == "Button"));
        Assert.All(swatches.Elements(), swatch => Assert.Null(swatch.Attribute("Width")));
        var style = FindStyle(document, "LightingColorChipStyle");
        Assert.Null(SetterValue(style, "Width"));
        Assert.Equal("28", SetterValue(style, "Height"));
    }

    [Fact]
    public void LightingDrawer_ActionButtonsUseCompactTypography()
    {
        var document = LoadMainWindowXaml();
        foreach (var name in new[] { "SaveLightingProfileButton", "ExportLightingProfileButton", "ImportLightingProfileButton" })
            Assert.Equal("{StaticResource PageButtonStyle}", (string?)FindNamedElement(document, name).Attribute("Style"));
        Assert.Equal("{StaticResource TypeCaption}", SetterValue(FindStyle(document, "PageButtonStyle"), "FontSize"));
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
        // A tile is a switch named by what it shows; a key is a row named by its title.
        Assert.Equal(new[] { "Wi-Fi=Wifi", "蓝牙=Bluetooth", "触摸板=Touchpad", "摄像头=Webcam" },
            drawer.Descendants().Where(element => (string?)element.Attribute("Style") == "{StaticResource DeviceTileStyle}")
                .Select(tile => $"{(string?)tile.Attribute("AutomationProperties.Name")}={(string?)tile.Attribute("Tag")}"));
        Assert.Equal(new[] { "Win 键", "Fn 功能键", "OSD 提示", "Copilot 键" },
            drawer.Descendants().Where(element => element.Name.LocalName == "SettingRow").Select(row => (string?)row.Attribute("Title")));
        AssertDrawerContentUsesSymmetricStretchLayout(FindNamedElement(document, "KeyboardControlsStack"));
    }

    // The switch draws no text of its own, so one without a row's title or a name of its own would be a nameless switch.
    [Fact]
    public void EverySwitch_IsNamedByItsRowOrByItself()
    {
        var document = LoadMainWindowXaml();
        Assert.DoesNotContain(FindStyle(document, "SettingsToggleStyle").Descendants(), element => element.Name.LocalName == "ContentPresenter");
        var switches = document.Descendants().Where(element => element.Name.LocalName == "CheckBox" &&
            (string?)element.Attribute("Style") == "{StaticResource SettingsToggleStyle}").ToArray();
        Assert.True(switches.Length >= 25, $"Only {switches.Length} switches found; the pages moved.");
        Assert.All(switches, toggle =>
        {
            Assert.Null(toggle.Attribute("Content"));
            var named = !string.IsNullOrWhiteSpace((string?)toggle.Attribute("AutomationProperties.Name"));
            // SettingRow names the control that is its own content.
            var titled = toggle.Parent!.Name.LocalName == "SettingRow" && !string.IsNullOrWhiteSpace((string?)toggle.Parent.Attribute("Title"));
            Assert.True(named || titled, $"{(string?)toggle.Attribute(Xaml + "Name") ?? (string?)toggle.Attribute("IsChecked")} has no name.");
        });
        Assert.DoesNotContain(FindNamedElement(document, "BatteryDrawerContent").Descendants(), element =>
            (string?)element.Attribute(XamlNamespace + "Name") == "ApplyBatteryChargeLimitButton");
    }

    [Fact]
    public void PowerDrawer_CoversOfficialFeaturesWithoutExposingUnsupportedChargeCeiling()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "BatteryDrawerContent");
        var text = string.Join(" ", drawer.Descendants().Select(element =>
            string.Join(" ", (string?)element.Attribute("Text"), (string?)element.Attribute("Title"), (string?)element.Attribute("AutomationProperties.Name"))));

        foreach (var label in new[] { "关机时 USB 供电", "接通电源自动开机", "Windows 电源模式跟随", "深度睡眠", "长效模式", "均衡模式", "工作站模式" })
            Assert.Contains(label, text, StringComparison.Ordinal);
        Assert.DoesNotContain(drawer.Descendants(), element =>
            (string?)element.Attribute(XamlNamespace + "Name") is "BatteryChargeLimitCard" or "BatteryChargeLimitSlider");
        AssertDrawerContentUsesSymmetricStretchLayout(FindNamedElement(document, "PowerControlsStack"));
    }

    // V1.0.8 Snapshot 6: the option is a row of the general card, the first thing settings shows.
    // A section of its own pushed the window scale selector out of view.
    // V1.1.1: the state stands under the title like the note of the first row, the right side holds an exit button
    // only while the official window or tray runs, and the long-term switch is a row of its own.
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

        Assert.Contains("OfficialConsoleExitStateText", (string?)row.Attribute("Note"), StringComparison.Ordinal);
        var exit = FindNamedElement(row, "ExitOfficialConsoleButton");
        Assert.Contains("OfficialConsoleExitButtonText", (string?)exit.Attribute("Content"), StringComparison.Ordinal);
        Assert.Equal("ExitOfficialConsole_Click", (string?)exit.Attribute("Click"));
        Assert.Contains("CanExitOfficialConsoleNow", (string?)exit.Attribute("Visibility"), StringComparison.Ordinal);
        var style = exit.Descendants().Single(element => element.Name.LocalName == "Style");
        Assert.Equal("{StaticResource PageButtonStyle}", (string?)style.Attribute("BasedOn"));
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
        Assert.Contains("后台服务和 OSD 热键保留", (string?)row.Attribute("Help"), StringComparison.Ordinal);
        Assert.Contains("打开时也会马上退出一次", (string?)FindNamedElement(longTerm, "LongTermOfficialConsoleExitHelpIcon").Attribute("ToolTip"), StringComparison.Ordinal);
    }

    private static readonly XNamespace PresentationNamespace = "clr-namespace:RevoHelper.App.Presentation";

    // Snapshot 9: without the dotted box, keyboard users saw no focus at all. The page buttons and every
    // settings switch draw their own ring instead, and only when focus came from the keyboard.
    [Theory]
    [InlineData("PagePrimaryButtonStyle")]
    [InlineData("SettingsToggleStyle")]
    public void ButtonsAndSwitches_ShowAFocusRingForTheKeyboardOnly(string key)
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

    // A click on a page's empty part focuses its scroll area. After a key press, such as a screenshot shortcut, WPF
    // then drew its dotted box around the whole page.
    [Fact]
    public void ScrollAreas_DrawNoDottedBoxAroundThePage()
    {
        var document = LoadMainWindowXaml();
        Assert.Equal("{x:Null}", SetterValue(FindStyle(document, "PageScrollStyle"), "FocusVisualStyle"));
        var plain = document.Descendants().Where(element => element.Name.LocalName == "ScrollViewer" && element.Attribute("Grid.Row") is not null &&
            (string?)element.Attribute("Style") != "{StaticResource PageScrollStyle}").ToArray();
        Assert.All(plain, area => Assert.Equal("{x:Null}", (string?)area.Attribute("FocusVisualStyle")));
        Assert.Single(plain);
    }

    // Snapshot 9: every question mark is centred by its ink, since its line box left it about a pixel
    // low, and Tab stops on it, so its explanation opens from the keyboard as well as on hovering. Each
    // is a HelpMark named for its row, so a screen reader reads more than "?". V1.1.1 S5: the glyph is part
    // of the mark, and a setting row draws the mark itself, named by its title.
    [Fact]
    public void QuestionMarks_SitInTheMiddleAndOpenFromTheKeyboard()
    {
        var document = LoadMainWindowXaml();
        var source = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "Presentation", "HelpMark.cs"));
        Assert.Contains("InkCenter.SetIsEnabled(glyph, true)", source, StringComparison.Ordinal);
        Assert.Contains("TextAlignment = TextAlignment.Center", source, StringComparison.Ordinal);
        Assert.DoesNotContain("HorizontalAlignment", source, StringComparison.Ordinal);

        var marks = document.Descendants().Where(element => element.Name == PresentationNamespace + "HelpMark").ToList();
        Assert.Equal(new[] { "HelpPart", "RadarHelp", "PowerLimitHelp", "AmdCurveHelpIcon", "LongTermOfficialConsoleExitHelpIcon" }.Order(),
            marks.Select(mark => (string?)mark.Attribute(Xaml + "Name")).Order());
        Assert.All(marks, mark =>
        {
            Assert.Empty(mark.Elements());
            Assert.False(string.IsNullOrWhiteSpace((string?)mark.Attribute("AutomationProperties.Name")));
            Assert.False(string.IsNullOrWhiteSpace((string?)mark.Attribute("ToolTip")));
        });
        var rows = document.Descendants().Where(element => element.Name.LocalName == "SettingRow" &&
            (element.Attribute("Help") is not null || element.Elements().Any(child => child.Name.LocalName == "SettingRow.Help"))).ToArray();
        Assert.True(rows.Length >= 10, $"Only {rows.Length} rows explain themselves; the pages moved.");
        Assert.All(rows, row => Assert.False(string.IsNullOrWhiteSpace((string?)row.Attribute("Title"))));

        var style = FindStyle(document, "HelpMarkStyle");
        Assert.Equal("presentation:HelpMark", (string?)style.Attribute("TargetType"));
        Assert.Equal("Help", SetterValue(style, "Cursor"));
        Assert.Equal("True", SetterValue(style, "Focusable"));
        Assert.Equal("True", SetterValue(style, "ToolTipService.ShowsToolTipOnKeyboardFocus"));
        Assert.Equal("{StaticResource HelpIconFocusVisualStyle}", SetterValue(style, "FocusVisualStyle"));
        Assert.Contains(FindStyle(document, "HelpIconFocusVisualStyle").Descendants(),
            element => element.Name.LocalName == "Ellipse");
        // Every mark gets it: by itself in the pages, by name inside the row's template.
        Assert.Contains(document.Descendants(), element => element.Name.LocalName == "Style" && element.Attribute(XamlNamespace + "Key") is null &&
            (string?)element.Attribute("TargetType") == "presentation:HelpMark" && (string?)element.Attribute("BasedOn") == "{StaticResource HelpMarkStyle}");
        Assert.Equal("{StaticResource HelpMarkStyle}", (string?)FindNamedElement(document, "HelpPart").Attribute("Style"));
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
        var row = FindNamedElement(LoadMainWindowXaml(), "AutomaticUpdateCheckRow");
        Assert.Equal("{Binding UiCopy.AutomaticUpdateCheckDescription}", (string?)row.Attribute("Help"));
        Assert.Null(row.Attribute("Note"));
        Assert.Contains(row.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "AutomaticUpdateCheckToggle");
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
        Assert.Equal("分别限制 P 核与 E 核", (string?)row.Attribute("Title"));
        Assert.False(string.IsNullOrWhiteSpace((string?)row.Attribute("Help")));
        Assert.Equal("{Binding CanToggleSeparateCoreFrequencyLimits}", (string?)toggle.Attribute("IsEnabled"));
        Assert.Equal([toggle], row.Descendants().Where(element => element.Attribute("IsEnabled") is not null));
        var dim = row.Descendants().Single(element => element.Name.LocalName == "DataTrigger");
        Assert.Equal("{Binding CanToggleSeparateCoreFrequencyLimits}", (string?)dim.Attribute("Binding"));
        Assert.Equal("False", (string?)dim.Attribute("Value"));
        Assert.Equal(("Foreground", "{DynamicResource MutedBrush}"), ((string?)dim.Elements().Single().Attribute("Property"), (string?)dim.Elements().Single().Attribute("Value")));
    }

    // V1.1.1 S5: the official console's state is in its own exit row, and the reminder to keep its services is in that
    // row's question mark; the Intel services are a separate part that opens on demand.
    [Fact]
    public void SettingsDrawer_DistinguishesOfficialConsoleFromIntelPlatformServices()
    {
        var document = LoadMainWindowXaml();
        var help = (string?)FindNamedElement(document, "OfficialConsoleExitRow").Attribute("Help") ?? "";
        Assert.Contains("RevoHelper 可以与官方控制台共存，请保留 GCUBridge、GCUService 和 OSD 热键后台运行。", help, StringComparison.Ordinal);
        Assert.DoesNotContain("主动让出", help, StringComparison.Ordinal);

        var services = FindNamedElement(document, "ConflictServicesSection");
        Assert.Equal("Expander", services.Name.LocalName);
        Assert.Contains(services.Descendants(), element => element == FindNamedElement(document, "ConflictServicesPanel"));
        Assert.Contains("Intel 平台服务", services.ToString(), StringComparison.Ordinal);
        Assert.Contains("不是机械革命控制台", services.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("CCUWinUI", services.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void LiquidCoolingDrawer_CoversOfficialDeviceMonitorAndThermalStrategySurface()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "LiquidCoolingDrawerContent");
        var drawerText = string.Join(" ", drawer.Descendants().Select(element =>
            string.Join(" ", (string?)element.Attribute("Text"), (string?)element.Attribute("Content"), (string?)element.Attribute("Title"), (string?)element.Attribute("Note"))));

        foreach (var label in new[] { "水冷箱风扇设定", "水泵设定", "扫描", "连接", "断开", "注水与排气", "重设设备", "登录后和睡眠唤醒时，连接上次的设备", "开机登录前就连接" })
            Assert.Contains(label, drawerText, StringComparison.Ordinal);
        Assert.Equal("CheckBox", FindNamedElement(document, "LiquidCoolingAutoConnectToggle").Name.LocalName);

        // Automatic and the four strengths are one choice, sent on a click; the marks follow the state read back.
        var strategy = FindNamedElement(document, "LiquidCoolingStrategySection");
        Assert.Equal("{Binding CanControlLiquidCoolingStrategy}", (string?)strategy.Attribute("IsEnabled"));
        Assert.Equal(new[]
            {
                ("自动", "Auto", "IsLiquidCoolingSmartStrategy"), ("更安静", "Quieter", "IsLiquidCoolingQuieterStrategy"),
                ("安静", "Quiet", "IsLiquidCoolingQuietStrategy"), ("均衡", "Balanced", "IsLiquidCoolingBalancedStrategy"),
                ("最大", "Maximum", "IsLiquidCoolingMaximumStrategy")
            }.Select(choice => (choice.Item1, choice.Item2, $"{{Binding {choice.Item3}, Mode=OneWay}}")),
            strategy.Elements().Select(choice => ((string?)choice.Attribute("Content") ?? "", (string?)choice.Attribute("Tag") ?? "", (string?)choice.Attribute("IsChecked") ?? "")));
        Assert.All(strategy.Elements(), choice =>
        {
            Assert.Equal("RadioButton", choice.Name.LocalName);
            Assert.Equal("LiquidCoolingStrategy_Click", (string?)choice.Attribute("Click"));
            Assert.Null(choice.Attribute("Checked"));
        });

        // Only the button that can do something is there: connecting while connected makes no sense, nor the reverse.
        Assert.Equal("{Binding CanDisconnectLiquidCooling}", (string?)FindNamedElement(document, "LiquidCoolingDisconnectButton").Attribute("IsEnabled"));
        Assert.Contains("IsLiquidCoolingConnected", (string?)FindNamedElement(document, "LiquidCoolingDisconnectButton").Attribute("Visibility"), StringComparison.Ordinal);
        var connect = FindNamedElement(document, "LiquidCoolingConnectButton");
        Assert.Equal("{Binding CanConnectLiquidCooling}", (string?)connect.Attribute("IsEnabled"));
        Assert.Contains(connect.Descendants(), element => element.Name.LocalName == "DataTrigger" &&
            (string?)element.Attribute("Binding") == "{Binding IsLiquidCoolingConnected}" && (string?)element.Attribute("Value") == "True");

        var codeBehind = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml.cs"));
        foreach (var handler in new[] { "ScanLiquidCooling_Click", "ConnectLiquidCooling_Click", "DisconnectLiquidCooling_Click", "PrimeLiquidCooling_Click", "ResetLiquidCooling_Click", "LiquidCoolingAutoConnect_Click" })
        {
            Assert.Contains(handler, codeBehind, StringComparison.Ordinal);
            Assert.Contains(drawer.Descendants(), element => (string?)element.Attribute("Click") == handler);
        }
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
    public void LiquidCoolingDrawer_UsesAlignedTypography()
    {
        var document = LoadMainWindowXaml();
        AssertDrawerContentUsesSymmetricStretchLayout(FindNamedElement(document, "LiquidCoolingContentStack"));
        Assert.Equal("{StaticResource TypeTitle}", (string?)FindNamedElement(document, "LiquidCoolingFanValueText").Attribute("FontSize"));
        Assert.Equal("{StaticResource TypeTitle}", (string?)FindNamedElement(document, "LiquidCoolingPumpValueText").Attribute("FontSize"));
        Assert.Equal("扫描", (string?)FindNamedElement(document, "LiquidCoolingScanButton").Attribute("Content"));
    }

    [Fact]
    public void LiquidCoolingMonitor_UsesVectorIconsAndMarksAPumpThatIsNotOn()
    {
        var document = LoadMainWindowXaml();
        Assert.Equal("Viewbox", FindNamedElement(document, "LiquidCoolingFanIcon").Name.LocalName);
        var pump = FindNamedElement(document, "LiquidCoolingPumpIndicator");
        Assert.Contains(pump.Descendants(), element => element == FindNamedElement(document, "LiquidCoolingPumpIcon"));
        // Amber unless the pump is set to on. The blue look follows the pump's "on" wording, so renaming that value must
        // move these triggers too.
        var on = pump.Descendants().Where(element => element.Name.LocalName == "DataTrigger").ToArray();
        Assert.Equal(2, on.Length);
        Assert.All(on, trigger =>
        {
            Assert.Equal(("{Binding LiquidCoolingPumpStatusText}", "已开启"), ((string?)trigger.Attribute("Binding"), (string?)trigger.Attribute("Value")));
            Assert.Contains("Accent", (string?)trigger.Elements().Single().Attribute("Value"), StringComparison.Ordinal);
        });
        Assert.Contains(pump.Descendants(), element => element.Name.LocalName == "Setter" && (string?)element.Attribute("Value") == "{DynamicResource NoteSurfaceBrush}");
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
        // The official name stays findable where the short one does not explain itself.
        Assert.StartsWith("智慧控制", (string?)FindNamedElement(document, "LiquidCoolingAutoChoice").Attribute("ToolTip"), StringComparison.Ordinal);
        Assert.DoesNotContain("仅调节水冷风扇噪音与散热倾向", drawerMarkup, StringComparison.Ordinal);
        Assert.Equal("Viewbox", FindNamedElement(document, "LiquidCoolingDrawerHeaderIcon").Name.LocalName);
        Assert.Equal("{StaticResource ModernComboBoxStyle}",
            (string?)FindNamedElement(document, "LiquidCoolingDeviceSelector").Attribute("Style"));
        Assert.Contains("liquidCoolingRefreshTimer", codeBehind, StringComparison.Ordinal);
        Assert.Contains("RefreshLiquidCoolingStatusAsync", codeBehind, StringComparison.Ordinal);
    }

    // V1.1.1 S5: the three tabs became one page, and a refresh rate is one click instead of three steps.
    [Fact]
    public void DisplayDrawer_IsOnePageWithOneClickRefreshRates()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "DisplayColorDrawerContent");

        Assert.Equal("{Binding UiCopy.DisplayTitle}", (string?)FindNamedElement(document, "DisplayColorQuickTitle").Attribute("Text"));
        Assert.Equal("显示", (string?)FindNamedElement(document, "DisplayColorQuickEntry").Attribute("Tag"));
        Assert.Equal("Viewbox", FindNamedElement(document, "DisplayDrawerHeaderIcon").Name.LocalName);
        Assert.Equal(new[] { "DisplayRefreshRateSection", "DisplayColorSection", "DisplayPanelSection" },
            FindNamedElement(drawer, "DisplayControlsStack").Elements().Select(section => (string?)section.Attribute(Xaml + "Name")));

        var rates = FindNamedElement(document, "DisplayRefreshRateChoices");
        Assert.Equal("{Binding DisplayRefreshRates}", (string?)rates.Attribute("ItemsSource"));
        Assert.Equal("{Binding CanChangeDisplayRefreshRate}", (string?)rates.Attribute("IsEnabled"));
        var choice = rates.Descendants().Single(element => element.Name.LocalName == "RadioButton");
        Assert.Equal("DisplayRefreshRate_Click", (string?)choice.Attribute("Click"));
        Assert.Equal("{}{0} Hz", (string?)choice.Attribute("ContentStringFormat"));
        // The mark shows the rate in effect, not the one last clicked.
        Assert.Contains(choice.Descendants(), element => element.Name.LocalName == "Binding" &&
            (string?)element.Attribute("Path") == "DataContext.CurrentDisplayRefreshRateHz");
        Assert.Contains("切换显卡输出后请重新打开本页", drawer.ToString(), StringComparison.Ordinal);
        Assert.Equal(new[] { "0", "1", "2", "3" }, FindNamedElement(document, "DisplayColorChoices").Elements().Select(preset => (string?)preset.Attribute("Tag")));
        Assert.All(FindNamedElement(document, "DisplayColorChoices").Elements(), preset => Assert.Equal("DisplayColor_Click", (string?)preset.Attribute("Click")));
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
    public void HomeWindow_KeepsItsWidthAndTheVersionIsInTheBadgeSettingsAndAboutPage()
    {
        var document = LoadMainWindowXaml();
        Assert.Equal("580", (string?)document.Root!.Attribute("Width"));
        Assert.Contains("免费使用", File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "Presentation", "LocalizedUiCopy.cs")), StringComparison.Ordinal);
        var footer = FindNamedElement(document, "SettingsVersionFooter");
        Assert.Equal("{Binding AppVersionText}", (string?)footer.Attribute("Text"));
        // The last line of the settings page, after the way to the about page.
        Assert.Same(footer, FindNamedElement(document, "SettingsDrawerContent").Elements().Single().Elements().Last());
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

        Assert.Equal("0", (string?)monitor.Attribute("Grid.Column"));
        Assert.Equal(["MonitorEntryButton", "PerformanceEntryButton", "FanEntryButton", "SettingsEntryButton"], monitor.Parent!.Elements()
            .Where(element => element.Name.LocalName == "Button").Select(button => (string?)button.Attribute(Xaml + "Name") ?? "").ToArray());
        // The three are equally wide; the settings button keeps its own size.
        var widths = monitor.Parent.Elements().Single(element => element.Name.LocalName == "Grid.ColumnDefinitions").Elements()
            .Select(column => (string?)column.Attribute("Width") ?? "*").ToArray();
        Assert.Equal(widths[0], widths[int.Parse((string?)performance.Attribute("Grid.Column") ?? "0")]);
        Assert.Equal(widths[0], widths[int.Parse((string?)fan.Attribute("Grid.Column") ?? "0")]);
        Assert.Equal("PerformanceMonitor_Click", (string?)monitor.Attribute("Click"));
        Assert.Equal("{Binding UiCopy.MonitorEntryTitle}",
            (string?)FindNamedElement(monitor, "MonitorEntryTitle").Attribute("Text"));
        Assert.Equal("性能监控", LocalizedUiCopy.For("zh-CN").MonitorEntryTitle);
        Assert.Equal("{Binding FanAccentSurfaceColor}", SetterValue(FindStyle(document, "HomeEntryButtonStyle"), "Background"));
        Assert.All(new[] { monitor, performance, fan }, entry => Assert.Equal("{StaticResource HomeEntryButtonStyle}", (string?)entry.Attribute("Style")));
        Assert.Equal("Performance_Click", (string?)performance.Attribute("Click"));
    }

    [Fact]
    public void PerformanceDrawer_ExposesLivePowerAndBoostControls()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "PerformanceDrawerContent");
        var text = string.Concat(drawer.Descendants().Select(element => (string?)element.Attribute("Title")));

        Assert.Contains("PL1", text, StringComparison.Ordinal);
        Assert.Contains("PL2", text, StringComparison.Ordinal);
        var details = FindNamedElement(drawer, "PerformanceReadbackDetails");
        Assert.Equal("False", SetterValue(FindStyle(document, "PageExpanderStyle"), "IsExpanded"));
        Assert.Null(details.Attribute("IsExpanded"));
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
        // The header line says that changes apply by themselves.
        Assert.Contains("PerformanceApplyHintText", File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "Presentation", "MainWindowViewModel.PageHeader.cs")), StringComparison.Ordinal);
    }

    [Fact]
    public void PerformanceDrawer_WarnsThatOemPresetPowerCanOnlyBeReducedReliably()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "PerformanceDrawerContent");
        var warning = FindNamedElement(drawer, "OemPresetPowerLimitWarning");
        var details = (string?)FindNamedElement(drawer, "PowerLimitHelp").Attribute("ToolTip");

        // A short line under the two limits of a preset, and the whole explanation in the question mark above them.
        Assert.Equal("超过官方预设的部分不会生效；想突破请用狂暴或自定义模式。", (string?)warning.Attribute("Text"));
        var hidden = warning.Descendants().Where(element => element.Name.LocalName == "DataTrigger")
            .Select(trigger => ((string?)trigger.Attribute("Binding"), (string?)trigger.Attribute("Value"))).ToArray();
        Assert.Equal([("{Binding IsCustomProfileSelected}", "True"), ("{Binding CanEditPowerLimits}", "False")], hidden);
        Assert.Contains("机械革命官方预设", details, StringComparison.Ordinal);
        Assert.Contains("平衡模式默认最高 85 W", details, StringComparison.Ordinal);
        Assert.Contains("可以向下调整", details, StringComparison.Ordinal);
        Assert.Contains("狂暴模式", details, StringComparison.Ordinal);
        Assert.Contains("自定义模式方案", details, StringComparison.Ordinal);
    }

    // The official tables have about eleven points, so six columns hold them in two rows.
    [Fact]
    public void FanEditor_UsesSixCompactColumnsAndCelsiusLabels()
    {
        var editors = FindNamedElement(LoadMainWindowXaml(), "FanPointEditors");
        Assert.Equal("6", (string?)editors.Descendants().Single(element => element.Name.LocalName == "UniformGrid").Attribute("Columns"));
        Assert.Single(editors.Descendants(), element => element.Name.LocalName == "TextBlock" && (string?)element.Attribute("Text") == "{Binding TemperatureLabel}");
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
    public void FanDrawer_HeaderNamesTheCurrentModeAndTheChartUsesItsColor()
    {
        var document = LoadMainWindowXaml();
        Assert.Equal("{Binding DrawerSubtitle}", (string?)FindNamedElement(document, "DrawerSubtitleText").Attribute("Text"));
        var header = File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "Presentation", "MainWindowViewModel.PageHeader.cs"));
        Assert.Contains("CurrentFanProfileLabel", header, StringComparison.Ordinal);
        Assert.Equal("{Binding FanAccentColor}", (string?)FindNamedElement(document, "FanCurveChart").Attribute("AccentBrush"));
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
    public void FanDrawer_ShowsTheChannelTheCurveItsValuesAndThenTheResponse()
    {
        var fanContent = FindNamedElement(LoadMainWindowXaml(), "FanDrawerContent");
        var descendants = fanContent.Descendants().ToList();
        var order = new[] { "CpuFanRadio", "FanCurveChartSurface", "FanPointEditors", "FanEditingAvailabilityText", "FanResponseControls", "RestoreOemFanCurveButton" }
            .Select(name => descendants.IndexOf(FindNamedElement(fanContent, name))).ToArray();
        Assert.Equal(order.Order(), order);
    }

    [Fact]
    public void FanDrawer_PutsIndependentOutputBeforeTheDelayAndShowsItsValue()
    {
        var panel = FindNamedElement(LoadMainWindowXaml(), "FanResponseControls");
        Assert.Equal(new[] { "CPU、GPU 风扇分开控制", "转速变化延迟" },
            panel.Descendants().Where(element => element.Name.LocalName == "SettingRow").Select(row => (string?)row.Attribute("Title")));
        Assert.Equal("{Binding FanTransitionSensitivityText}", (string?)FindNamedElement(panel, "FanTransitionSensitivityValue").Attribute("Text"));
    }

    [Fact]
    public void FanDrawer_ChannelsAreTabsAndTheHeaderIconUsesTheCurrentModeAccent()
    {
        var document = LoadMainWindowXaml();
        foreach (var name in new[] { "CpuFanRadio", "GpuFanRadio" })
        {
            var radio = FindNamedElement(document, name);
            Assert.Equal("{StaticResource SegmentRadioStyle}", (string?)radio.Attribute("Style"));
            Assert.Null((string?)radio.Attribute("Foreground"));
        }

        Assert.Contains(FindNamedElement(document, "FanDrawerHeaderIcon").Descendants(), element =>
            element.Name.LocalName == "Path" &&
            (string?)element.Attribute("Fill") == "{Binding FanAccentColor}");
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
    public void FanDrawer_FadesACurveThatIsOnlyForReference()
    {
        var document = LoadMainWindowXaml();
        var chart = FindNamedElement(document, "FanCurveChartSurface");
        Assert.Equal("{Binding FanCurveSurfaceOpacity}", (string?)chart.Attribute("Opacity"));
        Assert.Equal("{Binding FanCurveTemperature, Mode=OneWay}", (string?)FindNamedElement(chart, "FanCurveChart").Attribute("CurrentTemperature"));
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
        // How long it lasts and how late it shows are always in view, under the title.
        var row = slider.Ancestors().First(element => element.Name.LocalName == "SettingRow");
        Assert.Equal("仅本次运行有效，退出后恢复；约 5–10 秒生效", (string?)row.Attribute("Note"));
        Assert.Equal("{Binding IsProcessorFrequencyLimitEnabled, Converter={StaticResource ModeVisibilityConverter}}",
            (string?)FindNamedElement(document, "ProcessorFrequencyLimitEditors").Attribute("Visibility"));
    }

    [Fact]
    public void CustomPerformanceControls_AreCustomOnlyAndUseImmediateApplySurface()
    {
        var document = LoadMainWindowXaml();
        var drawer = FindNamedElement(document, "PerformanceDrawerContent");
        const string customOnly = "{Binding IsCustomProfileSelected, Converter={StaticResource ModeVisibilityConverter}}";
        foreach (var (name, title) in new[]
                 {
                     ("CustomCpuPl4Row", "PL4 瞬时功耗"), ("CustomCpuTemperatureRow", "CPU 温度墙"), ("CustomCpuMenuRow", "CPU 高级性能菜单")
                 })
        {
            var row = FindNamedElement(drawer, name);
            Assert.Equal(title, (string?)row.Attribute("Title"));
            Assert.Equal(customOnly, (string?)row.Attribute("Visibility"));
            Assert.Equal("{Binding CanEditAdvancedPerformance}", (string?)row.Attribute("IsEnabled"));
        }
        var gpu = FindNamedElement(drawer, "CustomGpuAdvancedPart");
        Assert.Equal((customOnly, "{Binding CanEditAdvancedPerformance}"), ((string?)gpu.Attribute("Visibility"), (string?)gpu.Attribute("IsEnabled")));
        Assert.Equal(new[] { "显卡超性能", "基础功耗 TGP", "动态加速 Dynamic Boost", "核心", "显存" },
            gpu.Descendants().Where(element => element.Name.LocalName == "SettingRow").Select(row => (string?)row.Attribute("Title")));
        // In a preset the GPU tab says why it has nothing to set.
        Assert.Contains("切换到自定义模式后", FindNamedElement(drawer, "PresetAdvancedPerformanceLockNotice").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(drawer.Descendants(), element =>
            (string?)element.Attribute("Click") == "ApplyCustomPerformance_Click");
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
        Assert.Contains("不会修改开机启动类型", document.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void FinalPolish_BalancedPerformanceIsRetractedInTheRadar() =>
        Assert.Contains("tradeoff.Performance - 8", File.ReadAllText(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml.cs")), StringComparison.Ordinal);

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
            ["GpuOutputQuickIconTile"] = "{DynamicResource BlueTileBrush}",
            ["LightingQuickIconTile"] = "{DynamicResource PurpleTileBrush}",
            ["WaterCoolingQuickIconTile"] = "{DynamicResource WaterTileBrush}",
            ["KeyboardQuickIconTile"] = "{DynamicResource IndigoTileBrush}",
            ["BatteryQuickIconTile"] = "{DynamicResource AmberTileBrush}",
            ["DisplayQuickIconTile"] = "{DynamicResource VioletTileBrush}",
            ["OtherQuickIconTile"] = "{DynamicResource BlueTileBrush}"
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
                     "UiLanguageSelector", "WindowScaleSelector"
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
            (string?)element.Attribute(XamlNamespace + "Key") == "ModernComboItemStyle");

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
                     "UiLanguageSelector", "WindowScaleSelector"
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
            (string?)element.Attribute(XamlNamespace + "Key") == "ModernComboItemStyle");
        var setterValues = itemStyle.Descendants()
            .Where(element => element.Name.LocalName == "Setter")
            .Select(element => (string?)element.Attribute("Value"))
            .ToArray();

        Assert.Contains("{DynamicResource ControlHoverBrush}", setterValues);
        Assert.Contains("{DynamicResource ControlSelectedBrush}", setterValues);
        Assert.DoesNotContain(setterValues, value => value?.Contains("Accent", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void FinalPolish_DeviceTilesAreTwoAcrossAndWholeSwitches()
    {
        var document = LoadMainWindowXaml();
        var tiles = FindNamedElement(document, "WifiControlTile").Parent!;
        Assert.Equal("2", (string?)tiles.Attribute("Columns"));
        Assert.All(tiles.Elements(), tile =>
        {
            Assert.Equal("CheckBox", tile.Name.LocalName);
            Assert.Equal("SystemToggle_Click", (string?)tile.Attribute("Click"));
            Assert.Contains("Mode=OneWay", (string?)tile.Attribute("IsChecked"), StringComparison.Ordinal);
        });
        // On or off is written on the tile, not shown by its color alone.
        var style = FindStyle(document, "DeviceTileStyle");
        Assert.Equal("56", SetterValue(style, "Height"));
        Assert.Equal("已关闭", (string?)FindNamedElement(style, "StateText").Attribute("Text"));
        Assert.Contains(style.Descendants(), setter => (string?)setter.Attribute("TargetName") == "StateText" && (string?)setter.Attribute("Value") == "已开启");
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

        // One main button; cancelling stays beside it, since Windows can still hold a shutdown from an earlier run.
        Assert.Equal("{StaticResource PagePrimaryButtonStyle}", (string?)schedule.Attribute("Style"));
        Assert.Equal("{StaticResource PageButtonStyle}", (string?)cancel.Attribute("Style"));
        Assert.Null(cancel.Attribute("Visibility"));
        Assert.DoesNotContain(cancel.Ancestors().TakeWhile(element => element != other), element => element.Attribute("Visibility") is not null);
        Assert.Equal("{StaticResource TypeBrand}", (string?)countdown.Attribute("FontSize"));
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

    // V1.1.1 S5: the line under each entry is what that page is set to now.
    [Fact]
    public void PostReview_HomeSecondaryEntriesShowTheirStateAndTheStatusLineIsQuiet()
    {
        var document = LoadMainWindowXaml();
        foreach (var (entry, state) in new[]
                 {
                     ("GpuOutput", "HomeGpuOutputState"), ("Lighting", "HomeLightingState"), ("WaterCooling", "HomeLiquidCoolingState"), ("Keyboard", "HomeKeyboardState"),
                     ("BatteryHealth", "HomeBatteryState"), ("DisplayColor", "HomeDisplayState"), ("Other", "HomeOtherState")
                 })
            Assert.Equal($"{{Binding {state}}}", (string?)FindNamedElement(document, $"{entry}QuickSubtitle").Attribute("Text"));
        Assert.Equal("Bottom", (string?)FindNamedElement(document, "HomeStatusBlock").Attribute("VerticalAlignment"));
        Assert.Equal("{DynamicResource MutedBrush}", (string?)FindNamedElement(document, "HomeStatusText").Attribute("Foreground"));
        Assert.Equal("{DynamicResource QuietTextBrush}", (string?)FindNamedElement(document, "HomeTelemetryStatusText").Attribute("Foreground"));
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
    // descriptions, whose English "Your own" needs the old 8.2 to stay clear of the five slot buttons. The pages'
    // titles had a seventh size until V1.1.1 S5, when they moved beside their icon.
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
                ["TypeValue"] = "12", ["TypeTitle"] = "14", ["TypeBrand"] = "18"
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
        // The tiles, entries and readings take theirs from the shared styles checked below.
        Assert.True(sized.Length >= 20, $"Only {sized.Length} home elements set a size; the home markup moved.");
        foreach (var element in sized)
        {
            var name = (string?)element.Attribute(Xaml + "Name") ?? (string?)element.Attribute("Text") ?? element.Name.LocalName;
            if (name is "HomeBrandLogo") continue;
            var size = (string?)element.Attribute("FontSize") ?? "";
            Assert.True(level.IsMatch(size), $"{name} uses {size} instead of a home type level.");
        }

        foreach (var key in new[] { "ProfileRadioStyle", "StrategyRadioStyle", "CustomPlanRadioStyle", "QuickActionTitleStyle", "QuickActionSubtitleStyle", "HomeEntryTitleStyle", "DeviceColumnStyle", "DeviceReadingStyle" })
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
    // "随 Windows 启动". They use the home sizes, and row titles take the regular RowTitleWeight, as in Windows
    // Settings. V1.1.1 S5: a row's title, note and value come from shared styles, so a page can hardly drift again.
    [Fact]
    public void DrawerText_UsesTheTypeLevels()
    {
        var document = LoadMainWindowXaml();
        var weight = document.Descendants().Single(element =>
            element.Name.LocalName == "FontWeight" && (string?)element.Attribute(Xaml + "Key") == "RowTitleWeight");
        Assert.Equal("Normal", weight.Value);
        var title = FindNamedElement(document, "DrawerTitleText");
        Assert.Equal("{StaticResource TypeBrand}", (string?)title.Attribute("FontSize"));
        Assert.Equal("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI", (string?)title.Attribute("FontFamily"));

        var level = new Regex(@"^\{StaticResource Type(Mini|Caption|Body|Value|Title|Brand)\}$", RegexOptions.CultureInvariant);
        var drawer = FindNamedElement(document, "DrawerPanel");
        // Free sizes are left only to the gear glyph and to the six letters that show the monitor's sizes.
        var letters = FindNamedElement(document, "MonitorSizeSelector").Elements().Where(element => element.Name.LocalName == "ListBoxItem").ToArray();
        Assert.Equal(6, letters.Length);
        foreach (var element in drawer.Descendants().Where(element => element.Attribute("FontSize") is not null).Except(letters))
        {
            var text = (string?)element.Attribute("Text") ?? "";
            if (text == "⚙") continue;
            var name = (string?)element.Attribute(Xaml + "Name") ?? (text.Length > 0 ? text : element.Name.LocalName);
            var size = (string?)element.Attribute("FontSize") ?? "";
            Assert.True(level.IsMatch(size), $"{name} uses {size} instead of a type level.");
        }
        Assert.DoesNotContain(drawer.Descendants(), element => element.Name.LocalName == "Setter" && (string?)element.Attribute("Property") == "FontSize");

        foreach (var key in new[]
                 {
                     "PageSectionStyle", "PageNoteStyle", "PageTitleStyle", "PageValueStyle", "PageNoticeTextStyle", "ChoiceChipStyle", "ChoiceNoteStyle",
                     "SegmentRadioStyle", "ModernComboBoxStyle", "ModernComboItemStyle", "NumberBoxStyle", "NumberUnitStyle", "PageButtonStyle",
                     "PagePrimaryButtonStyle"
                 })
        {
            var size = SetterValue(FindStyle(document, key), "FontSize") ?? "";
            Assert.True(level.IsMatch(size), $"{key} uses {size} instead of a type level.");
        }

        // Row titles that mix Chinese and English words are regular, so both scripts have one weight.
        Assert.Equal("{StaticResource TypeValue}", SetterValue(FindStyle(document, "PageTitleStyle"), "FontSize"));
        Assert.Equal("{StaticResource RowTitleWeight}", SetterValue(FindStyle(document, "PageTitleStyle"), "FontWeight"));
        var part = FindNamedElement(document, "TitlePart");
        Assert.Equal("{StaticResource PageTitleStyle}", (string?)part.Attribute("Style"));
        Assert.Null(part.Attribute("FontWeight"));
    }

    private static XDocument LoadMainWindowXaml()
    {
        var document = XDocument.Load(LocateRepositoryFile("src", "RevoHelper.App", "MainWindow.xaml"));
        // These structural contracts inspect copy, binding paths and base typography. Runtime translation, font
        // growth and themes are checked on real WPF elements by the dedicated localization and visual tests.
        // Only the actual presentation extensions are unwrapped; unknown markup stays untouched.
        foreach (var attribute in document.Descendants().Attributes())
            attribute.Value = LogicalPresentationValue(attribute.Value);
        return document;
    }

    [Theory]
    [InlineData("{presentation:UiText '测试'}", "测试")]
    [InlineData("{presentation:UiText Value={Binding Label}}", "{Binding Label}")]
    [InlineData("{presentation:UiText Value={Binding Label, Mode=OneWay}}", "{Binding Label, Mode=OneWay}")]
    [InlineData("{presentation:UiFont 9.2}", "9.2")]
    [InlineData("{presentation:UiText Value={Binding Label}", "{presentation:UiText Value={Binding Label}")]
    [InlineData("{presentation:UiText Value={Unknown Label}}", "{presentation:UiText Value={Unknown Label}}")]
    [InlineData("{other:UiText '测试'}", "{other:UiText '测试'}")]
    [InlineData("{presentation:UiFont invalid}", "{presentation:UiFont invalid}")]
    [InlineData("{DynamicResource CpuBrush}", "{DynamicResource CpuBrush}")]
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
