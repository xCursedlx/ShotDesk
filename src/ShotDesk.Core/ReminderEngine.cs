namespace ShotDesk.Core;

public enum ReminderKind { Duty, Camera, Saved, Warn, Soon, Missed, Summary, CameraOn, BriefingSoon, Info, HadStep, HadCooldown, HadPause, HadRepeat, HadBriefing, HadAbsence, PsedCheck }

/// <summary>Карточка напоминания поверх игры. Key нужен, чтобы погасить её, когда причина исчезла.</summary>
public sealed record Reminder(string Key, ReminderKind Kind, string Title, string Line1, string Line2, bool Sound, TimeSpan? Ttl = null);

public sealed record ReminderUpdate(IReadOnlyList<Reminder> Show, IReadOnlyList<string> Dismiss);

public static class Reminders
{
    public static Reminder CameraOff(int nextCheckMinutes) => new("camera", ReminderKind.Camera,
        "Бодикамера выключена", "Включите её в игре", $"Следующая проверка через {nextCheckMinutes} мин", true);

    public static Reminder Review(string reason, string fileName = "") => new("saved:" + Guid.NewGuid().ToString("N"), ReminderKind.Warn,
        "Отправлено на проверку", reason, fileName, true);

    /// <summary>Карточка «сохранено»: что распознано, куда положено (путь от корневой папки) и имя файла.</summary>
    public static Reminder Saved(string summary, string relativeDir = "", string fileName = "", int extraCopies = 0) =>
        new("saved:" + Guid.NewGuid().ToString("N"), ReminderKind.Saved, summary + " сохранено", relativeDir,
            extraCopies > 0 ? $"{fileName} (+ копий: {extraCopies})" : fileName, true);

    /// <summary>Нейтральная карточка без звука (результат ручной проверки и подобное).</summary>
    public static Reminder Info(string title, string line1 = "", string line2 = "") =>
        new("info:" + Guid.NewGuid().ToString("N"), ReminderKind.Info, title, line1, line2, false, TimeSpan.FromSeconds(6));

    /// <summary>Подсказка работы отдела HAD: у каждого вида своя карточка, свой сигнал и своё время показа (настраиваются).</summary>
    public static Reminder Had(ReminderKind kind, string title, string line1 = "", string line2 = "", int defaultSeconds = 15) =>
        new("had:" + Guid.NewGuid().ToString("N"), kind, title, line1, line2, true, TimeSpan.FromSeconds(defaultSeconds));

    /// <summary>Скоро плановая проверка гос. структуры PSED.</summary>
    public static Reminder PsedCheckSoon(PsedSlot slot, DateTime at, int minutes) => new($"psed:{at:yyyyMMdd}:{minutes}", ReminderKind.PsedCheck,
        $"Проверка {slot.Org} в {at:HH:mm} МСК", minutes <= 5 ? $"Через {minutes} мин: пора выдвигаться" : $"Через {minutes} мин", "Отметить «был» можно в «Проверки гос. структур»", true, TimeSpan.FromSeconds(20));

    public static Reminder CameraOn() => new("cameraon", ReminderKind.CameraOn,
        "Бодикамера включена", "Запись идёт", "", true, TimeSpan.FromSeconds(6));

    public static Reminder DutySoon(Duty d, int minutes) => new($"soon:duty:{d.Name}", ReminderKind.Soon,
        $"Дежурство начнётся в {d.StartMsk:HH:mm}", $"Через {minutes} мин", d.Name, d.Sound, TimeSpan.FromSeconds(20));

    public static Reminder BriefingSoon(Briefing b, int minutes) => new($"soon:briefing:{b.Name}", ReminderKind.BriefingSoon,
        $"Брифинг начнётся в {b.StartMsk:HH:mm}", $"Через {minutes} мин", b.Name, true, TimeSpan.FromSeconds(20));

    public static Reminder SlotMissed(Duty d, DutySlot slot) => new($"missed:{d.Name}:{slot.Time:HHmm}", ReminderKind.Missed,
        $"Слот {slot.Time:HH:mm} пропущен", "Окно закрылось без скриншота", d.Name, d.Sound, TimeSpan.FromSeconds(20));

    public static Reminder DutySummary(Duty d, int accepted, int total) => new($"summary:{d.Name}", ReminderKind.Summary,
        "Дежурство завершено", $"Принято {accepted} из {total} слотов",
        accepted == total ? "Все слоты закрыты" : $"Пропущено: {total - accepted}", d.Sound, TimeSpan.FromSeconds(30));
}

/// <summary>
/// Напоминания дежурства: в целевое время слота и затем каждые N минут, пока не закроется окно допуска.
/// Если скриншот в окне слота есть, напоминание гасится. На паузе напоминаний нет.
/// </summary>
public sealed class DutyReminderEngine
{
    readonly Settings _s;
    readonly Dictionary<string, DateTime> _lastShown = new();

