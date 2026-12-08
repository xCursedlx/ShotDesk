using Microsoft.Win32;

namespace ShotDesk.Platform;

/// <summary>Автозапуск при входе в Windows: ключ Run текущего пользователя, права администратора не нужны.</summary>
public static class AutoStart
{
    const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "ShotDesk";

    public static string CommandFor(string exePath) => $"\"{exePath}\" --tray";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(ValueName) is string;
    }

    /// <summary>Путь к программе из команды автозапуска или null.</summary>
    public static string? PathOf(string command)
    {
        var c = command.Trim();
        if (c.StartsWith('"')) { var end = c.IndexOf('"', 1); return end > 1 ? c[1..end] : null; }
        var sp = c.IndexOf(' ');
        return sp > 0 ? c[..sp] : c;
    }

    /// <summary>
    /// Если автозапуск включён, но указывает на несуществующий файл (программу переустановили в другую папку),
    /// переписывает команду на текущий путь. Рабочий путь не трогает. Возвращает true, если исправил.
    /// </summary>
    public static bool RepairIfStale(string exePath)
    {
        if (ShotDesk.Core.DevBuild.IsDevPath(exePath)) return false;   // копия из папки сборки автозапуск не трогает
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
        if (key?.GetValue(ValueName) is not string cmd) return false;
        var path = PathOf(cmd);
        if (path != null && File.Exists(path)) return false;
        key.SetValue(ValueName, CommandFor(exePath));
        return true;
    }

    public static void Set(bool enabled, string exePath)
    {
        // Копия из папки сборки (dotnet run) не прописывает себя в автозапуск: иначе вместе с Windows стартовала бы она, а не установленная программа.
        if (enabled && ShotDesk.Core.DevBuild.IsDevPath(exePath)) return;
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (enabled) key.SetValue(ValueName, CommandFor(exePath));
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
