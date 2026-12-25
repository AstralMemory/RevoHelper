using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using RevoHelper.Core.Dashboard;

namespace RevoHelper.App.Presentation;

/// <summary>
/// A sensor reading such as "34%", "63°C" or "P 3292 MHz", drawn with its number in the text's own look and the
/// core letter and unit smaller and grey, so the numbers stand out in a dense table. Anything that is not a number
/// with a unit, such as "N/A", is drawn as it is.
/// </summary>
public static partial class ReadingText
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.RegisterAttached(
        "Value", typeof(string), typeof(ReadingText), new PropertyMetadata(null, OnValueChanged));

    public static string? GetValue(DependencyObject element) => (string?)element.GetValue(ValueProperty);

    public static void SetValue(DependencyObject element, string? value) => element.SetValue(ValueProperty, value);

    /// <summary>The number in a reading, or null when it has none.</summary>
    public static double? Number(string? reading) =>
        reading is not null && Pattern().Match(reading) is { Success: true } match &&
        double.TryParse(match.Groups["number"].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number : null;

    [GeneratedRegex(@"^(?:(?<core>[PE]) )?(?<number>[+−-]?\d+(?:\.\d+)?)\s*(?<unit>%|°C|℃|W|V|MHz)$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    private static void OnValueChanged(DependencyObject element, DependencyPropertyChangedEventArgs change)
    {
        if (element is not TextBlock text) return;
        var value = change.NewValue as string ?? "";
        var match = Pattern().Match(value);
        var parts = match.Success
            ? new[] { match.Groups["core"].Success ? match.Groups["core"].Value + " " : "", match.Groups["number"].Value, " " + match.Groups["unit"].Value }
            : ["", value, ""];
        // The same three runs are kept: a new reading every second only replaces their text. They are listed first,
        // because changing one ends any walk through Inlines.
        var runs = text.Inlines.OfType<Run>().ToArray();
        if (runs.Length != parts.Length)
        {
            runs = [Minor(), new Run(), Minor()];
            text.Inlines.Clear();
            text.Inlines.AddRange(runs);
        }
        for (var index = 0; index < parts.Length; index++)
            if (runs[index].Text != parts[index]) runs[index].Text = parts[index];
    }

    private static Run Minor()
    {
        var run = new Run { FontWeight = FontWeights.Normal };
        run.SetResourceReference(TextElement.FontSizeProperty, "TypeCaption");
        run.SetResourceReference(TextElement.ForegroundProperty, "MutedBrush");
        return run;
    }
}

/// <summary>True for a device whose temperature is worth a warning color.</summary>
public sealed class HotReadingConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DeviceStatus device && ReadingText.Number(device.Temperature) >= device.HotFromCelsius;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
