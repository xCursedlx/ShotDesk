namespace ShotDesk.Core;

/// <summary>Запущена ли программа из папки сборки (dotnet run), а не установленной: такая копия не должна трогать автозапуск Windows.</summary>
public static class DevBuild
{
    public static bool IsDevPath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var parts = exePath.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 1 < parts.Length; i++)
        {
            if (parts[i].Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                (parts[i + 1].Equals("Debug", StringComparison.OrdinalIgnoreCase) || parts[i + 1].Equals("Release", StringComparison.OrdinalIgnoreCase)))
                return true;
            if (parts[i].Equals("obj", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
