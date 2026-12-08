using System.Windows;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>Подключает словари выбранного стиля интерфейса. Theme.xaml по умолчанию собран из Theme/Classic;
/// для нового стиля те же места занимают Theme/New/Controls.xaml и Theme/New/Components.xaml, а в конец добавляется Theme/New/Tokens.xaml.
/// Вызывается при запуске до создания окон: StaticResource в окнах берут значения из словарей в момент загрузки окна,
/// поэтому стиль меняется только перезапуском.</summary>
public static class UiStyleLoader
{
    /// <summary>Стиль, с которым запущена программа.</summary>
    public static string Current { get; private set; } = UiStyles.Classic;

    public static void Apply(Application app, string? style)
    {
        Current = UiStyles.Normalize(style);
        if (Current == UiStyles.Classic) return;
        var theme = app.Resources.MergedDictionaries.FirstOrDefault(d => d.Source?.OriginalString.EndsWith("Theme.xaml", StringComparison.OrdinalIgnoreCase) == true);
        if (theme == null) { AppLog.Write("Стиль интерфейса: Theme.xaml не найден, остаётся классический"); Current = UiStyles.Classic; return; }
        var parts = theme.MergedDictionaries;
        // сначала загружаем всё новое и только потом подменяем: сбой на втором словаре не оставит тему наполовину новой
        var swap = new List<(int At, ResourceDictionary New)>();
        ResourceDictionary tokens;
        var file = "";
        try
        {
            for (int i = 0; i < parts.Count; i++)
            {
                var src = parts[i].Source?.OriginalString ?? "";
                var at = src.IndexOf("Theme/Classic/", StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                file = src[(at + "Theme/Classic/".Length)..];
                swap.Add((i, Load(file)));
            }
            file = "Tokens.xaml";
            tokens = Load(file);
        }
        catch (Exception ex)
        {
            // новый словарь не загрузился: лучше запуститься в классическом, чем не запуститься вовсе
            AppLog.Write("Стиль интерфейса: не удалось подключить Theme/New/" + file + ": " + ex.Message);
            Current = UiStyles.Classic;   // раскладка окна тоже остаётся классической: шаблонов нового стиля нет
            return;
        }
        foreach (var (i, d) in swap) parts[i] = d;
        parts.Add(tokens);   // последним: размеры нового стиля перекрывают классические
    }

    static ResourceDictionary Load(string file) => new() { Source = new Uri("/ShotDesk;component/Theme/New/" + file, UriKind.Relative) };
}
