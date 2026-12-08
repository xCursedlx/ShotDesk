namespace ShotDesk.Core;

/// <summary>Определяет действие по тексту плашки. Допускает ошибки OCR (расстояние Левенштейна).</summary>
public sealed class PlateClassifier
{
    readonly Settings _s;
    public PlateClassifier(Settings s) => _s = s;

    public ActionKind? Classify(string plate)
    {
        var t = Normalize(plate);
        if (t.Length == 0) return null;
        foreach (var ign in _s.IgnoredPlates)
            if (Contains(t, Normalize(ign))) return null;
        foreach (var r in _s.PlateRules)
            if (_s.IsActionShown(r.Action) && Contains(t, Normalize(r.Text))) return r.Action;
        return null;
    }

    /// <summary>
    /// Плашки идут сверху вниз; засчитывается нижняя плашка действия. Длинное уведомление игра переносит на вторую строку
    /// («…мед. справку о псих.» / «здоровье. Заработано $2500»), а распознавание отдаёт строки по отдельности, поэтому
    /// каждую плашку проверяем ещё и вместе с предыдущей строкой.
    /// </summary>
    public ActionKind? PickBottom(IReadOnlyList<string> plates)
    {
        for (int i = plates.Count - 1; i >= 0; i--)
        {
            var a = Classify(plates[i]);
            if (a == null && i > 0) a = Classify(plates[i - 1] + " " + plates[i]);
            if (a != null) return a;
        }
        return null;
    }

    public static string Normalize(string s)
    {
        var chars = s.ToLowerInvariant().Replace('ё', 'е').Select(c => char.IsLetterOrDigit(c) ? c : ' ');
        return string.Join(' ', new string(chars.ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    bool Contains(string text, string needle)
    {
        if (needle.Length == 0) return false;
        if (text.Contains(needle, StringComparison.Ordinal)) return true;
        int allowed = Math.Min(_s.FuzzyMaxDistance, needle.Length / 6);
        if (allowed == 0 || text.Length < needle.Length - allowed) return false;
        for (int start = 0; start < text.Length; start++)
            for (int len = needle.Length - allowed; len <= needle.Length + allowed; len++)
                if (start + len <= text.Length &&
                    Levenshtein(text.AsSpan(start, len), needle) <= allowed)
                    return true;   // окна разной длины: пропущенный пробел или лишний символ
        return false;
    }

    static int Levenshtein(ReadOnlySpan<char> a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
