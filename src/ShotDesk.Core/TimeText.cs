using System.Globalization;

namespace ShotDesk.Core;

/// <summary>Подписи промежутков времени. Если конец в другой день, дата конца пишется (рация идёт до 72 часов).</summary>
public static class TimeText
{
    public static string Range(DateTime start, DateTime end)
    {
        var ci = CultureInfo.InvariantCulture;
        return end.Date == start.Date
            ? $"{start.ToString("dd.MM HH:mm", ci)}–{end.ToString("HH:mm", ci)}"
            : $"{start.ToString("dd.MM HH:mm", ci)} – {end.ToString("dd.MM HH:mm", ci)}";
    }
}