    public DutyReminderEngine(Settings s) => _s = s;

    public ReminderUpdate Update(DateTime now, Duty? duty, DutyProgress? progress)
    {
        var show = new List<Reminder>();
        var dismiss = new List<string>();

        if (duty == null || progress == null || duty.IsPausedAt(now))
        {
            dismiss.AddRange(_lastShown.Keys);
            _lastShown.Clear();
            return new ReminderUpdate(show, dismiss);
        }

        var tol = TimeSpan.FromMinutes(duty.ToleranceMin);
        var repeat = TimeSpan.FromMinutes(_s.ReminderRepeatMinutes);
        foreach (var slot in progress.Slots)
        {
            var key = $"duty:{duty.Name}:{slot.Time:HHmm}";
            bool due = slot.State == SlotState.Future && now >= slot.Time && now <= slot.Time + tol;
            if (due)
            {
                if (!_lastShown.TryGetValue(key, out var last) || now - last >= repeat)
                {
                    show.Add(new Reminder(key, ReminderKind.Duty,
                        $"Дежурство: скриншот в {slot.Time:HH:mm}",
                        $"Окно {(slot.Time - tol):HH:mm}–{(slot.Time + tol):HH:mm}",
                        "Нужны бодикамера и телефон", duty.Sound));
                    _lastShown[key] = now;
                }
            }
            else if (_lastShown.Remove(key))
            {
                dismiss.Add(key);          // слот принят, пропущен или окно закрылось
            }
        }
        return new ReminderUpdate(show, dismiss);
    }
}

/// <summary>Дополнительные уведомления: скоро начнётся, слот пропущен, итог дежурства.</summary>
public sealed class NoticeEngine
{
    readonly Settings _s;
    readonly HashSet<string> _done = new();
    static readonly TimeSpan Recent = TimeSpan.FromMinutes(3), SummaryWindow = TimeSpan.FromMinutes(10);

    public NoticeEngine(Settings s) => _s = s;

    public IReadOnlyList<Reminder> Update(DateTime now, ScheduleData data, Func<Duty, DutyProgress> progressOf)
    {
        var show = new List<Reminder>();

        {
            var span = TimeSpan.FromMinutes(Math.Max(1, _s.SoonMinutes));
            foreach (var d in data.Duties)
                if (d.StartMsk > now && d.StartMsk - now <= span && _done.Add($"soon:duty:{d.Name}:{d.StartMsk:s}"))
                    show.Add(Reminders.DutySoon(d, (int)Math.Ceiling((d.StartMsk - now).TotalMinutes)));
            foreach (var b in data.Briefings)
                if (b.StartMsk > now && b.StartMsk - now <= span && _done.Add($"soon:briefing:{b.Name}:{b.StartMsk:s}"))
                    show.Add(Reminders.BriefingSoon(b, (int)Math.Ceiling((b.StartMsk - now).TotalMinutes)));
        }

        foreach (var d in data.Duties)
        {
            var end = d.EffectiveEndAt(now);
            // у дежурства, закончившегося по плану, ещё открыто окно последнего слота: итог показываем, когда оно закрылось
            var tail = d.EndedAtMsk == null ? TimeSpan.FromMinutes(Math.Max(0, d.ToleranceMin)) : TimeSpan.Zero;
            if (now < d.StartMsk || now > end + tail + SummaryWindow) continue;
            var progress = progressOf(d);

            foreach (var slot in progress.Slots.Where(s => s.State == SlotState.Missed))
            {
                var key = $"missed:{d.Name}:{d.StartMsk:s}:{slot.Time:HHmm}";
                if (!_done.Add(key)) continue;
                bool fresh = now - slot.Time - TimeSpan.FromMinutes(d.ToleranceMin) <= Recent;   // старые пропуски молча
                if (fresh) show.Add(Reminders.SlotMissed(d, slot));
            }

            if (now > end && d.StartMsk < end && progress.Total > 0 && progress.Slots.All(s => s.State != SlotState.Future))
            {
                var key = $"summary:{d.Name}:{d.StartMsk:s}";
                if (_done.Add(key) && now - end <= tail + SummaryWindow)
                    show.Add(Reminders.DutySummary(d, progress.Accepted, progress.Total));
            }
        }
        return show;
    }
}

public static class CameraTransition
{
    /// <summary>Камера была выключена, теперь включена — один раз сообщаем об этом.</summary>
    public static Reminder? OnVerdict(CameraVerdict? previous, CameraVerdict now, Settings s) =>
        previous == CameraVerdict.Off && now == CameraVerdict.On ? Reminders.CameraOn() : null;
}
