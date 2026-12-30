using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using OmniControl.Core.Models;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace OmniControl.App.ViewModels;

/// <summary>A set of colours as one strip, each with an equal share.</summary>
public sealed class LightStrip : IValueConverter
{
    public static Brush Of(IReadOnlyList<RgbColor> colours)
    {
        var strip = new LinearGradientBrush { EndPoint = new System.Windows.Point(1, 0) };
        for (int i = 0; i < colours.Count; i++)
        {
            var colour = Color.FromRgb(colours[i].R, colours[i].G, colours[i].B);
            strip.GradientStops.Add(new GradientStop(colour, (double)i / colours.Count));
            strip.GradientStops.Add(new GradientStop(colour, (i + 1.0) / colours.Count));
        }
        strip.Freeze();
        return strip;
    }

    public object Convert(object value, Type type, object parameter, CultureInfo culture) => Of(LightLook.Split(value as string, "#000000"));
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
}
