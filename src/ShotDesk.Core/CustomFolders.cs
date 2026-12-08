namespace ShotDesk.Core;

/// <summary>Свои папки в корне (например, «Документы»): имена, проверка, список.</summary>
public static class CustomFolders
{
    /// <summary>Текст ошибки или null, если имя подходит. existing — уже имеющиеся своих папок.</summary>
    public static string? Validate(string? name, Settings s, IEnumerable<string>? existing = null)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) return "Введите название папки.";
        if (n.Length > 60) return "Название слишком длинное (до 60 знаков).";
        if (n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "В названии есть недопустимые символы: \\ / : * ? \" < > |";
        if (n.StartsWith('_') || n.StartsWith('.')) return "Название не должно начинаться с «_» или точки.";
        if (n.EndsWith('.') || n.EndsWith(' ')) return "Название не должно заканчиваться точкой или пробелом.";
        if (IsReserved(n)) return "Это имя зарезервировано Windows.";
        if (LibraryScanner.IsWeekFolder(n)) return "Такое имя похоже на папку недели.";
        if (string.Equals(n, s.IncomingFolder, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(n, s.ReviewFolder, StringComparison.OrdinalIgnoreCase)) return "Это имя занято служебной папкой.";
        if (existing != null && existing.Any(e => string.Equals(e, n, StringComparison.OrdinalIgnoreCase))) return "Такая папка уже есть.";
        return null;
    }

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Имена устройств Windows (con, nul, com1…), в том числе с расширением («con.txt»).</summary>
    public static bool IsReserved(string name)
    {
        var stem = name.Split('.')[0].Trim();
        return Reserved.Contains(stem);
    }

    /// <summary>Свои папки: всё в корне, что не неделя, не служебная и не начинается с «_».</summary>
    public static IReadOnlyList<string> List(string root, Settings s)
    {
        if (!Directory.Exists(root)) return Array.Empty<string>();
        return Directory.EnumerateDirectories(root)
            .Select(d => Path.GetFileName(d)!)
            .Where(n => !n.StartsWith('_') && !LibraryScanner.IsWeekFolder(n) && n != s.IncomingFolder)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}
