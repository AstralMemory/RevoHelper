using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using RevoHelper.App.Settings;
using RevoHelper.App.Presentation;

namespace RevoHelper.App.Monitoring;

public sealed class PerformanceMonitorWindow : Window
{
    private readonly Border surface;
    private readonly MonitorGridRenderer renderer = new();
    private MonitorView? view;
    private PerformanceMonitorSettings currentPreferences = new();
    private bool placing;
    private bool dragging;
    private long originalInputStyles;
    private const int ExtendedStyleIndex = -20;
    private const long TransparentStyle = 0x00000020;
    private const long NoActivateStyle = 0x08000000;
    public event Action? SettingsRequested;
    public event Action? HideRequested;
    public event Action<double, double>? PositionSaved;

    public PerformanceMonitorWindow()
    {
        Title = "RevoHelper 性能监控";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        surface = new Border { Padding = SurfacePadding, Child = renderer.Grid };
        Content = surface;
        var menu = new ContextMenu();
        var settings = new MenuItem { Header = "监控设置…" };
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        var hide = new MenuItem { Header = "关闭性能监控" };
        hide.Click += (_, _) => HideRequested?.Invoke();
        menu.Items.Add(settings);
        menu.Items.Add(hide);
        menu.Opened += (_, _) =>
        {
            var english = UiLanguageService.Current.Code == "en-US";
            settings.Header = english ? "Monitor settings…" : "监控设置…";
            hide.Header = english ? "Turn off performance monitor" : "关闭性能监控";
            if (Application.Current is App { SelectedTheme: { } theme })
                AppTheme.Apply(menu.Resources, theme);
            menu.SetResourceReference(BackgroundProperty, "SurfaceBrush");
            menu.SetResourceReference(ForegroundProperty, "TextBrush");
        };
        ContextMenu = menu;
        SourceInitialized += (_, _) =>
        {
            originalInputStyles = GetWindowLongPtr(new WindowInteropHelper(this).Handle, ExtendedStyleIndex).ToInt64()
                & (TransparentStyle | NoActivateStyle);
            ApplyInputMode();
        };
        // A preset keeps its edge or center as the readings change width. A dragged position keeps its saved corner,
        // moved in only as far as needed to stay on screen, as when a taller layout is chosen near the bottom.
        SizeChanged += (_, _) =>
        {
            if (IsLoaded && !placing && !dragging) PlaceOnScreen(currentPreferences);
        };
        MouseLeftButtonDown += (_, args) =>
        {
            if (currentPreferences.IsPositionLocked) return;
            if (args.ClickCount == 2) { SettingsRequested?.Invoke(); return; }
            try
            {
                dragging = true;
                DragMove();
                currentPreferences = currentPreferences.WithPlace(new(MonitorPositionPreset.Custom, Left, Top));
                PositionSaved?.Invoke(Left, Top);
            }
            catch (InvalidOperationException) { }
            finally { dragging = false; }
        };
    }

    public void ApplyPreferences(PerformanceMonitorSettings preferences)
    {
        preferences = preferences.Normalize();
        currentPreferences = preferences;
        Topmost = preferences.StaysOnTop;
        FontFamily = new FontFamily("Microsoft YaHei");
        FontWeight = FontWeights.Bold;
        var size = FontSizeOf(preferences);
        if (FontSize != size)
        {
            FontSize = size;
            renderer.Reset();
            if (view is not null) SetView(view);
        }
        surface.Background = BackgroundOf(preferences);
        IsHitTestVisible = !preferences.IsPositionLocked;
        Focusable = !preferences.IsPositionLocked;
        ApplyInputMode();
        if (IsLoaded) PlaceOnScreen(preferences);
    }

    // The look the preview on the settings page shares.
    internal static readonly Thickness SurfacePadding = new(7, 4, 7, 4);
    internal static double FontSizeOf(PerformanceMonitorSettings preferences) =>
        preferences.SizePreset switch { < 0 => 8, 0 => 10, 1 => 12, 2 => 15, 3 => 18, _ => 21 };
    internal static Brush BackgroundOf(PerformanceMonitorSettings preferences) =>
        new SolidColorBrush(Color.FromArgb((byte)Math.Round(preferences.BackgroundOpacity * 255), 0, 0, 0));

    /// <summary>Its window handle; zero until it is shown for the first time.</summary>
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>Shows the window in its place. The program in front keeps the focus.</summary>
    public void Appear()
    {
        if (IsVisible) return;
        // Shown before, it can move first; until then it has no size to place.
        if (IsLoaded) PlaceOnScreen(currentPreferences);
        Show();
        PlaceOnScreen(currentPreferences);
    }

