using System.Security.Cryptography;

namespace ShotDesk.Core;

public static class DuplicateFinder
{
    /// <summary>Группы файлов с одинаковым содержимым. Копии в дежурствах и брифингах не считаются дубликатами.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Find(string root, Settings s, bool ignoreDutyAndBriefings = true)
    {
        if (!Directory.Exists(root)) return Array.Empty<IReadOnlyList<string>>();
        var files = Directory.EnumerateFiles(root, "*.png", SearchOption.AllDirectories)
            .Where(f => !ignoreDutyAndBriefings || !IsCopyFolder(root, f, s))
            .ToList();

        var result = new List<IReadOnlyList<string>>();
        foreach (var sameSize in files.GroupBy(f => new FileInfo(f).Length).Where(g => g.Count() > 1))
            foreach (var sameHash in sameSize.GroupBy(Hash).Where(g => g.Count() > 1))
                result.Add(sameHash.OrderBy(f => f, StringComparer.Ordinal).ToList());
        return result;
    }

    public static string Hash(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    static bool IsCopyFolder(string root, string file, Settings s)
    {
        var seg = Path.GetRelativePath(root, file).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
        return seg.Length > 1 && (seg[1] == s.DutyFolder || s.IsBriefingFolder(seg[1]) || s.IsHadFolder(seg[1]));
    }
}
