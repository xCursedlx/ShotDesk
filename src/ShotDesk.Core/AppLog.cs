using System.Globalization;

namespace ShotDesk.Core;

/// <summary>Простой журнал действий в файл (по файлу на день).</summary>
public static class AppLog
{
    static readonly object Gate = new();
    public static string? Directory { get; set; }

    /// <summary>Сколько дней хранятся файлы журнала.</summary>
    public const int KeepDays = 30;
    static bool _cleaned;

    /// <summary>Удаляет файлы журнала старше KeepDays. Возвращает число удалённых.</summary>
    public static int Cleanup(string dir, DateTime now)
    {
        int n = 0;
        try
        {
            foreach (var f in System.IO.Directory.EnumerateFiles(dir, "*.log"))
                if (File.GetLastWriteTime(f) < now.AddDays(-KeepDays))
                    try { File.Delete(f); n++; } catch { }
        }
        catch { }
        return n;
    }

    static readonly HashSet<string> _once = new();

    /// <summary>Пишет сообщение один раз за запуск для каждого ключа: для ошибок, которые могут повторяться (кэш миниатюр и т. п.), чтобы не засорять журнал.</summary>
    public static void WriteOnce(string key, string message)
    {
        bool first;
        lock (Gate) first = _once.Add(key);
        if (first) Write(message);
    }

    public static void Write(string message)
    {
        if (Directory == null) return;
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                if (!_cleaned) { _cleaned = true; Cleanup(Directory, DateTime.Now); }
                var msk = DateTime.UtcNow.AddHours(3);   // как всё остальное в программе: время МСК
                var file = Path.Combine(Directory, msk.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");
                File.AppendAllText(file, msk.ToString("HH:mm:ss ", CultureInfo.InvariantCulture) + message + Environment.NewLine);
            }
        }
        catch { /* журнал не должен ронять программу */ }
    }
}
