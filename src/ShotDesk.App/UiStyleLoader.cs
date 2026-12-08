using System.Windows;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>Подключает словари выбранного стиля интерфейса. Theme.xaml по умолчанию собран из Theme/Classic;
/// для нового стиля те же места занимают Theme/New/Controls.xaml и Theme/New/Components.xaml.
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
        for (int i = 0; i < parts.Count; i++)
        {
            var src = parts[i].Source?.OriginalString ?? "";
            var at = src.IndexOf("Theme/Classic/", StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            var file = src[(at + "Theme/Classic/".Length)..];
            try
            {
                parts[i] = new ResourceDictionary { Source = new Uri("/ShotDesk;component/Theme/New/" + file, UriKind.Relative) };
            }
            catch (Exception ex)
            {
                // новый словарь не загрузился: лучше запуститься в классическом, чем не запуститься вовсе
                AppLog.Write("Стиль интерфейса: не удалось подключить Theme/New/" + file + ": " + ex.Message);
                Current = UiStyles.Classic;   // раскладка окна тоже остаётся классической: шаблонов нового стиля нет
            }
        }
    }
}
