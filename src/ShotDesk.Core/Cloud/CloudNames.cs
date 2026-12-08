using System.Text.Json;

namespace ShotDesk.Core;

/// <summary>
/// Закреплённые имена папок событий в облаке: «Прогулы_02.12_12-28» → «Прогулы 02.12 12:28-12:51».
/// Имя считается один раз при первой выкладке и дальше не меняется, даже если в событие добавят кадры:
/// иначе следующая выкладка создала бы вторую папку рядом.
/// </summary>
public sealed class CloudNames
{
    readonly string? _path;
    readonly object _gate = new();
    Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);

    public CloudNames(string? path = null)
    {
        _path = path;
        if (path == null) return;
        try
        {
            if (File.Exists(path))
                _map = new Dictionary<string, string>(
                    JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), JsonDefaults.Options) ?? new(),
                    StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { AppLog.Write("Закреплённые имена облака не прочитаны, начаты заново: " + ex.Message); }
    }

    public string? Get(string key) { lock (_gate) return _map.TryGetValue(key, out var v) ? v : null; }

    public void Set(string key, string name)
    {
        lock (_gate)
        {
            _map[key] = name;
            if (_path == null) return;
            try { SafeFile.WriteAllText(_path, JsonSerializer.Serialize(_map, JsonDefaults.Options)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("Закреплённые имена облака не сохранены: " + ex.Message); }
        }
    }
}
