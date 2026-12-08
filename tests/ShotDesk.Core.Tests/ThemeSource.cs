using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Тема разложена по файлам: Theme.xaml собирает Theme/Tokens, Theme/Icons и Theme/Classic.
/// Тесты, которые ищут ключи темы, читают все части вместе.</summary>
static class ThemeSource
{
    public static string AppDir()
    {
        var starts = new List<string> { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        if (Environment.GetEnvironmentVariable("SHOTDESK_ROOT") is { Length: > 0 } env) starts.Add(env);
        foreach (var start in starts)
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            {
                var p = Path.Combine(d.FullName, "src", "ShotDesk.App");
                if (File.Exists(Path.Combine(p, "Theme.xaml"))) return p;
            }
        throw new DirectoryNotFoundException("Не найден src/ShotDesk.App выше " + AppContext.BaseDirectory);
    }

    /// <summary>Текст Theme.xaml и всех файлов папки Theme подряд, кроме Theme/New: новый стиль намеренно перекрывает ключи классического.</summary>
    public static string All()
    {
        var dir = AppDir();
        var parts = new List<string> { File.ReadAllText(Path.Combine(dir, "Theme.xaml")) };
        var themeDir = Path.Combine(dir, "Theme");
        if (Directory.Exists(themeDir))
            foreach (var f in Directory.EnumerateFiles(themeDir, "*.xaml", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)
                                       .Where(f => !f.Replace('\\', '/').Contains("/Theme/New/")))
                parts.Add(File.ReadAllText(f));
        return string.Join("\n", parts);
    }
}

public class ThemeSplitTests
{
    [Fact]
    public void Theme_xaml_merges_tokens_icons_and_classic_styles_in_order()
    {
        var dir = ThemeSource.AppDir();
        var theme = File.ReadAllText(Path.Combine(dir, "Theme.xaml"));
        var order = new[] { "Theme/Tokens/Colors.xaml", "Theme/Tokens/Shape.xaml", "Theme/Icons.xaml", "Theme/Classic/Controls.xaml", "Theme/Classic/Components.xaml" };
        var last = -1;
        foreach (var part in order)
        {
            var at = theme.IndexOf("Source=\"" + part + "\"", StringComparison.Ordinal);
            Assert.True(at > last, part + " должен подключаться после предыдущих частей");
            Assert.True(File.Exists(Path.Combine(dir, part.Replace('/', Path.DirectorySeparatorChar))), part + " не найден");
            last = at;
        }
    }

    [Fact]
    public void Classic_styles_merge_the_tokens_they_reference()
    {
        // при загрузке словаря его StaticResource не видят соседей по Theme.xaml (иначе падение при старте: «не найден RadiusPill»)
        var controls = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "Classic", "Controls.xaml"));
        foreach (var part in new[] { "Theme/Tokens/Colors.xaml", "Theme/Tokens/Shape.xaml", "Theme/Icons.xaml" })
            Assert.Contains("Source=\"/ShotDesk;component/" + part + "\"", controls);
    }

    [Fact]
    public void Each_theme_key_is_defined_once()
    {
        var keys = System.Text.RegularExpressions.Regex.Matches(ThemeSource.All(), "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        var dup = keys.GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(dup);
    }
}
