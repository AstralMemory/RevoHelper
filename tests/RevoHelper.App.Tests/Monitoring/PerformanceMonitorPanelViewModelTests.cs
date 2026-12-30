using RevoHelper.App.Monitoring;
using RevoHelper.App.Settings;
using RevoHelper.Core.Monitoring;

namespace RevoHelper.App.Tests.Monitoring;

public sealed class PerformanceMonitorPanelViewModelTests
{
    [Fact]
    public void Defaults_AreAutomaticSmallAndAtTheTopCenter()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        Assert.True(panel.IsAutomatic);
        Assert.False(panel.IsManual);
        Assert.Equal(1, panel.Preferences.SizePreset);
        Assert.Equal(2, panel.SelectedSizeIndex);   // The third of six letters.
        Assert.False(panel.OnlyInFullScreen);
        Assert.True(panel.IsTopCenter);
        Assert.Equal("顶部居中", panel.PositionText);
    }

    [Fact]
    public void ApplyingControllerSettings_DoesNotSendUserMutationEvents()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        var events = 0;
        panel.PreferencesChanged += _ => events++;
        panel.SourceModeChanged += _ => events++;
        panel.ApplyPreferences(new(Enabled: true, SizePreset: 4, IsPositionLocked: true, IsAutomatic: false, OnlyInFullScreen: true));
        Assert.True(panel.IsEnabled);
        Assert.Equal(5, panel.SelectedSizeIndex);
        Assert.True(panel.IsPositionLocked);
        Assert.True(panel.IsManual);
        Assert.True(panel.OnlyInFullScreen);
        Assert.Equal(0, events);
    }

    [Fact]
    public void UserPreferences_SendOnlyRelevantCurrentValues()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        PerformanceMonitorSettings? captured = null;
        panel.PreferencesChanged += value => captured = value;
        panel.SelectPosition(MonitorPositionPreset.BottomRight);
        Assert.Equal(MonitorPositionPreset.BottomRight, captured!.PositionPreset);
        Assert.True(panel.IsBottomRight);
        Assert.Equal("右下", panel.PositionText);
        panel.IsPositionLocked = true;
        Assert.True(captured.IsPositionLocked);
        panel.SelectedSizeIndex = 0;
        Assert.Equal(-1, captured.SizePreset);
        panel.SelectedSizeIndex = -1;   // A list that is being rebuilt reports no selection.
        Assert.Equal(-1, captured.SizePreset);
        panel.SelectedSizeIndex = 5;
        Assert.Equal(4, captured.SizePreset);
        panel.OnlyInFullScreen = true;
        Assert.True(captured.OnlyInFullScreen);
    }

    [Fact]
    public void BottomCenterSelection_NotifiesNewRadioAndClearsItOnAnotherSelection()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        var notifications = new List<string?>();
        var mutations = 0;
        panel.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
        panel.PreferencesChanged += _ => mutations++;

        panel.SelectPosition(MonitorPositionPreset.BottomCenter);

        Assert.True(panel.IsBottomCenter);
        Assert.False(panel.IsTopCenter);
        Assert.Contains(nameof(panel.IsBottomCenter), notifications);
        Assert.Equal(1, mutations);
        notifications.Clear();
        panel.ApplyPreferences(new(PositionPreset: MonitorPositionPreset.TopCenter));
        Assert.False(panel.IsBottomCenter);
        Assert.True(panel.IsTopCenter);
        Assert.Contains(nameof(panel.IsBottomCenter), notifications);
        Assert.Equal(1, mutations);
    }

    [Fact]
    public void ProgramList_IsOnlyExplicitlySuppliedRecords_AndReloadIsNotSelection()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        var selected = 0;
        panel.ProgramSelectionChanged += _ => selected++;
        var now = DateTimeOffset.UtcNow;
        panel.ReplacePrograms([new("one", @"C:\Games\one.exe", "one.exe", now), new("two", @"C:\Games\two.exe", "two.exe", now)]);
        Assert.Equal(2, panel.Programs.Count);
        Assert.Equal(0, selected);
        panel.SelectedProgram = panel.Programs[1];
        Assert.Equal(1, selected);
        panel.ReplacePrograms(panel.Programs.ToArray(), "two");
        Assert.Equal("two", panel.SelectedProgram!.Id);
        Assert.Equal(1, selected);
    }

    [Fact]
    public void ManualModeWithoutProgram_IsHonestAndCannotLeakAnAutomaticTarget()
    {
        var panel = new PerformanceMonitorPanelViewModel { IsAutomatic = false };
        panel.ApplyFrameRateStatus(new(new(7, DateTimeOffset.UtcNow, "unrelated", "private chat"), 90,
            DateTimeOffset.UtcNow, FrameRateStatus.Available));
        Assert.Contains("请先添加", panel.StatusText);
        Assert.DoesNotContain("unrelated", panel.StatusText);
        Assert.DoesNotContain("private chat", panel.StatusText);
    }

    [Fact]
    public void AutomaticStatus_UsesProcessName_NotDocumentOrChatTitle()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        panel.ApplyFrameRateStatus(new(new(7, DateTimeOffset.UtcNow, "javaw", "private document title"), 90,
            DateTimeOffset.UtcNow, FrameRateStatus.Available));
        Assert.Contains("javaw", panel.StatusText);
        Assert.DoesNotContain("private document title", panel.StatusText);
    }

    // V1.1.1 S6: "当前：claude" did not say what was current. The line now says that this program's frames are measured,
    // why it is this one, and what to expect.
    [Fact]
    public void SourceLine_SaysWhichProgramIsMeasuredAndWhy()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        void Show(FrameRateStatus status, string? program) => panel.ApplyFrameRateStatus(new(
            program is null ? null : new(7, DateTimeOffset.UtcNow, program, program), null, DateTimeOffset.UtcNow, status));

        Show(FrameRateStatus.Stopped, null);
        Assert.Equal("开启小窗后才会测量帧率。", panel.StatusText);
        Show(FrameRateStatus.WaitingForFrames, "claude");
        Assert.Equal("正在测量：claude（最近使用的程序）\n没有收到它的画面，FPS 显示“—”；打开游戏后会自动改测游戏。", panel.StatusText);
        Show(FrameRateStatus.Available, "javaw");
        Assert.Equal("正在测量：javaw（最近使用的程序）\n显示程序提交的帧率；插帧后的帧数可能不同。", panel.StatusText);
        Show(FrameRateStatus.NoTarget, null);
        Assert.Equal("还没有可以测量的程序，FPS 显示“—”；打开游戏后会自动开始。", panel.StatusText);

        panel.ReplacePrograms([new("one", @"C:\Games\one.exe", "one.exe", DateTimeOffset.UtcNow)]);
        panel.IsManual = true;
        Show(FrameRateStatus.WaitingForFrames, "one");
        Assert.Equal("正在测量：one\n没有收到它的画面，FPS 显示“—”。", panel.StatusText);
    }

    [Theory]
    [InlineData(FrameRateStatus.Starting, "帧率采集意外退出，正在重试…", "Retrying")]
    [InlineData(FrameRateStatus.Unavailable, "帧率采集意外退出，已重试两次。请关闭小窗后再开启。", "two retries")]
    public void CaptureFailureIsVisibleEvenBeforeManualSelection(FrameRateStatus status, string detail, string english)
    {
        var panel = new PerformanceMonitorPanelViewModel { IsManual = true };
        panel.ApplyFrameRateStatus(new(null, null, DateTimeOffset.UtcNow, status, detail));
        Assert.Contains(english, RevoHelper.App.Presentation.UiTextCatalog.Translate(panel.StatusText, "en-US"));
    }

    [Fact]
    public void Problems_AreReported_AndDoNotReplaceTheSourceLine()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        var problems = new List<string>();
        panel.ProblemReported += problems.Add;
        var before = panel.StatusText;

        panel.ReportProblem("设置暂未保存：对路径的访问被拒绝。");
        panel.ReportProblem("");

        Assert.Equal(["设置暂未保存：对路径的访问被拒绝。", ""], problems);
        Assert.Equal(before, panel.StatusText);
    }

    [Fact]
    public void AddingAndRemoving_OnlyEmitExplicitProgramActions()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        string? added = null; string? removed = null;
        panel.ProgramAddRequested += value => added = value;
        panel.ProgramRemoveRequested += value => removed = value;
        panel.AddProgram(@"C:\Games\example.exe");
        panel.ReplacePrograms([new("one", added!, "example.exe", DateTimeOffset.UtcNow)]);
        panel.RemoveSelectedProgram();
        Assert.Equal(@"C:\Games\example.exe", added);
        Assert.Equal("one", removed);
    }

    [Fact]
    public void ReadingSwitches_SendTheChoice_AndUntickingEverythingIsReported()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        PerformanceMonitorSettings? captured = null;
        panel.PreferencesChanged += value => captured = value;
        Assert.True(panel.ShowsOnePercentLow);
        Assert.True(panel.ShowsMemoryUsed);

        panel.ShowsCpuUsage = false;

        Assert.False(captured!.Shows(MonitorItem.CpuUsage));
        Assert.True(captured.Shows(MonitorItem.CpuTemperature));
        Assert.False(panel.ShowsCpuUsage);
        Assert.False(panel.HasNoItems);

        foreach (var item in Enum.GetValues<MonitorItem>()) panel.ApplyPreferences(panel.Preferences.WithItem(item, false));
        Assert.True(panel.HasNoItems);
    }

    [Fact]
    public void OnePercentLow_CanBeChosenOnlyWithTheFps_AndKeepsItsTickMeanwhile()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        Assert.True(panel.CanChooseOnePercentLow);

        panel.ShowsFps = false;

        Assert.False(panel.CanChooseOnePercentLow);
        Assert.True(panel.ShowsOnePercentLow);
        panel.ShowsFps = true;
        Assert.True(panel.CanChooseOnePercentLow);
    }

    [Fact]
    public void LayoutChoices_AreExclusive_AndUncheckingOneDoesNothing()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        var events = 0;
        panel.PreferencesChanged += _ => events++;
        Assert.True(panel.IsHorizontalLayout);

        panel.IsVerticalLayout = true;
        Assert.Equal(MonitorLayout.Vertical, panel.Preferences.Layout);
        Assert.False(panel.IsHorizontalLayout);
        panel.IsHorizontalLayout = false;
        panel.IsVerticalLayout = true;
        Assert.Equal(1, events);

        panel.IsTwoRowLayout = true;
        Assert.True(panel.IsTwoRowLayout);
        Assert.False(panel.IsVerticalLayout);
        Assert.Equal(2, events);
    }

    [Fact]
    public void PlacePicker_ShowsThePlaceOfTheChosenLayout()
    {
        var panel = new PerformanceMonitorPanelViewModel();
        var notifications = new List<string?>();
        panel.PropertyChanged += (_, change) => notifications.Add(change.PropertyName);
        Assert.True(panel.IsTopCenter);

        panel.IsVerticalLayout = true;
        Assert.True(panel.IsTopLeft);
        Assert.False(panel.IsTopCenter);
        Assert.Equal("左上", panel.PositionText);
        Assert.Contains(nameof(panel.IsTopLeft), notifications);

        panel.SelectPosition(MonitorPositionPreset.BottomRight);
        Assert.Equal("右下", panel.PositionText);
        panel.IsTwoRowLayout = true;
        Assert.Equal("顶部居中", panel.PositionText);
        panel.IsVerticalLayout = true;
        Assert.True(panel.IsBottomRight);
    }
}
