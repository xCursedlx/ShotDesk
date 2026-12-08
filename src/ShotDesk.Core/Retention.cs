using System.Globalization;
using System.Text.RegularExpressions;

namespace ShotDesk.Core;

/// <summary>Неделя, чей срок вышел. Files — сколько в ней кадров, Review — сколько из них неразобранных в «На проверку».</summary>
public sealed record RetentionWeek(string Name, string Path, int Files, int Review)
{
    public bool Blocked => Review > 0;
}

public sealed record RetentionResult(int WeeksDeleted, int FilesDeleted, int Failed, IReadOnlyList<RetentionWeek> Blocked);

/// <summary>
/// Автоудаление старых недель. Папка недели удаляется с диска насовсем (без корзины), когда её последний день старше срока Settings.KeepWeeks:
/// вместе с ней уходят кадры действий, дежурств и брифингов этой недели. Не трогаются: свои папки в корне и «В обработке».
/// Если в «На проверку» недели остались кадры, неделя не удаляется (человек должен их разобрать): она попадает в Blocked, и приложение напоминает.
/// Удаляются только png; чужие файлы в неделе остаются, а с ними и их папка.
/// Пока человек не подтвердил срок (Settings.RetentionConfirmed), ничего не удаляется.
/// </summary>
public static class ScreenshotRetention
{
    /// <summary>Автоудаление включено: срок подтверждён человеком и больше нуля (0 — не удалять).</summary>
    public static bool Enabled(Settings s) => s.RetentionConfirmed && s.KeepWeeks > 0;

    static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,   // ссылки и точки соединения не обходим: можно выйти за корневую папку
    };

    static readonly Regex WeekName = new(@"^(\d{2})\.(\d{2})_(\d{2})\.(\d{2})$");

    /// <summary>Корневая папка годна для чистки: существует и это не корень диска.</summary>
    static bool RootIsSafe(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return false;
        var full = Path.GetFullPath(root).TrimEnd('\\', '/');
        var driveRoot = (Path.GetPathRoot(full) ?? "").TrimEnd('\\', '/');
        return full.Length > 0 && !string.Equals(full, driveRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Последний день недели по имени папки «дд.мм_дд.мм». В имени нет года, поэтому он берётся из времени кадров недели:
    /// из нескольких вариантов (год -1, 0, +1) выбирается ближайший к ним. null — имя не разобрать.
    /// </summary>
    public static DateTime? WeekEnd(string folderName, DateTime reference)
    {
        var m = WeekName.Match(folderName);
        if (!m.Success) return null;
        int day = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), month = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
        DateTime? best = null;
        for (int y = reference.Year - 1; y <= reference.Year + 1; y++)
        {
            if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(y, month)) continue;
            var cand = new DateTime(y, month, day);
            if (best == null || Math.Abs((cand - reference).TotalDays) < Math.Abs((best.Value - reference).TotalDays)) best = cand;
        }
        return best;
    }

    static DateTime ShotTime(string root, string file, Settings s) =>
        ShotMetaReader.Read(root, file, s).Time ?? File.GetLastWriteTimeUtc(file).AddHours(3);   // МСК = UTC+3 круглый год

    /// <summary>Недели, срок которых вышел при сроке <paramref name="weeks"/>. Ничего не удаляет.</summary>
    public static IReadOnlyList<RetentionWeek> Expired(Settings s, DateTime nowMsk, int weeks)
    {
        var list = new List<RetentionWeek>();
        var root = s.RootFolder;
        if (weeks <= 0 || !RootIsSafe(root)) return list;
        var cutoff = nowMsk.AddDays(-7.0 * weeks);
        foreach (var week in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(week);
            if (!LibraryScanner.IsWeekFolder(name)) continue;
            if ((File.GetAttributes(week) & FileAttributes.ReparsePoint) != 0) continue;
            try
            {
                var review = Path.Combine(week, s.ReviewFolder) + Path.DirectorySeparatorChar;
                int files = 0, inReview = 0;
                DateTime newest = DateTime.MinValue;
                foreach (var f in Directory.EnumerateFiles(week, "*.png", Walk))
                {
                    files++;
                    if (f.StartsWith(review, StringComparison.OrdinalIgnoreCase)) inReview++;
                    var t = ShotTime(root, f, s);
                    if (t > newest) newest = t;
                }
                var reference = files > 0 ? newest : Directory.GetLastWriteTime(week);
                if (WeekEnd(name, reference) is not { } end) continue;
                if (end.AddDays(1).AddSeconds(-1) < cutoff) list.Add(new RetentionWeek(name, week, files, inReview));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>Удаляет недели с вышедшим сроком. Без подтверждённого срока ничего не делает; недели с кадрами в «На проверку» пропускает.</summary>
    public static RetentionResult Run(Settings s, DateTime nowMsk)
    {
        if (!Enabled(s)) return new(0, 0, 0, Array.Empty<RetentionWeek>());
        int weeksDeleted = 0, filesDeleted = 0, failed = 0;
        var blocked = new List<RetentionWeek>();
        foreach (var w in Expired(s, nowMsk, s.KeepWeeks))
        {
            if (w.Blocked) { blocked.Add(w); continue; }
            int before = filesDeleted;
            foreach (var f in Directory.EnumerateFiles(w.Path, "*.png", Walk).ToList())
            {
                try
                {
                    File.SetAttributes(f, FileAttributes.Normal);   // кадр «только для чтения» тоже уходит
                    File.Delete(f);
                    filesDeleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;   // занят другой программой: неделя останется, попробуем при следующей чистке
                    AppLog.Write($"Автоудаление: {Path.GetFileName(f)} не удалён: {ex.Message}");
                }
            }
            RemoveEmptyFolders(w.Path);
            if (!Directory.Exists(w.Path)) weeksDeleted++;
            AppLog.Write($"Автоудаление: неделя {w.Name}, удалено кадров {filesDeleted - before}");
        }
        return new(weeksDeleted, filesDeleted, failed, blocked);
    }

    /// <summary>Убирает пустые папки внутри недели и саму неделю, если она опустела.</summary>
    static void RemoveEmptyFolders(string week)
    {
        foreach (var d in Directory.EnumerateDirectories(week, "*", Walk).OrderByDescending(d => d.Length))   // вложенные раньше родителей
            TryRemoveEmpty(d);
        TryRemoveEmpty(week);
    }

    static void TryRemoveEmpty(string dir)
    {
        try
        {
            if (Directory.EnumerateFileSystemEntries(dir).Any()) return;
            Directory.Delete(dir, recursive: false);   // только пустую: непустая не удалится
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
