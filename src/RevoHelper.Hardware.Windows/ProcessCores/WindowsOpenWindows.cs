using System.Runtime.InteropServices;

namespace RevoHelper.Hardware.Windows.ProcessCores;

/// <summary>Which processes have a window open on the desktop, rather than only running in the background.</summary>
public static class WindowsOpenWindows
{
    private const long ToolWindow = 0x00000080;
    private const int CloakedAttribute = 14;

    /// <summary>The numbers of the other processes with a window the user can see, minimized ones included.</summary>
    public static IReadOnlySet<int> Owners()
    {
        var owners = new HashSet<int>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            // Our own windows are not asked: that would wait for the thread they belong to.
            if (owner != 0 && owner != Environment.ProcessId && !owners.Contains((int)owner) &&
                IsWindowVisible(window) && GetWindowTextLength(window) > 0 &&
                (GetWindowLongPtr(window, -20).ToInt64() & ToolWindow) == 0 &&
                // Store apps keep hidden ("cloaked") windows around while they are suspended.
                (DwmGetWindowAttribute(window, CloakedAttribute, out var cloaked, sizeof(int)) != 0 || cloaked == 0))
                owners.Add((int)owner);
            return true;
        }, IntPtr.Zero);
        return owners;
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
