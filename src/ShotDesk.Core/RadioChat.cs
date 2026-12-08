using System.Text;
using System.Text.RegularExpressions;

namespace ShotDesk.Core;

public enum RadioReplyKind { None, InCharacter, OutOfCharacter }

/// <summary>Последнее сообщение сотрудника во фракционном чате: ничего не найдено, обычная реплика или реплика в скобках (OOC).</summary>
public sealed record RadioReply(RadioReplyKind Kind, string Text = "");

/// <summary>
/// Поиск ответа сотрудника в чате по строкам OCR. Строка чата: «[14:31:26] [Фракция] [PM] Фельдшер Liron Vale #100002: текст».
/// Длинная строка переносится на следующую визуальную строку, поэтому сообщения склеиваются по метке времени.
/// Ответ засчитывается, только если в тексте нет скобок: в скобках пишут вне роли ((OOC)), а рация — это ролевая игра.
/// </summary>
public static class RadioChat
{
    static readonly Regex Stamp = new(@"^\s*\[?\s*\d{1,2}\s*[:.]\s*\d{2}\s*[:.]\s*\d{2}");
    static readonly Regex Author = new(@"^(?<head>.*?)#\s*\d{3,}\s*[:;]\s*(?<text>.*)$", RegexOptions.Singleline);

    /// <summary>Склеивает строки OCR в сообщения чата сверху вниз. Одна строка, прочитанная в двух масштабах, берётся один раз.</summary>
    public static List<string> Messages(IReadOnlyList<TextLine> lines)
    {
        var rows = new List<TextLine>();
        foreach (var l in lines.OrderBy(x => x.Y))
        {
            if (string.IsNullOrWhiteSpace(l.Text)) continue;
            if (rows.Count > 0 && Math.Abs(rows[^1].Y - l.Y) < 10)
            {
                if (l.Text.Length > rows[^1].Text.Length) rows[^1] = l;
                continue;
            }
            rows.Add(l);
        }
        var result = new List<string>();
        foreach (var r in rows)
        {
            if (Stamp.IsMatch(r.Text)) result.Add(r.Text.Trim());
            else if (result.Count > 0) result[^1] += " " + r.Text.Trim();
        }
        return result;
    }

    /// <summary>Последнее сообщение сотрудника с этим именем. Имя ищется в заголовке сообщения (до «#id:»), а не в тексте: вызов «Имя, на связь» не считается ответом.</summary>
    public static RadioReply Latest(IReadOnlyList<TextLine> lines, string personName)
    {
        var want = Tokens(personName);
        if (want.Count == 0) return new(RadioReplyKind.None);
        RadioReply found = new(RadioReplyKind.None);
        foreach (var msg in Messages(lines))
        {
            var m = Author.Match(msg);
            if (!m.Success) continue;
            var head = Tokens(m.Groups["head"].Value);
            if (!want.All(w => head.Any(h => Same(w, h)))) continue;
            var text = m.Groups["text"].Value.Trim();
            if (text.Length == 0) continue;
            found = new(IsOutOfCharacter(text) ? RadioReplyKind.OutOfCharacter : RadioReplyKind.InCharacter, text);
        }
        return found;
    }

    /// <summary>
    /// Кто из сотрудников события фигурирует в самом свежем сообщении чата: автор («Имя #id: …») или тот, к кому обращаются в начале текста
    /// («Имя, на связь»). По этому имени кадр ложится в папку сотрудника. null — никто из списка не найден.
    /// </summary>
    public static string? LatestPerson(IReadOnlyList<TextLine> lines, IReadOnlyList<string> names)
    {
        string? found = null;
        foreach (var msg in Messages(lines))
        {
            var m = Author.Match(msg);
            if (!m.Success) continue;
            var head = Tokens(m.Groups["head"].Value);
            var text = Tokens(m.Groups["text"].Value);
            foreach (var name in names)
            {
                var want = Tokens(name);
                if (want.Count == 0) continue;
                bool author = want.All(w => head.Any(h => Same(w, h)));
                bool addressed = text.Count >= want.Count && want.Select((w, i) => Same(w, text[i])).All(x => x);
                if (author || addressed) found = name;
            }
        }
        return found;
    }

    /// <summary>Реплика вне роли: в тексте есть круглые или фигурные скобки.</summary>
    public static bool IsOutOfCharacter(string text) => text.IndexOfAny(new[] { '(', ')', '{', '}' }) >= 0;

    static List<string> Tokens(string s) =>
        Regex.Split(Fold(s), @"[^\p{L}\p{N}]+").Where(t => t.Length > 0).ToList();

    // Windows OCR читает латинские имена русским движком: похожие кириллические буквы заменяем латинскими, I/l/1/| сводим к одной.
    static string Fold(string s)
    {
        var sb = new StringBuilder();
        foreach (var c0 in s.ToLowerInvariant())
        {
            sb.Append(c0 switch
            {
                'а' => 'a', 'е' => 'e', 'ё' => 'e', 'о' => 'o', 'р' => 'p', 'с' => 'c', 'у' => 'y', 'х' => 'x',
                'к' => 'k', 'м' => 'm', 'т' => 't', 'в' => 'b', 'н' => 'h', 'і' => 'i',
                'l' or '1' or '|' => 'i',
                '0' => 'o',
                _ => c0,
            });
        }
        return sb.ToString();
    }

    /// <summary>Слова совпадают; для длинных слов допускается одна ошибка распознавания.</summary>
    static bool Same(string a, string b)
    {
        if (a == b) return true;
        if (a.Length < 4 || b.Length < 4 || Math.Abs(a.Length - b.Length) > 1) return false;
        return Distance(a, b) <= 1;
    }

    static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }
}
