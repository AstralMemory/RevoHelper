using System.Globalization;
using System.Windows.Data;

namespace RevoHelper.App.Presentation;

/// <summary>
/// A Windows Bluetooth id such as "BluetoothLE#BluetoothLE00:11:…-66:77:88:99:aa:bb" as a name a person can tell
/// apart: the end of the cooler's own address. An id of another form is shown as it is.
/// </summary>
public sealed class LiquidCoolerName : IValueConverter
{
    public static string? For(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return null;
        var address = deviceId[(deviceId.LastIndexOf('-') + 1)..].Split(':');
        return address.Length == 6 && address.All(part => part.Length == 2 && part.All(char.IsAsciiHexDigit))
            ? $"水冷箱 · 尾号 {string.Join(':', address[3..]).ToUpperInvariant()}"
            : deviceId;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        UiLanguageService.T(For(value as string) ?? "");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
