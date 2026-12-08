using System.Globalization;

namespace ShotDesk.Core;

public static class TimeRules
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static DateTime MondayOf(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    /// <summary>
    /// Папка недели «12.10_18.10» по дате МСК (понедельник–воскресенье). Неделя переключается сама
    /// в понедельник 00:00; forcedMonday (кнопка «Новая неделя») переключает раньше.
    /// </summary>
    public static string WeekFolder(DateTime msk, DateTime? forcedMonday = null)
    {
        var monday = MondayOf(msk);
        if (forcedMonday is { } f && f.Date > monday) monday = f.Date;
        var sunday = monday.AddDays(6);
        return $"{monday.ToString("dd.MM", Inv)}_{sunday.ToString("dd.MM", Inv)}";
    }

    /// <summary>
    /// Час, с которого в этот день начинается ночь: обычно 22:00, в субботу 21:00, в воскресенье 20:00 (настраивается).
    /// </summary>
    public static int NightStartHour(DateTime msk, Settings s) => msk.DayOfWeek switch
    {
        DayOfWeek.Saturday => s.SaturdayNightStartHour,
        DayOfWeek.Sunday => s.SundayNightStartHour,
        _ => s.NightShiftStartHour,
    };

    /// <summary>День с 8:00 до начала ночи (22:00; в субботу 21:00; в воскресенье 20:00), ночь — до 8:00 следующего дня.</summary>
    public static Shift ShiftOf(DateTime msk, Settings s) =>
        msk.Hour >= s.DayShiftStartHour && msk.Hour < NightStartHour(msk, s) ? Shift.Day : Shift.Night;

    /// <summary>Смена с учётом отдела и действия: у PM ПМП считается дневным уже с 8:00 (у остальных отделов день с общей границы, 12:00).</summary>
    public static Shift ShiftOf(DateTime msk, Settings s, int rank, ActionKind? act)
    {
        if (act == ActionKind.Pmp && s.Department == Department.PM
            && msk.Hour >= Math.Min(s.SeniorPmpDayStartHour, s.DayShiftStartHour) && msk.Hour < NightStartHour(msk, s)) return Shift.Day;
        return ShiftOf(msk, s);
    }

    public static string BriefingFolderName(DateTime start, Settings s) =>
        $"{s.BriefingLabel}_{start.ToString("dd.MM", Inv)}_{start.ToString("HH-mm", Inv)}";

    public static string HadFolderName(HadKind kind, DateTime start, Settings s) =>
        $"{s.HadLabelOf(kind)}_{start.ToString("dd.MM", Inv)}_{start.ToString("HH-mm", Inv)}";

    public static string DutyFolderName(DateTime start, Settings s) =>
        $"{s.DutyLabel}_{start.ToString("dd.MM", Inv)}_{start.ToString("HH-mm", Inv)}";
}
