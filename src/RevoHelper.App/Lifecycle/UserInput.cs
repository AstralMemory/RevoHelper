using System.Runtime.InteropServices;

namespace RevoHelper.App.Lifecycle;

public static class UserInput
{
    /// <summary>How long nobody has used the mouse or the keyboard, in any program. Zero when Windows does not say.</summary>
    public static TimeSpan SinceLast()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        // Both are milliseconds since Windows started, in 32 bits that start over; their difference stays right.
        return TimeSpan.FromMilliseconds(Math.Max(0, unchecked(Environment.TickCount - (int)info.Time)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput info);
}
