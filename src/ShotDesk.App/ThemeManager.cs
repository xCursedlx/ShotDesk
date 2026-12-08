using System.Windows;
using System.Windows.Media;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>Переключает дневную и ночную палитру: подменяет кисти в ресурсах приложения.
/// Окна ссылаются на них через DynamicResource, поэтому всё перекрашивается сразу.</summary>
public static partial class ThemeManager
{
    // ключ → (светлая день, светлая ночь, тёмная день, тёмная ночь)
    static readonly Dictionary<string, (string LightDay, string LightNight, string DarkDay, string DarkNight)> Palette = new()
    {
        ["BgBrush"] = ("#DDD6C6", "#D9BC9C", "#2C2923", "#232725"),
        ["PanelBrush"] = ("#F2EEE5", "#F0DFCB", "#36322B", "#2F3532"),
        ["Panel2Brush"] = ("#E7E1D3", "#E6D1B9", "#413C34", "#394039"),
        ["LineBrush"] = ("#CBC3B0", "#C9AA88", "#4C463C", "#454C47"),
        ["TextBrush"] = ("#2B2A27", "#33261C", "#EDEAE2", "#EDEAE2"),
        ["SubBrush"] = ("#5F5B51", "#5C4636", "#B0AA9A", "#A9AFA4"),
        ["AccentBrush"] = ("#4B6E5A", "#4F6646", "#9DBBA9", "#9DBBA9"),
        ["OnAccentBrush"] = ("#FFFFFF", "#FFFFFF", "#1E2521", "#1E2521"),
        ["OnOkBrush"] = ("#FFFFFF", "#FFFFFF", "#16241C", "#16241C"),
        ["OnPeachBrush"] = ("#5A3420", "#5A2412", "#2E1B12", "#2E1B12"),
        ["OkBrush"] = ("#3B7656", "#3C6A4F", "#8CC3A5", "#8CC3A5"),
        ["ErrBrush"] = ("#A83F36", "#A03D35", "#E58C82", "#E58C82"),
        ["HoverBrush"] = ("#D3DDD1", "#EBCFB4", "#3F4A40", "#3A4A41"),
        ["WarnBgBrush"] = ("#EBD3C3", "#F8DDCC", "#4F4037", "#4D3F38"),
        ["PeachBrush"] = ("#D9A58B", "#E49A78", "#E2B49C", "#E2B49C"),
        ["PeachTextBrush"] = ("#7A4B33", "#6B2A16", "#F0CDB9", "#F0CDB9"),
        ["PauseBrush"] = ("#BDB5A1", "#C9AA88", "#524C41", "#4A524C"),
        ["Hue0Brush"] = ("#7E9C8A", "#7E9C8A", "#9DBBA9", "#9DBBA9"),
        ["HueTint0Brush"] = ("#CBD8CB", "#CBD8CB", "#3A4A41", "#3A4A41"),
        ["Hue1Brush"] = ("#8FA7B8", "#8FA7B8", "#9DB6C7", "#9DB6C7"),
        ["HueTint1Brush"] = ("#CAD8E1", "#CAD8E1", "#36444E", "#36444E"),
        ["Hue2Brush"] = ("#D9A58B", "#D9A58B", "#E2B49C", "#E2B49C"),
        ["HueTint2Brush"] = ("#EBD2C3", "#EBD2C3", "#55423A", "#55423A"),
        ["Hue3Brush"] = ("#C2A46B", "#C2A46B", "#D4BB86", "#D4BB86"),
        ["HueTint3Brush"] = ("#E6D9B8", "#E6D9B8", "#4E4733", "#4E4733"),
        ["Hue4Brush"] = ("#A99CC4", "#A99CC4", "#BDB2D6", "#BDB2D6"),
        ["HueTint4Brush"] = ("#DAD3E6", "#DAD3E6", "#443F52", "#443F52"),
        ["Hue5Brush"] = ("#C99AA3", "#C99AA3", "#D8AEB6", "#D8AEB6"),
        ["HueTint5Brush"] = ("#E9D1D6", "#E9D1D6", "#52403F", "#52403F"),
        ["Hue6Brush"] = ("#7FB3B0", "#7FB3B0", "#98C8C4", "#98C8C4"),
        ["HueTint6Brush"] = ("#CBE0DE", "#CBE0DE", "#34494A", "#34494A"),
        ["Hue7Brush"] = ("#8E9AD0", "#8E9AD0", "#A6B0DE", "#A6B0DE"),
        ["HueTint7Brush"] = ("#D3D8EE", "#D3D8EE", "#3D4262", "#3D4262"),
        ["ScrollThumbBrush"] = ("#C2BAA6", "#C9AA88", "#524C41", "#4A524C"),
        ["ScrollThumbHoverBrush"] = ("#A59D88", "#A98B69", "#736C5C", "#6A746D"),
    };

    /// <summary>Текущий цвет из палитры по ключу кисти (для меню в трее и других не-WPF мест).</summary>
    public static System.Drawing.Color GetColor(string key, System.Drawing.Color fallback)
    {
        try
        {
            if (Application.Current?.Resources[key] is SolidColorBrush b)
                return System.Drawing.Color.FromArgb(b.Color.A, b.Color.R, b.Color.G, b.Color.B);
        }
        catch { }
        return fallback;
    }

    static bool? _night;
    static bool? _dark;
    static string? _style;

    /// <summary>Сейчас включена ночная (по времени смены) палитра.</summary>
    public static bool IsNight => _night == true;

    /// <summary>Выбрана тёмная схема оформления (а не светлая).</summary>
    public static bool IsDark => _dark == true;

    /// <summary>Вызывается при старте, после смены настроек и каждую секунду из часов: перекрашивает, только если тема изменилась.
    /// <paramref name="preview"/> — выбор на открытой странице настроек: он виден сразу, ещё до сохранения.</summary>
    public static void Update(Settings s, DateTime nowMsk, (ShotDesk.Core.ThemeMode Mode, ThemeScheme Scheme)? preview = null)
    {
        var (mode, scheme) = preview ?? (s.ThemeMode, s.ThemeScheme);
        Apply(ThemeRules.IsNight(mode, s, nowMsk), scheme == ThemeScheme.Dark);
    }

    public static void Apply(bool night, bool dark)
    {
        var style = UiStyleLoader.Current;
        if (_night == night && _dark == dark && _style == style) return;
        var app = Application.Current;
        if (app == null) return;
        _night = night; _dark = dark; _style = style;
        foreach (var (key, c) in PaletteFor(style))
        {
            var hex = dark ? (night ? c.DarkNight : c.DarkDay) : (night ? c.LightNight : c.LightDay);
            app.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
        Changed?.Invoke(dark);
    }

    /// <summary>Палитра сменилась (true — тёмная схема); для заголовка окон и значка в трее.</summary>
    public static event Action<bool>? Changed;
}
