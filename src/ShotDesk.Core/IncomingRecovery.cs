namespace ShotDesk.Core;

/// <summary>
/// Кадры, оставшиеся в «В обработке» после сбоя или закрытия программы посреди раскладки,
/// и недописанные временные файлы.
/// </summary>
public static class IncomingRecovery
{
    /// <summary>Удаляет недописанные «.tmp» и возвращает кадры, ожидающие разбора (старые сверху).</summary>
    public static IReadOnlyList<string> Scan(string root, Settings s)
    {
        var dir = Path.Combine(root, s.IncomingFolder);
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        foreach (var t in Directory.EnumerateFiles(dir, "*.tmp"))
            try { File.Delete(t); } catch { /* занят — удалится в следующий раз */ }
        return Directory.EnumerateFiles(dir, "*.png").OrderBy(f => f, StringComparer.Ordinal).ToList();
    }
}
