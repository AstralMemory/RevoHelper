using System.Globalization;
using System.Windows.Data;

namespace RevoHelper.App.Presentation;

/// <summary>Marks the choice in a list that equals the current value: true when both bound values are the same.</summary>
public sealed class ValuesEqualConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [{ } choice, { } current] && Equals(choice, current);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
