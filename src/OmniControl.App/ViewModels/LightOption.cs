using System.Windows.Media;
using OmniControl.App.Views;
using OmniControl.Core.Models;

namespace OmniControl.App.ViewModels;

public sealed record LightOption(RgbEffectMode Mode, string Name, string IconKey, string Hint)
{
    public Geometry Icon => Icons.Get(IconKey);
    public static string FormatSpeed(LightSpeed speed)
        => (speed.Percent / 100.0).ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("uk-UA")) + "×";

    public static IReadOnlyList<LightOption> All { get; } = new LightOption[]
    {
        new(RgbEffectMode.Static, "Рівне", "ILight", "Кольори без руху"),
        new(RgbEffectMode.Breathing, "Пульс", "IPulse", "Світло плавно набирає яскравість і згасає"),
        new(RgbEffectMode.ColorCycle, "Веселка", "IPalette", "Кольори набору один за одним пливуть по клавішах"),
        new(RgbEffectMode.Sweep, "Хвиля", "IWave", "Світлі смуги одна за одною"),
        new(RgbEffectMode.Pendulum, "Маятник", "IPendulum", "Світла смуга рухається туди й назад"),
        new(RgbEffectMode.Ripple, "Кола", "IRipple", "Кільця світла розходяться від центру"),
        new(RgbEffectMode.Heartbeat, "Серце", "IHeart", "Два удари з короткою паузою"),
        new(RgbEffectMode.Sparkles, "Іскри", "ISparkles", "Клавіші спалахують кожна сама по собі"),
        new(RgbEffectMode.Duet, "Дует", "IDuet", "Два кольори широкими смугами"),
        new(RgbEffectMode.Fire, "Вогонь", "IFire", "Язики полум’я, найгарячіші знизу"),
        new(RgbEffectMode.Ocean, "Океан", "IOcean", "Хвилі: світліші гребені, темніші западини"),
        new(RgbEffectMode.Aurora, "Сяйво", "IAurora", "Кольори повільно вигинаються, як полярне сяйво"),
        new(RgbEffectMode.Sunset, "Захід", "ISunset", "Дуже повільна зміна кольорів"),
        new(RgbEffectMode.Off, "Вимк.", "IPower", "Вимкнути світло на вибраних пристроях")
    };

    public static LightOption For(RgbEffectMode mode)
        => All.FirstOrDefault(o => o.Mode == (mode == RgbEffectMode.Wave ? RgbEffectMode.ColorCycle : mode)) ?? All[0];
}
