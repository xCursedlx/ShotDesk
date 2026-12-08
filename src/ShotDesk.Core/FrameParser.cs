using System.Text.RegularExpressions;

namespace ShotDesk.Core;

/// <summary>Превращает строки OCR трёх зон в FrameAnalysis. Не зависит от движка распознавания.</summary>
public static class FrameParser
{
    static readonly Regex Counter = new(@"(\d{2}):(\d{2}):(\d{2})\s*[сc]\s*нач", RegexOptions.IgnoreCase);
    static readonly Regex LoneTime = new(@"^\s*(\d{2}):(\d{2}):(\d{2})\b");
    static readonly Regex RecDate = new(@"\d{4}\s*[-–—.]\s*\d{2}\s*[-–—.]\s*\d{2}");
    static readonly Regex Head = new(@"b[o0]dy|бод[уыь]", RegexOptions.IgnoreCase);
    static readonly Regex HashId = new(@"#\s*\d{4,}");
    static readonly Regex RecFrom = new(@"rec\s*from", RegexOptions.IgnoreCase);
    static readonly Regex Unlock = new(@"разблок|нажмите на экран", RegexOptions.IgnoreCase);
    /// <summary>Время «17:13». Windows OCR часто читает двоеточие крупных цифр как «0», «.», «;» или «°»: «17013», «17.13».</summary>
    static readonly Regex Clock = new(@"\b([01]?\d|2[0-3])\s*[:;.,•·°0OоО]\s*[0-5]\d\b");
    /// <summary>Дата экрана блокировки: «Среда, 11 ноября». Читается надёжнее мелкой надписи «Для разблокировки…».</summary>
    // Дата без дня недели («20 ноября»): OCR на ярких обоях часто теряет слово «Пятница», а надпись разблокировки не читает вовсе.
    static readonly Regex BareDate = new(@"(?<!\d)\d{1,2}\s+(январ|феврал|март|апрел|ма[яй]|июн|июл|август|сентябр|октябр|ноябр|декабр)", RegexOptions.IgnoreCase);
    static readonly Regex LockDate = new(@"(понедельник|вторник|среда|четверг|пятница|суббота|воскресенье)\W{0,3}\d{1,2}\s+(январ|феврал|март|апрел|ма[яй]|июн|июл|август|сентябр|октябр|ноябр|декабр)", RegexOptions.IgnoreCase);

    /// <summary>
    /// Где по вертикали заголовок плашки бодикамеры («bodycam #id»): красный индикатор записи горит на этой же строке.
    /// Плашка стоит над миникартой, и её высота зависит от размера карты, поэтому искать индикатор в фиксированном месте нельзя.
    /// Y — в пикселях кадра; lineStep — расстояние между строками плашки. Если заголовок не прочитан, берём «Rec from» (на строку ниже)
    /// или счётчик (на две строки ниже). null — плашка не найдена.
    /// </summary>
    public static double? BodycamTitleY(IReadOnlyList<TextLine> lines, double lineStep)
    {
        static double? Median(List<double> v)
        {
            if (v.Count == 0) return null;
            v.Sort();
            return v[v.Count / 2];
        }
        var title = Median(lines.Where(l => Head.IsMatch(l.Text) && HashId.IsMatch(l.Text)).Select(l => l.Y).ToList());
        if (title != null) return title;
        var rec = Median(lines.Where(l => RecFrom.IsMatch(l.Text)).Select(l => l.Y).ToList());
        if (rec != null) return rec - lineStep;
        var counter = Median(lines.Where(l => Counter.IsMatch(l.Text)).Select(l => l.Y).ToList());
        return counter == null ? null : counter - 2 * lineStep;
    }

    public static FrameAnalysis Parse(
        IReadOnlyList<TextLine> plateLines, IReadOnlyList<TextLine> cameraLines, IReadOnlyList<TextLine> phoneLines)
    {
        // Плашки сверху вниз; одна и та же строка, прочитанная в двух масштабах, считается один раз.
        var plates = new List<string>();
        TextLine? prev = null;
        foreach (var l in plateLines.OrderBy(l => l.Y))
        {
            if (prev != null && prev.Text == l.Text && Math.Abs(prev.Y - l.Y) < 10) continue;
            plates.Add(l.Text);
            prev = l;
        }

        // Бодикамера: счётчик «чч:мм:сс с начала записи» голосованием по всем прочтениям.
        var votes = new Dictionary<int, int>();
        void Vote(Match m, int weight)
        {
            int s = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value);
            votes[s] = votes.GetValueOrDefault(s) + weight;
        }
        foreach (var l in cameraLines)
        {
            var m = Counter.Match(l.Text);
            if (m.Success) Vote(m, 2);
        }
        if (votes.Count == 0)
            foreach (var l in cameraLines)
            {
                var m = LoneTime.Match(l.Text);
                if (m.Success && !RecDate.IsMatch(l.Text)) Vote(m, 1);
            }
        int? counter = votes.Count == 0 ? null : votes.OrderByDescending(v => v.Value).First().Key;

        // Плашка бодикамеры: заголовок «bodycam #id» (Windows OCR иногда читает «Бодусат»), «Rec from» или счётчик.
        bool hasBodycam = counter != null
            || cameraLines.Any(l => RecFrom.IsMatch(l.Text) || (Head.IsMatch(l.Text) && HashId.IsMatch(l.Text)));

        // Телефон: экран блокировки с временем.
        var phoneText = string.Join(" ", phoneLines.Select(l => l.Text));
        bool unlock = Unlock.IsMatch(phoneText), date = LockDate.IsMatch(phoneText);
        // Экран блокировки: время и (дата или надпись разблокировки); дата вместе с надписью достаточны и без времени.
        bool phone = (Clock.IsMatch(phoneText) && (unlock || date || BareDate.IsMatch(phoneText))) || (unlock && date);

        return new FrameAnalysis(plates, hasBodycam, phone, counter);
    }
}
