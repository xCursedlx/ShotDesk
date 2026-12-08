using System.Text.Json;

namespace ShotDesk.Core;

public enum CloudPresence { Unknown, Present, Missing }

public sealed class CloudRegistryEntry
{
    /// <summary>Папка в облаке («/EMS/Прогулы 02.12 12:28»): по ней запись находится заново.</summary>
    public string Top { get; set; } = "";
    public DateTime UploadedAtUtc { get; set; }
    public int Files { get; set; }
    public long Bytes { get; set; }
    public string Url { get; set; } = "";
    public CloudPresence Presence { get; set; }
    public DateTime CheckedAtUtc { get; set; }
    public string Title => Top.Substring(Top.LastIndexOf('/') + 1);
}

/// <summary>
/// Реестр выложенного в облако. Это память программы, а не источник правды: правда в облаке.
/// Папку могли удалить на самом Диске, поэтому у каждой записи есть отметка «есть в облаке / удалена», она обновляется проверкой.
/// </summary>
public sealed class CloudRegistry
{
    readonly string _path;
    readonly object _gate = new();
    List<CloudRegistryEntry> _items = new();

    public CloudRegistry(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(_path))
                _items = JsonSerializer.Deserialize<List<CloudRegistryEntry>>(File.ReadAllText(_path), JsonDefaults.Options) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { AppLog.Write("Реестр облака не прочитан, начат заново: " + ex.Message); _items = new(); }
    }

    static CloudRegistryEntry Copy(CloudRegistryEntry e) => new()
    { Top = e.Top, UploadedAtUtc = e.UploadedAtUtc, Files = e.Files, Bytes = e.Bytes, Url = e.Url, Presence = e.Presence, CheckedAtUtc = e.CheckedAtUtc };

    /// <summary>Свежие сверху.</summary>
    public IReadOnlyList<CloudRegistryEntry> Snapshot()
    { lock (_gate) return _items.OrderByDescending(i => i.UploadedAtUtc).Select(Copy).ToList(); }

    public CloudRegistryEntry? Find(string top) { lock (_gate) { var e = _items.FirstOrDefault(i => i.Top == top); return e == null ? null : Copy(e); } }

    /// <summary>Папка выложена целиком. Счётчики не уменьшаются: докладка части папки не должна «худить» запись.</summary>
    public void Upsert(string top, int files, long bytes, DateTime nowUtc)
    {
        lock (_gate)
        {
            var e = _items.FirstOrDefault(i => i.Top == top);
            if (e == null) { e = new CloudRegistryEntry { Top = top }; _items.Add(e); }
            e.UploadedAtUtc = nowUtc; e.Files = Math.Max(e.Files, files); e.Bytes = Math.Max(e.Bytes, bytes);
            e.Presence = CloudPresence.Present; e.CheckedAtUtc = nowUtc;
            Save();
        }
    }

    public void SetUrl(string top, string url)
    { lock (_gate) { var e = _items.FirstOrDefault(i => i.Top == top); if (e == null) return; e.Url = url ?? ""; Save(); } }

    public void SetPresence(string top, CloudPresence p, string? url, DateTime nowUtc)
    {
        lock (_gate)
        {
            var e = _items.FirstOrDefault(i => i.Top == top);
            if (e == null) return;
            e.Presence = p; e.CheckedAtUtc = nowUtc;
            if (p == CloudPresence.Present) e.Url = url ?? "";   // ссылку могли отозвать на самом Диске
            if (p == CloudPresence.Missing) e.Url = "";
            Save();
        }
    }

    public void Remove(string top) { lock (_gate) { _items.RemoveAll(i => i.Top == top); Save(); } }
    public int RemoveMissing() { lock (_gate) { var n = _items.RemoveAll(i => i.Presence == CloudPresence.Missing); if (n > 0) Save(); return n; } }

    void Save()
    {
        try { SafeFile.WriteAllText(_path, JsonSerializer.Serialize(_items, JsonDefaults.Options)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("Реестр облака не сохранён: " + ex.Message); }
    }
}
