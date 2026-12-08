namespace ShotDesk.Core;

/// <summary>Плановая проверка гос. структуры PSED: день недели, структура, время по МСК.</summary>
public sealed record PsedSlot(DayOfWeek Day, string Org, int Hour, int Minute = 0)
{
    public TimeSpan Time => new(Hour, Minute, 0);
    public DateTime At(DateTime monday) => monday.Date.AddDays(((int)Day + 6) % 7) + Time;
}

/// <summary>Отметка о проверке конкретной даты: был ли сотрудник и ссылка на отчёт (необязательна).</summary>
public sealed class PsedCheck
{
    public DateTime Date { get; set; }
    public string Org { get; set; } = "";
    public bool Attended { get; set; }
    public string Link { get; set; } = "";
}

public static class PsedChecks
{
    /// <summary>Недельное расписание проверок (МСК).</summary>
    public static readonly PsedSlot[] Week =
    {
        new(DayOfWeek.Monday, "WN", 19),
        new(DayOfWeek.Tuesday, "GOV", 19),
        new(DayOfWeek.Wednesday, "LSPD", 19),
        new(DayOfWeek.Thursday, "EMS", 19),
        new(DayOfWeek.Friday, "FIB", 19),
        new(DayOfWeek.Saturday, "LSCSD", 19),
        new(DayOfWeek.Sunday, "SANG", 15),
    };

    public const int Need = 3;
    /// <summary>За сколько минут напоминать.</summary>
    public static readonly int[] RemindBefore = { 30, 5 };

    /// <summary>Баллы и норма берут это число: сколько проверок недели отмечено «был».</summary>
    public static int AttendedCount(IEnumerable<PsedCheck> checks, string week) =>
        checks.Count(c => c.Attended && TimeRules.WeekFolder(c.Date) == week);

    /// <summary>Какие напоминания пора показать сейчас: (ключ, слот, за сколько минут). Уже отмеченные проверки не напоминают.</summary>
    public static IEnumerable<(string Key, PsedSlot Slot, DateTime At, int Minutes)> Due(DateTime nowMsk, IEnumerable<PsedCheck> checks)
    {
        var monday = TimeRules.MondayOf(nowMsk);
        foreach (var slot in Week)
        {
            var at = slot.At(monday);
            if (checks.Any(c => c.Attended && c.Date.Date == at.Date)) continue;
            // самое близкое окно: если оба наступили, показывается только то, что ближе к началу
            int? pick = null;
            foreach (var m in RemindBefore.OrderBy(x => x))
                if (nowMsk >= at.AddMinutes(-m) && nowMsk < at) { pick = m; break; }
            if (pick is { } p) yield return ($"psed:{at:yyyyMMdd}:{p}", slot, at, p);
        }
    }
}

/// <summary>Напоминания о проверках гос. структур: каждое показывается один раз и только пока игра запущена.</summary>
public sealed class PsedCheckReminderEngine
{
    readonly HashSet<string> _shown = new();

    public IReadOnlyList<Reminder> Update(DateTime nowMsk, IEnumerable<PsedCheck> checks, bool gameRunning)
    {
        if (!gameRunning) return Array.Empty<Reminder>();   // не отмечаем показанным: покажется, когда игра запустится внутри окна
        var list = new List<Reminder>();
        foreach (var d in PsedChecks.Due(nowMsk, checks))
            if (_shown.Add(d.Key)) list.Add(Reminders.PsedCheckSoon(d.Slot, d.At, d.Minutes));
        return list;
    }
}
