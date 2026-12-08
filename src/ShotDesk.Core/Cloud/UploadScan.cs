using System.Text.Json;

namespace ShotDesk.Core;

/// <summary>Папка для окна выкладки: свои кадры и вложенные папки (только те, где есть кадры).</summary>
public sealed class ScanNode
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public List<(string Path, long Size)> Files { get; } = new();
    public List<ScanNode> Children { get; } = new();
    public int TotalFiles => Files.Count + Children.Sum(c => c.TotalFiles);
    public long TotalBytes => Files.Sum(f => f.Size) + Children.Sum(c => c.TotalBytes);
}

public static class UploadScan
{
    /// <summary>Дерево папок с кадрами. Пустые папки (без кадров на любой глубине) в дерево не попадают.</summary>
    public static ScanNode Scan(string dir)
    {
        var node = new ScanNode { Name = System.IO.Path.GetFileName(dir.TrimEnd('\\', '/')), Path = dir };
        if (!Directory.Exists(dir)) return node;
        foreach (var f in Directory.EnumerateFiles(dir).Where(f => CloudSync.Ext.Contains(System.IO.Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            long size = 0; try { size = new FileInfo(f).Length; } catch { }
            node.Files.Add((f, size));
        }
        foreach (var d in Directory.EnumerateDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var c = Scan(d);
            if (c.TotalFiles > 0) node.Children.Add(c);
        }
        return node;
    }
}

/// <summary>Запоминает папки, которые сняли галочкой в окне выкладки, по пути от выкладываемой папки («Ранг_10/Вакцины/Город»): в другой неделе папка по тому же пути снова будет без галочки, а одноимённые папки в других местах не задеваются.</summary>
public sealed class CloudSelectionMemory
{
    readonly string? _path;
    readonly HashSet<string> _off = new(StringComparer.OrdinalIgnoreCase);
    readonly object _gate = new();

    public CloudSelectionMemory(string? path = null)
    {
        _path = path;
        try { if (path != null && File.Exists(path) && JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) is { } l) foreach (var n in l) _off.Add(n); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { AppLog.Write("Запомненный выбор папок облака не прочитан, начат заново: " + ex.Message); }
    }

    public bool IsOff(string folderPath) { lock (_gate) return _off.Contains(folderPath); }

    /// <summary>Запоминает выбор: папку сняли (false) или оставили (true).</summary>
    public void Remember(string folderPath, bool on)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        lock (_gate)
        {
            if (!(on ? _off.Remove(folderPath) : _off.Add(folderPath))) return;
            if (_path == null) return;
            try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!); File.WriteAllText(_path, JsonSerializer.Serialize(_off.OrderBy(n => n).ToList())); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("Выбор папок облака не сохранён: " + ex.Message); }
        }
    }
}
