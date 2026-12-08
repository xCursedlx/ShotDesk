using System.Globalization;
using System.Text.RegularExpressions;

namespace ShotDesk.Core;

public sealed class FolderNode
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>Число скриншотов внутри, включая вложенные папки.</summary>
    public int Count { get; set; }
    public bool IsReview { get; set; }
    public List<FolderNode> Children { get; } = new();
}

public static class LibraryScanner
{
    static readonly Regex WeekName = new(@"^(\d{2})\.(\d{2})_\d{2}\.\d{2}$");

    public static bool IsWeekFolder(string name) => WeekName.IsMatch(name);

    public static FolderNode Scan(string root, Settings s)
    {
        Directory.CreateDirectory(root);
        var node = new FolderNode { Name = System.IO.Path.GetFileName(root.TrimEnd('\\', '/')), Path = root };
        Fill(node, s);
        return node;
    }

    static void Fill(FolderNode node, Settings s)
    {
        int count = Directory.EnumerateFiles(node.Path, "*.png").Count();
        foreach (var dir in Directory.EnumerateDirectories(node.Path).OrderBy(d => OrderKey(d, System.IO.Path.GetFileName(d)), StringComparer.Ordinal))
        {
            var name = System.IO.Path.GetFileName(dir);
            var child = new FolderNode { Name = name, Path = dir, IsReview = name == s.ReviewFolder };
            Fill(child, s);
            node.Children.Add(child);
            count += child.Count;
        }
        node.Count = count;
    }

    static readonly Regex EventName = new(@"^(.*)_(\d{2})\.(\d{2})_(\d{2})-(\d{2})$");

    // Недели идут первыми, свежие сверху (по настоящей дате, в том числе через границу года);
    // папки событий внутри недели: по названию, затем по времени от раннего к позднему; остальное по алфавиту.
    static string OrderKey(string dir, string name)
    {
        var m = WeekName.Match(name);
        if (m.Success)
        {
            var start = WeekStart(dir, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
            return "0_" + (99999999 - int.Parse(start.ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)).ToString("00000000", CultureInfo.InvariantCulture);
        }
        var e = EventName.Match(name);
        if (e.Success)
        {
            int day = int.Parse(e.Groups[2].Value, CultureInfo.InvariantCulture), month = int.Parse(e.Groups[3].Value, CultureInfo.InvariantCulture);
            // месяц раньше месяца начала недели (январь после декабря) — следующий год
            int shift = 0;
            var weekDir = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(dir) ?? "") ?? "";
            var wm = WeekName.Match(System.IO.Path.GetFileName(weekDir));
            if (wm.Success && month < int.Parse(wm.Groups[2].Value, CultureInfo.InvariantCulture)) shift = 1;
            return "1_" + e.Groups[1].Value + "_" + (shift * 10000 + month * 100 + day).ToString("00000", CultureInfo.InvariantCulture)
                + "_" + e.Groups[4].Value + e.Groups[5].Value;
        }
        return "2_" + name;
    }

    /// <summary>Подпись недели с годом для интерфейса: «30.11–06.12.2026» (через границу года — «28.12.2026–03.01.2027»). На диске имя папки без года.</summary>
    public static string WeekTitle(string dir, int fallbackYear = 0)
    {
        var name = System.IO.Path.GetFileName(dir.TrimEnd('\\', '/'));
        var m = WeekName.Match(name);
        if (!m.Success) return name;
        var start = WeekStart(dir, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), fallbackYear);
        var end = start.AddDays(6);
        var endText = end.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        return end.Year == start.Year
            ? start.ToString("dd.MM", CultureInfo.InvariantCulture) + "–" + endText
            : start.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + "–" + endText;
    }

    /// <summary>Дата начала недели с годом: год берётся из имён файлов внутри (гггг-мм-дд_…), иначе из времени папки.</summary>
    static DateTime WeekStart(string dir, int day, int month, int fallbackYear = 0)
    {
        DateTime? seen = null;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.png", SearchOption.AllDirectories))
            {
                var n = System.IO.Path.GetFileName(f);
                if (n.Length >= 10 && DateTime.TryParseExact(n.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) { seen = d; break; }
            }
        }
        catch { }
        int year = seen?.Year ?? (Directory.Exists(dir) ? Directory.GetLastWriteTime(dir).Year : (fallbackYear > 0 ? fallbackYear : DateTime.Now.Year));
        DateTime Make(int y) { try { return new DateTime(y, month, day); } catch { return new DateTime(y, month, 1); } }
        if (seen is { } s)
        {
            foreach (var y in new[] { s.Year, s.Year - 1 })
            {
                var st = Make(y);
                if (s >= st && s <= st.AddDays(7)) return st;
            }
        }
        return Make(year);
    }

    /// <summary>Виртуальный просмотр «Все на проверку»: файлы из папок «На проверку» всех недель.</summary>
    public static IReadOnlyList<string> ReviewFiles(string root, Settings s)
    {
        if (!Directory.Exists(root)) return Array.Empty<string>();
        return Directory.EnumerateDirectories(root)
            .Select(w => System.IO.Path.Combine(w, s.ReviewFolder))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.png"))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
    }
}
