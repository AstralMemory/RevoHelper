using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RevoHelper.App.ProcessCores;

/// <summary>
/// A program's own icon, read from its file as plain data. The shell would show the same one, but it loads other
/// vendors' extensions into the asking process, and RevoHelper runs as administrator.
/// </summary>
public static class ProgramIcon
{
    /// <summary>
    /// Null when the file has none. The file is read on another thread, as some lie on a slow disk; the image is made on
    /// this one, because WPF would leave a dispatcher with a window behind on a thread of the pool.
    /// </summary>
    public static async Task<ImageSource?> LoadAsync(string path, int pixels = 32)
    {
        var icon = await Task.Run(() => Extract(path, pixels));
        if (icon == IntPtr.Zero) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or ExternalException) { return null; }
        finally { DestroyIcon(icon); }
    }

    private static IntPtr Extract(string path, int pixels)
    {
        var icons = new IntPtr[1];
        return PrivateExtractIcons(path, 0, pixels, pixels, icons, null, 1, 0) is 0 or uint.MaxValue ? IntPtr.Zero : icons[0];
    }

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, [Out] IntPtr[] icons, [Out] uint[]? ids, uint count, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
