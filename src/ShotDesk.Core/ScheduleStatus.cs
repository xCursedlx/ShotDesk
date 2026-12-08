using System.Globalization;

namespace ShotDesk.Core;

/// <summary>Тексты строки состояния: брифинг и дежурство.</summary>
public static class ScheduleStatus
{
    public static string FormatSpan(TimeSpan span)
    {
        int total = Math.Max(0, (int)Math.Ceiling(span.TotalMinutes));
        return total < 60 ? $"{total} мин" : $"{total / 60} ч {total % 60:00} мин";
    }

    static string When(DateTime start, DateTime now) =>
        start.Date == now.Date ? $"{start:HH:mm}" : $"{start.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture)}";

    public static string Briefing(ScheduleStore store, DateTime now)
    {
        var active = store.ActiveBriefings(now).FirstOrDefault();
        if (active != null) return $"Брифинг {active.StartMsk:HH:mm}: идёт, ещё {FormatSpan(active.EndMsk - now)}";
        var next = store.Data.Briefings.Where(b => b.StartMsk > now).OrderBy(b => b.StartMsk).FirstOrDefault();
        return next == null ? "Брифинг: нет" : $"Брифинг {When(next.StartMsk, now)}, ещё {FormatSpan(next.StartMsk - now)}";
    }

    public static string Duty(ScheduleStore store, Settings s, DateTime now)
    {
        var duty = store.ActiveDuty(now);
        if (duty != null)
        {
            if (duty.IsPausedAt(now)) return "Дежурство: пауза";
            var p = DutyScheduler.Build(duty, now, DutyScheduler.ShotTimes(s.RootFolder, s, duty));
            return p.Next == null
                ? $"Дежурство: принято {p.Accepted} из {p.Total}, слоты закончились"
                : $"Дежурство: следующий в {p.Next.Time:HH:mm} (принято {p.Accepted} из {p.Total})";
        }
        var next = store.Data.Duties.Where(d => d.StartMsk > now).OrderBy(d => d.StartMsk).FirstOrDefault();
        return next == null ? "Дежурство: нет" : $"Дежурство {When(next.StartMsk, now)}, ещё {FormatSpan(next.StartMsk - now)}";
    }
}
