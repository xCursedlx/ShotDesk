namespace ShotDesk.Core;

/// <summary>Надёжная запись: временный файл + переименование; физические копии, без ссылок.</summary>
public sealed class FileStore
{
    readonly string _root;
    readonly string _incoming;

    public FileStore(string root, string incomingFolder)
    {
        _root = root;
        _incoming = incomingFolder;
    }

    /// <summary>Сразу сохраняет сырой кадр, чтобы он не пропал, если распознавание зависнет или упадёт.</summary>
    public string SaveIncoming(byte[] png, DateTime takenMsk)
    {
        var dir = Path.Combine(_root, _incoming);
        Directory.CreateDirectory(dir);
        var name = takenMsk.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture) + ".png";
        return WriteAtomic(Unique(Path.Combine(dir, name)), png);
    }

    public IReadOnlyList<string> Save(PlacementResult plan, byte[] png)
    {
        // Первая папка — основная: без неё кадр не считается разложенным, ошибка уходит вызывающему
        // (кадр остаётся в «В обработке»). Остальные — копии (брифинг и т. п.): их сбой не отменяет основного.
        var saved = new List<string>();
        bool first = true;
        foreach (var rel in plan.Directories)
        {
            try
            {
                var dir = Path.Combine(_root, rel);
                Directory.CreateDirectory(dir);
                saved.Add(WriteAtomic(Unique(Path.Combine(dir, plan.FileName)), png));
            }
            catch (Exception ex) when (!first && ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Write($"Копия кадра не записана ({rel}): {ex.Message}");
            }
            first = false;
        }
        return saved;
    }

    static string WriteAtomic(string target, byte[] data)
    {
        var tmp = target + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }
            File.Move(tmp, target);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
        return target;
    }

    static string Unique(string path) => PathUtil.Unique(path);
}

public static class PathUtil
{
    /// <summary>Свободное имя файла: при совпадении добавляется _2, _3 …</summary>
    public static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var p = Path.Combine(dir, $"{name}_{i}{ext}");
            if (!File.Exists(p)) return p;
        }
    }
}
