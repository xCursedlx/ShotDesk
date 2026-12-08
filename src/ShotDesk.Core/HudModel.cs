using System.Globalization;

namespace ShotDesk.Core;

/// <summary>Где стоит плашка: один из углов экрана игры или свободное место (поставлено мышью, хранится долей экрана).</summary>
public enum HudCorner { TopLeft, TopRight, BottomLeft, BottomRight, Custom }

/// <summary>Размер плашки.</summary>
public enum HudSize { Compact, Normal }

/// <summary>Что показывает плашка: вид события.</summary>
public enum HudKind { Radio, Absence, Items, Duty, Briefing, Psed }

/// <summary>Две строки плашки. Step — подпись шага (рация), подсвечивается при смене клавишей; Detail — остальное второй строки.</summary>
public sealed record HudLines(HudKind Kind, string Title, string Step, string Detail)
{
    public string Line2 => Step.Length == 0 ? Detail : Detail.Length == 0 ? $"Шаг: {Step}" : $"Шаг: {Step} · {Detail}";
    /// <summary>Одной строкой для второстепенного события.</summary>
    public string OneLine => Line2.Length == 0 ? Title : $"{Title} · {Line2}";
}

/// <summary>Главное событие (туда сейчас пойдёт кадр) и, мелко, второе идущее.</summary>
public sealed record HudView(HudLines Main, string? Second);

/// <summary>
/// Счётчик кадров по папкам событий в памяти: плашка обновляется раз в секунду, диск каждую секунду читать нельзя.
/// Первый запрос читает папку, дальше счётчик растёт от сохранённых кадров; раз в минуту он сверяется с диском
/// (кадры переносят и удаляют руками).
/// </summary>
public sealed class ShotCounter
{
    public static readonly TimeSpan ResyncAfter = TimeSpan.FromSeconds(60);
    readonly Dictionary<string, (int N, DateTime At)> _c = new(StringComparer.OrdinalIgnoreCase);
    readonly object _lock = new();

    /// <summary>Сколько кадров в папке события (с вложенными папками сотрудников).</summary>
    public int Count(string dir, DateTime now)
    {
        lock (_lock)
        {
            if (_c.TryGetValue(dir, out var e) && now - e.At < ResyncAfter && now >= e.At) return e.N;
        }
        int n = ReadDisk(dir);
        lock (_lock) _c[dir] = (n, now);
        return n;
    }

