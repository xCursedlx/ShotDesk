namespace ShotDesk.Core;

public enum SlotState { Future, Accepted, Missed, Paused }

public sealed record DutySlot(DateTime Time, SlotState State, DateTime? ShotTime);

public sealed record DutyProgress(IReadOnlyList<DutySlot> Slots, int Accepted, int Total, DutySlot? Next);

/// <summary>Сетка слотов дежурства и учёт скриншотов (раздел 8 ТЗ).</summary>
public static class DutyScheduler
{
    /// <summary>Сетка слотов и конец дежурства с учётом пауз.</summary>
    public sealed record DutyLayout(List<DateTime> Active, List<DateTime> Paused, DateTime End);

    /// <summary>
    /// Число слотов задано планом: длительность делится на интервал (допуск в минуту на секунды в начале).
    /// Слоты идут от начала с шагом интервала, первый через интервал. Пауза слоты не съедает: после возобновления
    /// остаток слотов строится заново от момента возобновления, поэтому конец дежурства сдвигается.
    /// Открытая пауза считается идущей до now (если now не задан, до её начала).
    /// </summary>
    public static DutyLayout Layout(Duty d, DateTime? now = null)
    {
        var interval = TimeSpan.FromMinutes(d.IntervalMin);
        int n = Math.Max(1, (int)Math.Floor(((d.EndMsk - d.StartMsk).TotalMinutes + 1.0) / d.IntervalMin));
        var tail = d.EndMsk - (d.StartMsk + n * interval);
        var active = new List<DateTime>();
        var paused = new List<DateTime>();
        var anchor = d.StartMsk;
        int remaining = n;
        bool anyPause = false, openPause = false;
        foreach (var p in d.Pauses.OrderBy(p => p.From))
        {
            var from = p.From < anchor ? anchor : p.From;
            var to = p.To ?? now ?? p.From;
            if (to <= anchor || to < from) continue;
            anyPause = true;
            int k = 1;
            while (k <= remaining && anchor + k * interval < from) { active.Add(anchor + k * interval); k++; }
            int used = k - 1;
            // Идущая пауза: серыми показываем все слоты старой сетки до планового конца (после возобновления они пересчитаются).
            var limit = p.To == null ? (to > d.EndMsk ? to : d.EndMsk) : to;
            for (int j = k; j <= remaining && (p.To == null ? anchor + j * interval <= limit : anchor + j * interval < limit); j++)
                paused.Add(anchor + j * interval);
            remaining -= used;
            anchor = to;
            if (p.To == null) { openPause = true; break; }
        }
        if (!openPause)
            for (int k = 1; k <= remaining; k++) active.Add(anchor + k * interval);
        var end = !anyPause || remaining <= 0 ? d.EndMsk : anchor + remaining * interval + tail;
        if (d.FirstAtStart) active.Insert(0, d.StartMsk);             // скриншот о начале дежурства
        return new DutyLayout(active, paused, end);
    }

    /// <summary>
    /// Слоты строятся от начала с шагом интервала: первый слот через интервал после начала (при FirstAtStart ещё один слот в самом начале).
    /// После паузы сетка пересчитывается от момента возобновления (см. Layout); слоты внутри паузы серые и не считаются.
    /// Скриншот засчитывается в ближайший свободный слот в пределах допуска; один скриншот — один слот.
    /// </summary>
    public static DutyProgress Build(Duty d, DateTime now, IEnumerable<DateTime> shotTimes)
    {
        var tol = TimeSpan.FromMinutes(d.ToleranceMin);
        var layout = Layout(d, now);
        var active = layout.Active;
        var paused = layout.Paused;
        if (d.EndedAtMsk is { } ended)                                 // завершено вручную: слоты после этого момента не нужны
        {
            active = active.Where(t => t <= ended).ToList();
            paused = paused.Where(t => t <= ended).ToList();
        }
        var pauses = d.Pauses.OrderBy(p => p.From).Select(p => (From: p.From, To: p.To ?? now)).ToList();

        // Скриншоты, снятые во время паузы, слотами не считаются.
        var shots = shotTimes.Where(s => !pauses.Any(p => s >= p.From && s < p.To)).OrderBy(s => s).ToList();
        var taken = new Dictionary<DateTime, DateTime>();
        foreach (var s in shots)
        {
            DateTime? best = null;
            foreach (var t in active)
            {
                if (taken.ContainsKey(t)) continue;
                var diff = (s - t).Duration();
                if (diff > tol) continue;
                if (best == null || diff < (s - best.Value).Duration()) best = t;
            }
            if (best != null) taken[best.Value] = s;
        }

        var slots = new List<DutySlot>();
        foreach (var t in active)
        {
            SlotState st = taken.ContainsKey(t) ? SlotState.Accepted : now > t + tol ? SlotState.Missed : SlotState.Future;
            slots.Add(new DutySlot(t, st, taken.TryGetValue(t, out var shot) ? shot : null));
        }
        foreach (var t in paused) slots.Add(new DutySlot(t, SlotState.Paused, null));
        slots = slots.OrderBy(x => x.Time).ToList();

        int accepted = slots.Count(x => x.State == SlotState.Accepted);
        return new DutyProgress(slots, accepted, active.Count, slots.FirstOrDefault(x => x.State == SlotState.Future));
    }

    /// <summary>Времена скриншотов, уже лежащих в папке дежурства (время берётся из имени файла).</summary>
    // Папку дежурства читают каждую секунду (напоминания, строка состояния); пока она не менялась, список берётся из памяти.
    static readonly object CacheGate = new();
    static readonly Dictionary<string, (DateTime Stamp, DateTime Read, IReadOnlyList<DateTime> Times)> Cache = new();
    static readonly TimeSpan CacheMaxAge = TimeSpan.FromSeconds(30);

    public static IReadOnlyList<DateTime> ShotTimes(string root, Settings s, Duty d)
    {
        var dir = Path.Combine(root, d.Week, s.DutyFolder, d.Name);
        if (!Directory.Exists(dir)) return Array.Empty<DateTime>();
        var stamp = Directory.GetLastWriteTimeUtc(dir);
        lock (CacheGate)
            if (Cache.TryGetValue(dir, out var c) && c.Stamp == stamp && DateTime.UtcNow - c.Read < CacheMaxAge)
                return c.Times;
        var times = ReadShotTimes(dir, s);
        lock (CacheGate) Cache[dir] = (stamp, DateTime.UtcNow, times);
        return times;
    }

    static IReadOnlyList<DateTime> ReadShotTimes(string dir, Settings s)
    {
        var list = new List<DateTime>();
        foreach (var f in Directory.EnumerateFiles(dir, "*.png"))
        {
            var (t, _, _) = ShotMetaReader.ParseName(Path.GetFileName(f), s);
            list.Add(t ?? MoveService.FileTimeMsk(f));
        }
        return list;
    }
}
