using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace OmniControl.App.Views;

/// <summary>Icons live in Themes/Icons.xaml on a shared 16 by 16 grid.</summary>
public static class Icons
{
    public static Geometry Get(string key)
        => System.Windows.Application.Current?.TryFindResource(key) as Geometry ?? Geometry.Empty;

    /// <summary>Picks an icon for a device category or a Windows driver class.</summary>
    public static Geometry For(string kind)
    {
        bool Has(string part) => kind.Contains(part, StringComparison.CurrentCultureIgnoreCase);
        return Get(
            Has("ресивер") ? "IUsb" :
            Has("корпус") || Has("задня") || Has("lightbar") ? "ILaptop" :
            Has("гарнітура") ? "IHeadphones" :
            Has("миш") ? "IMouse" :
            Has("клавіатур") ? "IKeyboard" :
            Has("відеокарт") ? "IGpu" :
            Has("мереж") ? "INetwork" :
            Has("bluetooth") ? "IBluetooth" :
            Has("аудіо") ? "ISound" :
            Has("накопич") ? "IDrive" :
            Has("чипсет") || Has("контролер") || Has("bios") ? "ICpu" :
            Has("usb") || Has("перифер") ? "IUsb" : "IOverview");
    }
}

public sealed class KindToIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Icons.For(value as string ?? "");
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True when the value's text equals the parameter. Used to mark the chosen option.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public bool IsReversed { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal) != IsReversed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
}

/// <summary>Visible only while the value's text equals the parameter.</summary>
public sealed class ShowForConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value?.ToString() == parameter?.ToString() ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Text colour of a reading: calm, warm or hot.</summary>
public sealed class ToneBrushConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => System.Windows.Application.Current?.TryFindResource(value is ViewModels.Tone.Hot ? "Hot" : value is ViewModels.Tone.Warm ? "Warm" : "Ink");
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible only when nothing is set.</summary>
public sealed class NullShowsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value == null ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InvertedVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true or > 0 ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
