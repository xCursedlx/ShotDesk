using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Линтер XAML: числа и цвета в разметке окон должны идти через токены темы.
/// Сейчас таких литералов много, поэтому их число по каждому файлу записано в XamlLintBaseline.txt.
/// Тест падает, если литералов стало больше (новый код обходит токены) или меньше (база устарела: её нужно обновить).
/// Обновить базу: $env:SHOTDESK_LINT_UPDATE = "1"; dotnet test …; Remove-Item Env:SHOTDESK_LINT_UPDATE</summary>
public class XamlLintTests
{
    // имя правила → что ищем в атрибутах
    static readonly (string Rule, Regex Pattern)[] Rules =
    {
        ("radius", new Regex("CornerRadius=\"(?<v>[0-9.,\\s]+)\"")),
        ("font", new Regex("FontSize=\"[0-9.]+\"")),
        ("space", new Regex("(?:Margin|Padding)=\"(?<v>-?[0-9.]+(?:\\s*,\\s*-?[0-9.]+){0,3})\"")),
        ("color", new Regex("=\"#[0-9A-Fa-f]{3,8}\"")),
    };

    static string RepoRoot()
    {
        var starts = new List<string> { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        if (Environment.GetEnvironmentVariable("SHOTDESK_ROOT") is { Length: > 0 } env) starts.Add(env);
        foreach (var start in starts)
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
                if (Directory.Exists(Path.Combine(d.FullName, "src", "ShotDesk.App"))) return d.FullName;
        throw new DirectoryNotFoundException("Не найден src/ShotDesk.App выше " + AppContext.BaseDirectory);
    }

    /// <summary>Файлы темы (Theme.xaml и папка Theme) — единственное место, где числа и цвета разрешены.</summary>
    static bool IsThemeFile(string rel) =>
        rel.Equals("Theme.xaml", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("Theme/", StringComparison.OrdinalIgnoreCase);

    static bool AllZero(string v) => v.Split(',').All(p => double.TryParse(p.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) && x == 0);

    internal static SortedDictionary<string, int> Count(string appDir)
    {
        var result = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(appDir, "*.xaml", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(appDir, path).Replace('\\', '/');
            if (rel.StartsWith("bin/") || rel.StartsWith("obj/") || IsThemeFile(rel)) continue;
            var text = File.ReadAllText(path);
            foreach (var (rule, pattern) in Rules)
            {
                var n = 0;
                foreach (Match m in pattern.Matches(text))
                    if (!m.Groups["v"].Success || !AllZero(m.Groups["v"].Value)) n++;
                if (n > 0) result[rel + " " + rule] = n;
            }
        }
        return result;
    }

    static string BaselinePath(string root) => Path.Combine(root, "tests", "ShotDesk.Core.Tests", "XamlLintBaseline.txt");

    static SortedDictionary<string, int> ReadBaseline(string path)
    {
        var map = new SortedDictionary<string, int>(StringComparer.Ordinal);
        if (!File.Exists(path)) return map;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            var cut = line.LastIndexOf(' ');
            map[line[..cut]] = int.Parse(line[(cut + 1)..]);
        }
        return map;
    }

    [Fact]
    public void Xaml_literals_do_not_grow_beyond_baseline()
    {
        var root = RepoRoot();
        var current = Count(Path.Combine(root, "src", "ShotDesk.App"));
        var basePath = BaselinePath(root);

        if (Environment.GetEnvironmentVariable("SHOTDESK_LINT_UPDATE") == "1")
        {
            var sb = new StringBuilder("# Литералы в XAML вне темы: файл, правило, сколько. Число должно только уменьшаться.\n");
            foreach (var (k, v) in current) sb.Append(k).Append(' ').Append(v).Append('\n');
            File.WriteAllText(basePath, sb.ToString());
            return;
        }

        var baseline = ReadBaseline(basePath);
        var problems = new List<string>();
        foreach (var key in current.Keys.Union(baseline.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            current.TryGetValue(key, out var now);
            baseline.TryGetValue(key, out var was);
            if (now > was) problems.Add($"{key}: было {was}, стало {now} — используйте токен темы вместо числа или цвета");
            else if (now < was) problems.Add($"{key}: было {was}, стало {now} — хорошо, обновите XamlLintBaseline.txt");
        }
        Assert.True(problems.Count == 0, "\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Lint_rules_catch_literals_and_skip_zero_and_resources()
    {
        var dir = Path.Combine(Path.GetTempPath(), "shotdesk_lint_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Page.xaml"),
                "<Border CornerRadius=\"8\" Margin=\"0\" Padding=\"12,4\" Background=\"#FF0000\">" +
                "<TextBlock FontSize=\"{StaticResource FontBody}\" Margin=\"{StaticResource Space2}\"/>" +
                "<TextBlock FontSize=\"14\" Margin=\"0,0,0,0\"/></Border>");
            File.WriteAllText(Path.Combine(dir, "Theme.xaml"), "<Border CornerRadius=\"8\" FontSize=\"14\"/>");
            var c = Count(dir);
            Assert.Equal(1, c["Page.xaml radius"]);
            Assert.Equal(1, c["Page.xaml font"]);
            Assert.Equal(1, c["Page.xaml space"]);
            Assert.Equal(1, c["Page.xaml color"]);
            Assert.DoesNotContain(c.Keys, k => k.StartsWith("Theme.xaml"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