    public void PlaceOnScreen(PerformanceMonitorSettings preferences)
    {
        currentPreferences = preferences.Normalize();
        if (placing) return;
        placing = true;
        try
        {
            UpdateLayout();
            var bounds = SystemParameters.WorkArea;
            var width = double.IsFinite(ActualWidth) && ActualWidth > 0 ? ActualWidth : 1000;
            var height = double.IsFinite(ActualHeight) && ActualHeight > 0 ? ActualHeight : 32;
            var dpi = VisualTreeHelper.GetDpi(this);
            var place = currentPreferences.Place;
            var area = place.Left is double x && place.Top is double y
                ? System.Windows.Forms.Screen.AllScreens.FirstOrDefault(screen => screen.WorkingArea.Contains(
                    (int)(x * dpi.DpiScaleX), (int)(y * dpi.DpiScaleY))) : null;
            if (area is not null)
                bounds = new Rect(area.WorkingArea.X / dpi.DpiScaleX, area.WorkingArea.Y / dpi.DpiScaleY,
                    area.WorkingArea.Width / dpi.DpiScaleX, area.WorkingArea.Height / dpi.DpiScaleY);
            var custom = place.Left is double savedX && place.Top is double savedY
                ? new Point(savedX, savedY) : (Point?)null;
            var point = MonitorPlacement.Calculate(bounds, new(width, height), place.Preset, custom);
            Left = point.X;
            Top = point.Y;
        }
        finally { placing = false; }
    }

    private void ApplyInputMode()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var current = GetWindowLongPtr(handle, ExtendedStyleIndex).ToInt64();
        var desired = currentPreferences.IsPositionLocked
            ? current | TransparentStyle | NoActivateStyle
            : (current & ~(TransparentStyle | NoActivateStyle)) | originalInputStyles;
        if (current == desired) return;
        // AllowsTransparency already creates a layered HWND. WS_EX_TRANSPARENT
        // passes its input to windows below, unlike WPF hit-testing alone:
        // https://learn.microsoft.com/windows/win32/winmsg/window-features#layered-windows
        Marshal.SetLastPInvokeError(0);
        if (SetWindowLongPtr(handle, ExtendedStyleIndex, new IntPtr(desired)) == IntPtr.Zero &&
            Marshal.GetLastWin32Error() is var error && error != 0)
            throw new Win32Exception(error, "无法更新性能监控小窗的输入模式。");
        if (!SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x0037))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法刷新性能监控小窗的输入模式。");
    }

    /// <summary>
    /// Topmost windows are ordered among themselves by who was raised last, so a game that makes
    /// its own window topmost covers this one for good. Called on every refresh; it only acts
    /// when the foreground window is another program's topmost window that sits above this one.
    /// </summary>
    public void KeepAboveForeground()
    {
        if (!currentPreferences.StaysOnTop || !IsVisible || dragging || ContextMenu is { IsOpen: true }) return;
        var handle = new WindowInteropHelper(this).Handle;
        var foreground = GetForegroundWindow();
        if (handle == IntPtr.Zero || foreground == IntPtr.Zero || foreground == handle) return;
        GetWindowThreadProcessId(foreground, out var owner);
        if (owner == (uint)Environment.ProcessId) return;
        if (!MonitorZOrder.ShouldRaise(handle, foreground,
                window => (GetWindowLongPtr(window, ExtendedStyleIndex).ToInt64() & TopmostStyle) != 0,
                window => GetWindow(window, 3))) return;
        // HWND_TOPMOST, without moving, sizing or activating.
        SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200 | 0x0400);
    }

    private const long TopmostStyle = 0x00000008;
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    /// <summary>The original one-line bar.</summary>
    public void SetReadings(IReadOnlyList<MonitorTextRun> runs) =>
        SetView(new(MonitorLayout.Horizontal, runs.Count == 0 ? [] : [new MonitorCell(0, 0, runs)]));

    public void SetView(MonitorView value)
    {
        view = value;
        renderer.Show(value, FontSize);
    }
}

public static class MonitorZOrder
{
    /// <summary>True when <paramref name="foreground"/> is topmost and above <paramref name="self"/> in the Z order.</summary>
    public static bool ShouldRaise(IntPtr self, IntPtr foreground, Func<IntPtr, bool> isTopmost, Func<IntPtr, IntPtr> previous)
    {
        if (!isTopmost(foreground)) return false;      // an ordinary window can never cover a topmost one
        var current = self;
        for (var step = 0; step < 512; step++)
        {
            current = previous(current);
            if (current == IntPtr.Zero) return false;
            if (current == foreground) return true;
        }
        return false;
    }
}
