using System.Windows.Media;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using Xunit;

namespace OmniControl.Tests;

public class InterfaceTests
{
    private static Scene Sound(string found) =>
        new("audio", "Звук", Geometry.Empty, "гучність мікрофон") { Found = found };

    [Theory]
    [InlineData("", true)]
    [InlineData("звук", true)]
    [InlineData("ГУЧН", true)]
    [InlineData("arctis", true)]
    [InlineData("звук arctis", true)]
    [InlineData("звук realtek", false)]
    [InlineData("драйвер", false)]
    public void Search_FindsByNameSynonymAndDevice(string query, bool expected)
        => Assert.Equal(expected, Sound("SteelSeries Arctis Nova 5X").Matches(query));

    [Theory]
    [InlineData("#FF0000", 0, 100)]
    [InlineData("#00FF00", 120, 100)]
    [InlineData("#0000FF", 240, 100)]
    [InlineData("#FF00FF", 300, 100)]
    [InlineData("#FFFFFF", 0, 0)]
    public void Hue_MatchesKnownColors(string hex, double hue, double saturation)
    {
        var (h, s) = ColorMath.ToHue(RgbColor.FromHex(hex));
        Assert.Equal(hue, h, 3);
        Assert.Equal(saturation, s, 3);
        Assert.Equal(hex, ColorMath.FromHue(h, s).Hex);
    }

    [Fact]
    public void Hue_RoundTripsAcrossTheWholeScale()
    {
        for (int hue = 0; hue < 360; hue += 7)
            for (int saturation = 20; saturation <= 100; saturation += 20)
            {
                var (h, s) = ColorMath.ToHue(ColorMath.FromHue(hue, saturation));
                double gap = Math.Abs(h - hue);
                Assert.True(Math.Min(gap, 360 - gap) < 1.5, $"hue {hue}/{saturation} became {h}");
                Assert.InRange(s, saturation - 1, saturation + 1);
            }
    }

    [Theory]
    [InlineData("Microsoft", "10.0.26100.1", false)]
    [InlineData("Microsoft", "6.0.9618.1", true)]
    [InlineData("Intel", "10.29.0.10650", true)]
    public void OldDriverHint_SkipsPartsOfWindows(string maker, string version, bool expected)
        => Assert.Equal(expected, new DriverItemInfo { Manufacturer = maker, DriverVersion = version, DriverDate = new DateTime(2006, 6, 21) }.IsOutdatedHint);
}