    /// <summary>Кадр сохранён по этому пути: растут счётчики всех уже считанных папок, в которых он лежит.</summary>
    public void Saved(string filePath)
    {
        lock (_lock)
            foreach (var k in _c.Keys.ToList())
                if (filePath.StartsWith(k + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    _c[k] = (_c[k].N + 1, _c[k].At);
    }

    public void Invalidate() { lock (_lock) _c.Clear(); }

    static int ReadDisk(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.png", SearchOption.AllDirectories).Count() : 0; }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }
}

/// <summary>Что показать на плашке поверх игры по идущим событиям (без окна: чистая логика, проверяется тестами).</summary>
public static class HudModel
{
    /// <summary>Сколько кадров нужно в папку брифинга организатора (по описанию задачи).</summary>
    public const int BriefingShotsMin = 5, BriefingShotsMax = 7;

    public static string RouteLabel(HadRoute r) => r switch { HadRoute.LosSantos => "Лос-Сантос", HadRoute.SandyShores => "Сэнди-Шорс", _ => "Палето" };

    static string Mmss(TimeSpan t) => $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";

    /// <summary>
    /// Порядок как у раскладки кадров: событие HAD, затем дежурство, затем брифинг; проверка PSED — когда ничего другого нет.
    /// Первое из идущих — главное, второе показывается мелкой строкой.
    /// </summary>
    public static HudView? Build(Settings s, ScheduleStore? schedule, ShotCounter counter, DateTime now, DutyProgress? dutyProgress = null)
    {
        if (schedule == null) return null;
        var found = new List<HudLines>();
        HadEvent? had; Duty? duty; List<Briefing> briefs; IReadOnlyList<PsedCheck> psed = Array.Empty<PsedCheck>();
        lock (schedule.Gate)
        {
            had = schedule.ClaimingHad(now);
            duty = schedule.ActiveDuty(now);
            briefs = schedule.ActiveBriefings(now).Concat(schedule.BriefingsInPrep(now))
                .Where(b => !(s.Department == Department.HAD && b.Role is BriefingRole.Participant or BriefingRole.Attendee)).Distinct().OrderBy(b => b.StartMsk).ToList();
            if (s.Department == Department.PSED) psed = schedule.PsedChecksSnapshot();

            if (had != null) found.Add(HadLines(s, had, counter, now));
            if (duty != null) found.Add(DutyLines(s, duty, now, dutyProgress));
            if (briefs.Count > 0) found.Add(BriefingLines(s, briefs[0], counter, now));
        }
        if (found.Count == 0 && s.Department == Department.PSED)
            foreach (var (_, slot, at, _) in PsedChecks.Due(now, psed))
            {
                var left = Math.Max(1, (int)Math.Ceiling((at - now).TotalMinutes));
                found.Add(new HudLines(HudKind.Psed, $"Проверка {slot.Org} в {at:HH:mm}", "", $"через {left} мин"));
                break;
            }
        return found.Count == 0 ? null : new HudView(found[0], found.Count > 1 ? found[1].OneLine : null);
    }

    static HudLines HadLines(Settings s, HadEvent e, ShotCounter counter, DateTime now)
    {
        var label = s.HadLabelOf(e.Kind);
        var dir = Path.Combine(s.RootFolder, e.Week, s.HadFolderOf(e.Kind), e.Name);
        switch (e.Kind)
        {
            case HadKind.Radio:
            {
                var p = e.CurrentPerson;
                if (p == null) return new HudLines(HudKind.Radio, label, "", "добавьте сотрудника");
                var detail = $"вызов {Math.Clamp(p.Calls, 1, HadRules.RadioMaxCalls)}/{HadRules.RadioMaxCalls}";
                if (HadRules.RadioNextCallAt(e) - now is { } left && left > TimeSpan.Zero) detail += $" · пауза {Mmss(left)}";
                return new HudLines(HudKind.Radio, $"{label} · {p.Name}", HadSteps.Label(e.Kind, e.Step), detail);
            }
            case HadKind.Absence:
            {
                var route = e.Route ?? HadRoute.LosSantos;
                return new HudLines(HudKind.Absence, $"{label} · {RouteLabel(route)}", "",
                    $"Кадров: {counter.Count(dir, now)}/{HadSteps.AbsenceShots(route)}");
            }
            default:
            {
                var p = e.CurrentPerson;
                return new HudLines(HudKind.Items, p == null ? label : $"{label} · {p.Name}", "", $"Кадров: {counter.Count(dir, now)}");
            }
        }
    }

    static HudLines DutyLines(Settings s, Duty d, DateTime now, DutyProgress? progress)
    {
        progress ??= DutyScheduler.Build(d, now, DutyScheduler.ShotTimes(s.RootFolder, s, d));
        var place = s.PlaceNames.TryGetValue(d.Place, out var pn) ? pn : d.Place.ToString();
        var detail = $"Принято {progress.Accepted} из {progress.Total}";
        if (progress.Next is { } next)
        {
            var left = next.Time - now;
            detail += left > TimeSpan.Zero ? $" · следующий через {Mmss(left)}" : " · следующий сейчас";
        }
        return new HudLines(HudKind.Duty, $"{s.DutyLabel} · {place}", "", detail);
    }

    static HudLines BriefingLines(Settings s, Briefing b, ShotCounter counter, DateTime now)
    {
        var dir = Path.Combine(s.RootFolder, b.Week, s.BriefingFolderIn(b.Week), b.Name);
        var n = counter.Count(dir, now);
        // норма 5–7 кадров есть только у организатора брифинга HAD
        var goal = s.Department == Department.HAD && b.Role is BriefingRole.Organizer or BriefingRole.None;
        return new HudLines(HudKind.Briefing, $"{s.BriefingLabel} {b.StartMsk:HH:mm}", "",
            goal ? $"Кадров: {n} (нужно {BriefingShotsMin}–{BriefingShotsMax})" : $"Кадров: {n}");
    }
}
