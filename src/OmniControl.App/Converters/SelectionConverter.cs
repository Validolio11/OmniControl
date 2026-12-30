using System.Globalization;
using System.Windows.Data;

namespace OmniControl.App.Converters;

public sealed class SelectionConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values is [{ } item, { } selected] && item.Equals(selected);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
