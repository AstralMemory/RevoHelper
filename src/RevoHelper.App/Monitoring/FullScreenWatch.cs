using System.Runtime.InteropServices;
using System.Text;

namespace RevoHelper.App.Monitoring;

/// <summary>A rectangle in screen pixels.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    // Windows converts coordinates on a screen with another scaling, which can leave them a pixel or two off.
    private const int Slack = 2;

    public bool Covers(PixelRect other) =>
        Left <= other.Left + Slack && Top <= other.Top + Slack && Right >= other.Right - Slack && Bottom >= other.Bottom - Slack;
}

/// <summary>What tells whether a window fills its screen.</summary>
/// <param name="Content">The window without its frame and title bar.</param>
/// <param name="IsFramedMaximized">Maximized the ordinary way, with a frame or a title bar.</param>
/// <param name="IsSystemSurface">Not a program: the desktop, the Start menu, the task switcher, or the cover a
/// screenshot tool lays over everything.</param>
public sealed record ScreenWindow(IntPtr Screen, PixelRect ScreenArea, PixelRect WorkArea, PixelRect Content,
    bool IsFramedMaximized, bool IsSystemSurface)
{
    /// <summary>With a taskbar that hides itself, or on a second screen without one, a maximized ordinary window covers
    /// the whole screen as well. That is not full screen.</summary>
    public bool FillsScreen => !IsSystemSurface && Content.Covers(ScreenArea) &&
        !(IsFramedMaximized && WorkArea.Covers(ScreenArea));
}

/// <summary>
/// Tells whether a program fills its screen, as games and videos do, in exclusive or borderless full screen alike. It
/// only asks Windows where the window in front is; it reads nothing from that program.
/// </summary>
public sealed class FullScreenWatch(Func<IntPtr> front, Func<IntPtr, ScreenWindow?> describe)
{
    private IntPtr filling;

    public static FullScreenWatch OnWindows() => new(GetForegroundWindow, Describe);

    /// <summary>Null while nothing is in front, as for a moment when Windows switches programs.</summary>
    /// <param name="monitor">The monitor window itself. Clicking or dragging it puts it in front of the game.</param>
    public bool? IsFullScreen(IntPtr monitor)
    {
        var window = front();
        if (window == IntPtr.Zero) return null;
        var now = window == monitor ? null : describe(window);
        if (now is { FillsScreen: true })
        {
            filling = window;
            return true;
        }
        // Clicking the monitor, or working on another screen, leaves the game full screen on its own.
        if (filling != IntPtr.Zero && describe(filling) is { FillsScreen: true } game && now?.Screen != game.Screen) return true;
        filling = IntPtr.Zero;
        return false;
    }

    private const long CaptionStyle = 0x00C00000;
    private const long FrameStyle = 0x00040000;
    private const long MaximizedStyle = 0x01000000;
    private const long ToolWindowStyle = 0x00000080;

    private static ScreenWindow? Describe(IntPtr window)
    {
        var info = new WindowInfo { Size = Marshal.SizeOf<WindowInfo>() };
        if (!IsWindowVisible(window) || !GetWindowInfo(window, ref info)) return null;
        var screen = MonitorFromWindow(window, 2);   // The nearest one.
        var area = new ScreenInfo { Size = Marshal.SizeOf<ScreenInfo>() };
        if (!GetMonitorInfo(screen, ref area)) return null;
        var framed = (info.Style & CaptionStyle) == CaptionStyle || (info.Style & FrameStyle) != 0;
        return new(screen, area.Screen, area.Work, info.Client,
            framed && (info.Style & MaximizedStyle) != 0,
            (info.ExtendedStyle & ToolWindowStyle) != 0 || IsShell(window));
    }

    private static bool IsShell(IntPtr window)
    {
        // The desktop, the taskbar, Alt+Tab and Task View all belong to the shell's process.
        GetWindowThreadProcessId(window, out var owner);
        GetWindowThreadProcessId(GetShellWindow(), out var shell);
        if (owner != 0 && owner == shell) return true;
        // Start, search and the lock screen. Store apps are framed by another window, also in full screen.
        var name = new StringBuilder(64);
        return GetClassName(window, name, name.Capacity) > 0 && name.ToString() == "Windows.UI.Core.CoreWindow";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowInfo
    {
        public int Size;
        public PixelRect Window;
        public PixelRect Client;
        public uint Style;
        public uint ExtendedStyle;
        public uint Status;
        public uint BorderWidth;
        public uint BorderHeight;
        public ushort WindowType;
        public ushort CreatorVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenInfo
    {
        public int Size;
        public PixelRect Screen;
        public PixelRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowInfo(IntPtr window, ref WindowInfo info);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(IntPtr screen, ref ScreenInfo info);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int maximumCount);
}
