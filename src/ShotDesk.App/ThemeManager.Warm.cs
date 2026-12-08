using ShotDesk.Core;

namespace ShotDesk.UI;

public static partial class ThemeManager
{
    /// <summary>Палитра «Тёплый пульт» для нового стиля: тёмная — графит с тёплым оттенком и мятным акцентом,
    /// светлая — тёплая бумага. Порядок тот же: (светлая день, светлая ночь, тёмная день, тёмная ночь).
    /// Ключей, которых здесь нет (цвета меток Hue*), берутся из классической палитры.</summary>
    static readonly Dictionary<string, (string LightDay, string LightNight, string DarkDay, string DarkNight)> WarmPult = new()
    {
        ["BgBrush"] = ("#E3DDD0", "#E0CBB0", "#161513", "#131614"),
        ["PanelBrush"] = ("#F6F2EA", "#F4E6D3", "#211F1B", "#1C201D"),
        ["Panel2Brush"] = ("#ECE6DA", "#EAD8C1", "#2A2722", "#252A26"),
        ["LineBrush"] = ("#D2CAB9", "#CFB494", "#3A362F", "#343A35"),
        ["TextBrush"] = ("#1F1D19", "#2E241B", "#ECE6DA", "#E8EAE4"),
        ["SubBrush"] = ("#5B5448", "#5A4535", "#A39A8B", "#9DA59B"),
        ["AccentBrush"] = ("#3D6A52", "#4A6342", "#9DCBB0", "#9DCBB0"),
        ["OnAccentBrush"] = ("#FFFFFF", "#FFFFFF", "#10201A", "#10201A"),
        ["OnOkBrush"] = ("#FFFFFF", "#FFFFFF", "#10201A", "#10201A"),
        ["OnPeachBrush"] = ("#5A3420", "#5A2412", "#2A1608", "#2A1608"),
        ["OkBrush"] = ("#3A7454", "#3C6A4F", "#8CC3A5", "#8CC3A5"),
        ["ErrBrush"] = ("#A63C33", "#A03D35", "#F08A80", "#F08A80"),
        ["HoverBrush"] = ("#DDE4D9", "#ECD5BA", "#2E312B", "#29322C"),
        ["WarnBgBrush"] = ("#F1DACA", "#F7DCCA", "#3A3128", "#382F29"),
        ["PeachBrush"] = ("#D9A58B", "#E49A78", "#E8B08E", "#E8B08E"),
        ["PeachTextBrush"] = ("#7A4B33", "#6B2A16", "#F2C7AA", "#F2C7AA"),
        ["PauseBrush"] = ("#C4BCAA", "#CDB596", "#4A453C", "#424A44"),
        ["ScrollThumbBrush"] = ("#C9C1AE", "#CDB596", "#3A362F", "#343A35"),
        ["ScrollThumbHoverBrush"] = ("#A59D88", "#A98B69", "#5A544A", "#56605A"),
    };

    /// <summary>Палитра для стиля интерфейса, выбранного при запуске.</summary>
    static Dictionary<string, (string LightDay, string LightNight, string DarkDay, string DarkNight)> PaletteFor(string style)
    {
        if (style != UiStyles.New) return Palette;
        var map = new Dictionary<string, (string LightDay, string LightNight, string DarkDay, string DarkNight)>(Palette);
        foreach (var (k, v) in WarmPult) map[k] = v;
        return map;
    }
}
