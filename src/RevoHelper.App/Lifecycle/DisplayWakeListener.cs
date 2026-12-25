using System.ComponentModel;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace RevoHelper.App.Lifecycle;

/// <summary>
/// A hidden message recipient for the entire desktop session. Modern Standby can skip Resume,
/// and the user may not open the main window at all after signing in.
/// </summary>
internal sealed class DisplayWakeListener(Action displayOn) : Forms.NativeWindow, IDisposable
{
    private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");
    private const int WmPowerBroadcast = 0x0218;
    private const int PowerSettingChange = 0x8013;
    private IntPtr registration;
    private bool displayWasOff;

    public static DisplayWakeListener? Start(Action displayOn)
    {
        var listener = new DisplayWakeListener(displayOn);
        try
        {
            listener.CreateHandle(new Forms.CreateParams { Caption = "RevoHelper.DisplayWake" });
            listener.registration = RegisterPowerSettingNotification(listener.Handle, in ConsoleDisplayState, 0);
            if (listener.registration != IntPtr.Zero) return listener;
            RuntimeDiagnosticLog.Write("display-wake", $"Registration failed ({Marshal.GetLastWin32Error()}).");
        }
        catch (Win32Exception error)
        {
            RuntimeDiagnosticLog.Write("display-wake", $"Window creation failed ({error.NativeErrorCode}).");
        }
        listener.Dispose();
        return null;
    }

    protected override void WndProc(ref Forms.Message message)
    {
        var data = message.LParam;
        if (message.Msg == WmPowerBroadcast && message.WParam == PowerSettingChange && data != IntPtr.Zero &&
            Marshal.PtrToStructure<Guid>(data) == ConsoleDisplayState && Marshal.ReadInt32(data, 16) == sizeof(int))
        {
            // The initial state and a transition from dimmed to on are not wake events.
            int state = Marshal.ReadInt32(data, 20);
            if (state == 0) displayWasOff = true;
            else if (state == 1 && displayWasOff)
            {
                displayWasOff = false;
                displayOn();
            }
        }
        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (registration != IntPtr.Zero)
        {
            UnregisterPowerSettingNotification(registration);
            registration = IntPtr.Zero;
        }
        if (Handle != IntPtr.Zero) DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr window, in Guid setting, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnregisterPowerSettingNotification(IntPtr registration);
}
