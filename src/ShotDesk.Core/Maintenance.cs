using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ShotDesk.Core;

/// <summary>Что делать при закрытии окна: спросить, свернуть в трей или выйти совсем.</summary>
public enum CloseBehavior { Ask, Tray, Exit }

/// <summary>Режим «Не мешать»: звуки и карточки не показываются до указанного времени.</summary>
public sealed class QuietMode
{
    DateTime? _until;
    public bool IsActive(DateTime now) => _until is { } u && now < u;
    public DateTime? Until => _until;
    public void Start(int minutes, DateTime now) => _until = now.AddMinutes(minutes);
    public void Stop() => _until = null;
    /// <summary>Текст для меню и подсказки; null, если режим выключен.</summary>
    public string? Text(DateTime now) =>
        IsActive(now) ? "Не мешать до " + _until!.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : null;
}

/// <summary>Одна резервная копия: имя папки и подпись для списка.</summary>
public sealed record BackupInfo(string Name, DateTime? Time, IReadOnlyList<string> Files)
{
    public string Title => Time is { } t ? t.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : Name;
}

/// <summary>Копия настроек и расписания раз в день в папке backups рядом с данными.</summary>
public sealed class BackupService
{
    public static readonly string[] Files = { "settings.json", "schedule.json", "state.json", "journal.json", "review.json" };
    readonly string _dataDir;
    readonly Settings _s;

    public BackupService(string dataDir, Settings s) { _dataDir = dataDir; _s = s; }

    public string BackupsDir => Path.Combine(_dataDir, "backups");

    static string Stamp(DateTime t, bool withTime) =>
        t.ToString(withTime ? "yyyy-MM-dd_HH-mm" : "yyyy-MM-dd", CultureInfo.InvariantCulture);

    IEnumerable<string> Existing() =>
        Directory.Exists(BackupsDir)
            ? Directory.GetDirectories(BackupsDir).Select(d => Path.GetFileName(d)!)
                .Where(n => !n.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)).OrderBy(n => n, StringComparer.Ordinal)
            : Enumerable.Empty<string>();

    /// <summary>Делает копию, если включено и сегодня её ещё не было. Возвращает папку копии или null.</summary>
    public string? RunIfDue(DateTime now)
    {
        if (!_s.BackupEnabled) return null;
        var today = Stamp(now, false);
        if (Existing().Any(n => n.StartsWith(today, StringComparison.Ordinal))) return null;
        return Create(now);
    }

    /// <summary>Копия прямо сейчас (кнопка в настройках). Возвращает папку копии.</summary>
    public string Create(DateTime now)
    {
        return Create(now, true, null);
    }

    string Create(DateTime now, bool prune, string? protect)
    {
        var dir = Path.Combine(BackupsDir, Stamp(now, true));
        for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(BackupsDir, Stamp(now, true) + "_" + i);
        // Копия собирается во временной папке и переименовывается: недоделанная копия не попадает в список.
        var tmp = dir + ".tmp";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(tmp);
        try
        {
            foreach (var f in Files)
            {
                var src = Path.Combine(_dataDir, f);
                if (File.Exists(src)) File.Copy(src, Path.Combine(tmp, f), true);
            }
            Directory.Move(tmp, dir);
        }
        catch
        {
            try { Directory.Delete(tmp, true); } catch { }
            throw;
        }
        if (prune) Prune(protect);
        return dir;
    }

    /// <summary>Все копии, новые сверху.</summary>
    public IReadOnlyList<BackupInfo> List() =>
        Existing().OrderByDescending(n => n, StringComparer.Ordinal).Select(n =>
        {
            var dir = Path.Combine(BackupsDir, n);
            var files = Files.Where(f => File.Exists(Path.Combine(dir, f))).ToList();
            DateTime? time = DateTime.TryParseExact(n.Length >= 16 ? n[..16] : n, "yyyy-MM-dd_HH-mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
            return new BackupInfo(n, time, files);
        }).Where(i => i.Files.Count > 0).ToList();

    /// <summary>
    /// Возвращает файлы из копии на место. Перед этим текущие данные сохраняются новой копией,
    /// чтобы восстановление можно было отменить. Копировать нужно при остановленной программе.
    /// </summary>
    public void Restore(string name, DateTime now)
    {
        var dir = Path.Combine(BackupsDir, name);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("Копия не найдена: " + name);
        Create(now, false, null);   // страховка: состояние до восстановления (без чистки — восстанавливаемая копия не должна исчезнуть)
        foreach (var f in Files)
        {
            var src = Path.Combine(dir, f);
            if (File.Exists(src)) SafeFile.WriteAllBytes(Path.Combine(_dataDir, f), File.ReadAllBytes(src));
        }
        Prune(name);
    }

    /// <summary>Оставляет только последние BackupKeepDays копий.</summary>
    void Prune(string? protect = null)
    {
        var keep = Math.Max(1, _s.BackupKeepDays);
        var all = Existing().ToList();
        foreach (var old in all.Take(Math.Max(0, all.Count - keep)).Where(o => o != protect))
            try { Directory.Delete(Path.Combine(BackupsDir, old), true); } catch { /* не критично */ }
    }
}

