using System.Runtime.InteropServices;

namespace RevoHelper.App.Lifecycle;

/// <summary>
/// Hands a web page to the desktop's Explorer to open. RevoHelper runs as administrator, and a browser it started itself
/// could run as administrator too, with everything downloaded in it. Explorer normally runs without those rights:
/// https://devblogs.microsoft.com/oldnewthing/20131118-00/?p=2643
/// </summary>
internal static class DesktopShell
{
    private const int Desktop = 8;        // SWC_DESKTOP
    private const int NeedDispatch = 1;   // SWFO_NEEDDISPATCH

    /// <exception cref="InvalidOperationException">Explorer is not running or did not take the address.</exception>
    public static void Open(string url)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)!;
            dynamic desktop = shell.Windows().FindWindowSW(0, null, Desktop, 0, NeedDispatch)
                ?? throw new InvalidOperationException("The desktop is not available.");
            // The click was made here. Without leave from this window Explorer could only open the browser behind it.
            if (GetWindowThreadProcessId(GetShellWindow(), out var explorer) != 0) AllowSetForegroundWindow(explorer);
            desktop.Document.Application.ShellExecute(url);
        }
        catch (Exception exception) when (exception is not InvalidOperationException)
        {
            // Late-bound COM reports each failure as a type of its own; to the caller they all mean "not opened".
            throw new InvalidOperationException(exception.Message, exception);
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AllowSetForegroundWindow(uint processId);
}
