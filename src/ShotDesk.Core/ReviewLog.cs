using System.Text.Json;

namespace ShotDesk.Core;

/// <summary>Почему кадр попал в «На проверку»: имя файла -> причина. Хранится рядом с настройками.</summary>
public sealed class ReviewLog
{
    const int Capacity = 500;
    sealed class Data { public List<KeyValuePair<string, string>> Items { get; set; } = new(); }

    readonly string? _path;
    readonly List<KeyValuePair<string, string>> _items = new();

    public ReviewLog(string? path = null)
    {
        _path = path;
        if (path != null && File.Exists(path))
        {
            _items = DataRecovery.LoadJson<Data>(path, "Причины проверки (review.json)")?.Items ?? new();
        }
    }

    public string? Get(string fileName) =>
        _items.Where(i => i.Key == fileName).Select(i => i.Value).LastOrDefault();

    public void Set(string fileName, string reason)
    {
        _items.RemoveAll(i => i.Key == fileName);
        _items.Add(new(fileName, reason));
        if (_items.Count > Capacity) _items.RemoveRange(0, _items.Count - Capacity);
        Save();
    }

    public void Remove(string fileName)
    {
        if (_items.RemoveAll(i => i.Key == fileName) > 0) Save();
    }

    void Save()
    {
        if (_path == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            SafeFile.WriteAllText(_path, JsonSerializer.Serialize(new Data { Items = _items }, JsonDefaults.Options));
        }
        catch { /* не критично */ }
    }
}