/// <summary>Проверка свободного места на диске со скриншотами.</summary>
public sealed class DiskWatcher
{
    DateTime? _lastWarn;
    readonly Settings _s;
    public DiskWatcher(Settings s) { _s = s; }

    public static double Gb(long bytes) => bytes / 1024.0 / 1024.0 / 1024.0;

    /// <summary>true — пора предупредить: места меньше порога, а последнее предупреждение было давно (6 часов).</summary>
    public bool ShouldWarn(long freeBytes, DateTime now)
    {
        if (!_s.DiskWarnEnabled) return false;
        if (Gb(freeBytes) >= _s.DiskMinFreeGb) return false;
        if (_lastWarn is { } l && now - l < TimeSpan.FromHours(6)) return false;
        _lastWarn = now;
        return true;
    }

    public static string Describe(long freeBytes, string drive) =>
        $"Свободно {Gb(freeBytes).ToString("0.0", CultureInfo.InvariantCulture)} ГБ на диске {drive}";
}

/// <summary>Текстовый отчёт для разработчика: версия, настройки, состояние и хвост журнала.</summary>
public static class DiagnosticReport
{
    public static string Build(string version, string os, Settings s, string screen, bool ocr, long? freeBytes,
        IEnumerable<string> logTail, IEnumerable<string> cameraLines, string userProfile, string userName)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Отчёт ShotDesk ===");
        sb.AppendLine("Версия: " + version);
        sb.AppendLine("Система: " + os);
        sb.AppendLine("Экран: " + screen);
        sb.AppendLine("Распознавание (русский пакет OCR): " + (ocr ? "есть" : "НЕТ"));
        if (freeBytes is { } f) sb.AppendLine("Свободно на диске со скриншотами: " + DiskWatcher.Gb(f).ToString("0.0", CultureInfo.InvariantCulture) + " ГБ");
        sb.AppendLine();
        sb.AppendLine("--- Настройки ---");
        var shown = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(s, JsonDefaults.Options), JsonDefaults.Options) ?? s;
        if (!string.IsNullOrEmpty(shown.CloudGoogleClientSecret)) shown.CloudGoogleClientSecret = "(скрыт)";
        sb.AppendLine(JsonSerializer.Serialize(shown, JsonDefaults.Options));
        sb.AppendLine();
        sb.AppendLine("--- Проверки бодикамеры ---");
        foreach (var l in cameraLines) sb.AppendLine(l);
        sb.AppendLine();
        sb.AppendLine("--- Журнал (последние строки) ---");
        foreach (var l in logTail) sb.AppendLine(l);
        return Sanitize(sb.ToString(), userProfile, userName);
    }

    /// <summary>Убирает из отчёта имя пользователя Windows и путь к его профилю.</summary>
    public static string Sanitize(string text, string userProfile, string userName)
    {
        if (!string.IsNullOrEmpty(userProfile))
        {
            text = text.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            text = text.Replace(userProfile.Replace("\\", "\\\\"), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);   // в JSON слэши удвоены
        }
        if (userName.Length >= 3) text = text.Replace(userName, "<user>", StringComparison.OrdinalIgnoreCase);
        return text;
    }
}
