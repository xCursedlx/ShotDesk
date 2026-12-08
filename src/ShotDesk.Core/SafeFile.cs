using System.Text;
using System.Text.Json;

namespace ShotDesk.Core;

/// <summary>
/// Безопасная запись и чтение файлов данных: запись идёт во временный файл и подменяет целевой
/// (сбой питания или падение посреди записи не оставляют обрезанный файл), прежняя версия
/// остаётся рядом как «.bak». Чтение битого файла не роняет программу: он откладывается как
/// «.bad-…», берётся копия «.bak» или значения по умолчанию.
/// </summary>
public static class SafeFile
{
    static readonly UTF8Encoding Utf8 = new(false);

    public static void WriteAllText(string path, string text) => WriteAllBytes(path, Utf8.GetBytes(text));

    public static void WriteAllBytes(string path, byte[] data)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + ".tmp";
        Retry(() =>
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }
            if (File.Exists(full)) File.Replace(tmp, full, full + ".bak", true);
            else File.Move(tmp, full);
        }, () => { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } });
    }

    static void Retry(Action act, Action cleanup)
    {
        for (int i = 0; ; i++)
        {
            try { act(); return; }
            catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && i < 4)
            {
                cleanup();
                Thread.Sleep(40 * (i + 1));
            }
            catch { cleanup(); throw; }
        }
    }
}

/// <summary>Чтение JSON-файлов данных с восстановлением и заметками для пользователя.</summary>
public static class DataRecovery
{
    static readonly object Gate = new();
    static readonly List<string> _notes = new();

    /// <summary>Что произошло при загрузке (например «файл settings.json был повреждён»). Показывается один раз.</summary>
    public static IReadOnlyList<string> Notes { get { lock (Gate) return _notes.ToArray(); } }
    public static void ClearNotes() { lock (Gate) _notes.Clear(); }
    static void Note(string s) { lock (Gate) _notes.Add(s); AppLog.Write("Восстановление данных: " + s); }

    /// <summary>Сообщение, которое покажется при запуске (например, о том, что изменилось при обновлении).</summary>
    public static void AddNote(string s) => Note(s);

    /// <summary>
    /// Читает файл через <paramref name="parse"/>. Нет файла — null. Файл не читается: он
    /// откладывается в «.bad-…», пробуется «.bak»; если и она негодна — null.
    /// </summary>
    public static T? Load<T>(string path, Func<string, T?> parse, string title) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return parse(ReadWithRetry(path)); }
        catch (Exception e) when (e is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            var bad = path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try { File.Copy(path, bad, true); } catch { bad = "(не удалось сохранить копию)"; }
            var bak = path + ".bak";
            if (File.Exists(bak))
            {
                try
                {
                    var v = parse(File.ReadAllText(bak));
                    Note($"{title}: файл повреждён, взята предыдущая версия. Повреждённый файл сохранён: {bad}");
                    return v;
                }
                catch { /* и копия негодна */ }
            }
            Note($"{title}: файл повреждён и не прочитан, использованы значения по умолчанию. Повреждённый файл сохранён: {bad}");
            return null;
        }
    }

    /// <summary>Файл может быть занят на мгновение (антивирус, синхронизация): пару раз пробуем снова, прежде чем считать его повреждённым.</summary>
    static string ReadWithRetry(string path)
    {
        for (int i = 0; ; i++)
        {
            try { return File.ReadAllText(path); }
            catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && i < 6) { Thread.Sleep(60 * (i + 1)); }
        }
    }

    public static T? LoadJson<T>(string path, string title) where T : class =>
        Load(path, t => JsonSerializer.Deserialize<T>(t, JsonDefaults.Options), title);
}
