using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using RevoHelper.App.Presentation;
using RevoHelper.Core.Monitoring;

namespace RevoHelper.App;

public partial class MainWindow
{
    private int monitorWindowRequest;

    private async void ChooseMonitorWindow_Click(object sender, RoutedEventArgs e)
    {
        var request = ++monitorWindowRequest;
        SavedMonitorPrograms.Visibility = Visibility.Collapsed;
        MonitorWindowPicker.Visibility = Visibility.Visible;
        RefreshMonitorWindowsButton.IsEnabled = false;
        MonitorWindowChoices.ItemsSource = null;
        MonitorWindowPickerNote.Text = UiLanguageService.T("正在读取窗口…");
        try
        {
            var windows = await ViewModel.Monitor.ReadWindowsAsync();
            if (request != monitorWindowRequest) return;
            MonitorWindowChoices.ItemsSource = windows;
            MonitorWindowScroll.ScrollToTop();
            MonitorWindowPickerNote.Text = UiLanguageService.T(windows.Count == 0
                ? "没有找到窗口。请先打开游戏，再刷新列表。"
                : "点击窗口即可选择。窗口标题仅在这里显示，不会保存。");
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            if (request != monitorWindowRequest) return;
            MonitorWindowPickerNote.Text = UiLanguageService.T("暂时无法读取窗口，请刷新列表。");
        }
        finally
        {
            if (request == monitorWindowRequest)
            {
                RefreshMonitorWindowsButton.IsEnabled = true;
                MonitorWindowPicker.UpdateLayout();
                MonitorWindowPicker.BringIntoView();
            }
        }
    }

    private void UseMonitorWindow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProcessTarget window } ||
            MonitorWindowPicker.Visibility != Visibility.Visible || !ViewModel.Monitor.AddWindow(window)) return;
        CloseMonitorPicker();
        ShowSelectedMonitorProgram();
    }

    private void ShowSelectedMonitorProgram()
    {
        if (ViewModel.Monitor.SelectedProgram is { } selected) MonitorProgramsList.ScrollIntoView(selected);
        SavedMonitorPrograms.BringIntoView();
    }

    private void CloseMonitorPicker_Click(object sender, RoutedEventArgs e) => CloseMonitorPicker();

    private void MonitorPickerHost_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || MonitorWindowPicker.Visibility != Visibility.Visible) return;
        CloseMonitorPicker();
        e.Handled = true;
    }

    // Also discard an outstanding read when switching drawers, returning to auto, or hiding in the tray.
    private void MonitorPickerHost_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) CloseMonitorPicker();
    }

    private void CloseMonitorPicker()
    {
        ++monitorWindowRequest;
        MonitorWindowChoices.ItemsSource = null;
        MonitorWindowPicker.Visibility = Visibility.Collapsed;
        SavedMonitorPrograms.Visibility = Visibility.Visible;
    }
}
