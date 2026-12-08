using System.Text.Json.Serialization;
using System.Globalization;

namespace ShotDesk.Core;

/// <summary>Вид события HAD: проверка по рации, проверка на прогулы, проверка на запрещённые предметы.</summary>
public enum HadKind { Radio, Absence, Items }

/// <summary>Маршрут проверки на прогулы.</summary>
public enum HadRoute { LosSantos, SandyShores, Paleto }

public enum HadOutcome { Pending, Answered, NoAnswer, Clean, Violation, Refused }

/// <summary>Сотрудник, которого проверяют (рация, предметы).</summary>
public sealed class HadPerson
{
    public string Name { get; set; } = "";
    public DateTime StartedMsk { get; set; }
    public HadOutcome Outcome { get; set; } = HadOutcome.Pending;
    /// <summary>Когда поставлен результат (для таймера повторного вызова).</summary>
    public DateTime? OutcomeAtMsk { get; set; }
    /// <summary>Сотрудник добавлен, но кадров нет: в счёт не идёт (рация требует кадр на каждое сообщение).</summary>
    public bool Excluded { get; set; }
    /// <summary>Сколько раз сотрудника уже вызвали по рации (регламент: первый вызов и два повтора через 3 минуты, потом взыскание).</summary>
    public int Calls { get; set; } = 1;
    /// <summary>Когда был последний вызов; пусто — вызов был в момент добавления сотрудника.</summary>
    public DateTime? LastCallMsk { get; set; }
    /// <summary>Когда отправлено «10-4»: от этого времени идёт пауза до вызова следующего сотрудника.</summary>
    public DateTime? DoneMsk { get; set; }
}

/// <summary>Событие HAD: своя папка в неделе, шаги, список проверенных. Идёт, пока не завершено (но не дольше HadRules.MaxHours).</summary>
public sealed class HadEvent
{
    public string Name { get; set; } = "";
    public string Week { get; set; } = "";
    public HadKind Kind { get; set; }
    public DateTime StartMsk { get; set; }
    public DateTime? EndedAtMsk { get; set; }
    public HadRoute? Route { get; set; }
    public List<HadPerson> People { get; set; } = new();
    /// <summary>Текущий шаг (индекс в HadSteps.For(Kind)); кадры подписываются им.</summary>
    public int Step { get; set; }
    /// <summary>Отчёт по событию залит в Discord (ссылка по желанию).</summary>
    public bool ReportPosted { get; set; }
    public string ReportLink { get; set; } = "";

    /// <summary>Когда событие в последний раз выбрали «в работу»: кадры идут в то из идущих событий, которое выбрано позже всех (пусто — с начала).</summary>
    public DateTime? FocusedAtMsk { get; set; }
    /// <summary>Пауза: событие не принимает кадры (например, идёт дежурство), но не завершено; таймеры (пауза до следующего сотрудника) идут как обычно.</summary>
    public bool Paused { get; set; }
    public DateTime FocusKey => FocusedAtMsk ?? StartMsk;
    /// <summary>Когда отметили «отчёт залит»: от этого момента идёт час отката между отчётами по рации.</summary>
    public DateTime? ReportPostedAtMsk { get; set; }
    /// <summary>Откат сброшен вручную: это событие больше не задерживает следующую проверку.</summary>
    public bool CooldownCleared { get; set; }
    /// <summary>Рацию с неполным отчётом (меньше трёх человек) продолжили в той же папке: срок в трое суток считается от этого момента.</summary>
    public DateTime? ResumedAtMsk { get; set; }
    [JsonIgnore] public DateTime EffectiveEnd => EndedAtMsk ?? (ResumedAtMsk ?? StartMsk).AddHours(HadRules.MaxHoursOf(Kind));
    public bool IsActiveAt(DateTime t) => t >= StartMsk && t <= EffectiveEnd;
    /// <summary>Забытое незавершённым событие, у которого вышел срок: вкладки у него уже нет, но в списке недели и в откате оно считается законченным в момент истечения срока.</summary>
    public bool IsExpiredAt(DateTime t) => EndedAtMsk == null && t > EffectiveEnd;
    /// <summary>Рация: чей сейчас «круг» (шаги от «Онлайн» до «Запроса отчёта»). Кадры идут в папку этого сотрудника, пока круг не пройден.</summary>
    public int ActiveIndex { get; set; }
    /// <summary>Рация: сотрудник текущего круга (по порядку в списке). Предметы: последний добавленный.</summary>
    [JsonIgnore] public HadPerson? CurrentPerson => People.Count == 0 ? null
        : Kind == HadKind.Radio ? People[Math.Clamp(ActiveIndex, 0, People.Count - 1)] : People[^1];
}

/// <summary>Папка события HAD для раскладки кадров.</summary>
public sealed record HadRef(string Week, HadKind Kind, string Name, string? PersonDir, string StepLabel);

public static class HadSteps
{
    /// <summary>Номер шага «Ответ» в рации: с него сотрудник считается ответившим.</summary>
    public const int AnswerStep = 2;

    /// <summary>Шаги события: их подписью помечаются кадры. Порядок любой, шаг выбирает человек.</summary>
    public static IReadOnlyList<string> For(HadKind k) => k switch
    {
        HadKind.Radio => new[] { "Онлайн", "Вызов", "Ответ", "10-20", "Ответ 10-20", "10-4", "Запрос отчёта" },
        HadKind.Absence => new[] { "Место" },
        _ => new[] { "Проверка", "Сообщение", "Отказ" },
    };

    public static string Label(HadKind k, int step)
    {
        var steps = For(k);
        return steps[Math.Clamp(step, 0, steps.Count - 1)];
    }

    /// <summary>Нужна ли кадру плашка бодикамеры. Планшет закрывает её край, поэтому шаг «Онлайн» и проверка предметов обходятся без неё.</summary>
    public static bool NeedsBodycam(HadKind k, string? step = null) =>
        k != HadKind.Items && !(k == HadKind.Radio && step == "Онлайн");

    /// <summary>Нужен ли кадру телефон в руке. Не нужен: проверка предметов (кадр сообщения или карточки) и шаг «Онлайн» (планшет закрывает экран, телефона в кадре нет).</summary>
    public static bool NeedsPhone(HadKind k, string? step = null) =>
        k != HadKind.Items && !(k == HadKind.Radio && step == "Онлайн");

    /// <summary>На каких шагах рации читается чат (ответ человека). «Онлайн» (планшет) и «Вызов» (ответа ещё нет) чат не читают: это экономит время съёмки.</summary>
    public static bool ReadsChat(HadKind k, string? step) =>
        k == HadKind.Radio && step is not (null or "Онлайн" or "Вызов");

    /// <summary>С какого шага рации человек считается ответившим, даже если строку чата не распознали: «10-20» и дальше (на «Ответ» бывает случайный переход).</summary>
    public static bool ImpliesAnswer(HadKind k, string? step) =>
        k == HadKind.Radio && step is "10-20" or "Ответ 10-20" or "10-4" or "Запрос отчёта";

    /// <summary>Сколько кадров на маршрут прогулов: в городе 13 точек, но кадров нужно 20; в Сэнди-Шорс и Палето — по 12.</summary>
    public static int AbsenceShots(HadRoute r) => r == HadRoute.LosSantos ? 20 : 12;
}

/// <summary>Откаты и пределы по описанию проверок HAD.</summary>
public static class HadRules
{
    /// <summary>Событие, забытое незавершённым, перестаёт принимать кадры через это число часов.</summary>
    public const int MaxHours = 3;
    /// <summary>Событие HAD принимает кадры, пока с ним что-то делали (шаг, сотрудник, вкладка, кадр) не дольше этого времени назад: иначе рация, идущая несколько дней, перехватывала бы кадры дежурства и брифинга.</summary>
    public static readonly TimeSpan IdleWindow = TimeSpan.FromMinutes(30);
    /// <summary>Сколько событие может идти без завершения: проверка прогулов — 3 часа, предметы — 6 (идут вместе с брифингом), рация — трое суток (3–5 человек можно набрать за несколько дней).</summary>
    public static int MaxHoursOf(HadKind k) => k switch { HadKind.Radio => 72, HadKind.Items => 6, _ => MaxHours };
    public const int RadioMaxPeople = 5;
    /// <summary>В одном отчёте по рации не меньше стольких человек.</summary>
    public const int RadioMinPeople = 3;
    /// <summary>Вызовов без ответа до взыскания: первый и два повторных (п. 6.4 Устава).</summary>
    public const int RadioMaxCalls = 3;
    /// <summary>Кадры, снятые ближе друг к другу, считаются одним вызовом (рация и телефон), а не повтором.</summary>
    public static readonly TimeSpan RadioSameCallWindow = TimeSpan.FromSeconds(90);

    /// <summary>Сотрудник уже отвечает: событие дошло на его шаге до «Ответ» и дальше, напоминать о повторном вызове не нужно.</summary>
    public static bool AnswerInProgress(HadEvent e, HadPerson p) =>
        e.People.IndexOf(p) == e.ActiveIndex && e.Step >= HadSteps.AnswerStep;
    public static readonly TimeSpan RadioBetweenPeople = TimeSpan.FromMinutes(3);
    /// <summary>Не ответил: повторный вызов через эту паузу.</summary>
    public static readonly TimeSpan RadioRepeatAfter = TimeSpan.FromMinutes(3);
    /// <summary>Брифинг HAD: не раньше этого времени (МСК), между своими брифингами пауза, объявление за столько минут до начала.</summary>
    public static readonly TimeSpan BriefingEarliest = new(12, 30, 0);
    public static readonly TimeSpan BriefingCooldown = TimeSpan.FromHours(2);
    public const int BriefingLeadMin = 25;
    /// <summary>Подготовка к брифингу (таблица брони, бодикамера, планшет) снимается примерно за 20 минут до начала; берём запас, чтобы не терять кадры.</summary>
    public const int BriefingPrepWindowMin = 30;
    /// <summary>Сколько минут после начала брифинга ещё принимаются его кадры (у организатора HAD).</summary>
    public const int BriefingAfterWindowMin = 20;

    /// <summary>Что делать дальше с вызванным сотрудником: ничего, позвать ещё раз или выдать взыскание.</summary>
    public enum RadioStep { None, CallAgain, Penalty }

    /// <summary>
    /// Регламент: нет ответа — ждём 3 минуты и зовём ещё раз, после второго повтора ещё 3 минуты и взыскание.
    /// Call — номер следующего вызова (для «позвать ещё раз») или число сделанных (для взыскания); Wait — сколько ждать до срока.
    /// </summary>
    public static (RadioStep Step, TimeSpan Wait, int Call) FollowUp(HadPerson p, DateTime now)
    {
        if (p.Excluded || p.Outcome == HadOutcome.Answered || p.DoneMsk != null) return (RadioStep.None, TimeSpan.Zero, 0);
        if (p.LastCallMsk == null) return (RadioStep.None, TimeSpan.Zero, 0);   // вызова ещё не было (нет кадра шага «Вызов»)
        var due = p.LastCallMsk.Value + RadioRepeatAfter;
        var wait = due - now;
        if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
        return p.Calls >= RadioMaxCalls ? (RadioStep.Penalty, wait, p.Calls) : (RadioStep.CallAgain, wait, p.Calls + 1);
    }

    /// <summary>Сколько осталось до напоминания «ответа нет, можно звать ещё раз» у вызванного, но не ответившего сотрудника (null — не тот случай).</summary>
    public static TimeSpan? PendingRepeatWait(HadPerson p, DateTime now)
    {
        if (p.Outcome != HadOutcome.Pending || p.Excluded) return null;
        var w = p.StartedMsk + RadioRepeatAfter - now;
        return w > TimeSpan.Zero ? w : TimeSpan.Zero;
    }

    /// <summary>Сколько ждать до повторного вызова: null — результат не «Не ответил», ноль — уже можно.</summary>
    public static TimeSpan? RepeatWait(HadPerson p, DateTime now)
    {
        if (p.Outcome != HadOutcome.NoAnswer || p.OutcomeAtMsk is not { } at) return null;
        var w = at + RadioRepeatAfter - now;
        return w > TimeSpan.Zero ? w : TimeSpan.Zero;
    }

    /// <summary>Замечания к брифингу организатора: время и пауза между брифингами. Пусто — всё в порядке.</summary>
    public static IReadOnlyList<string> BriefingProblems(DateTime start, DateTime end, IEnumerable<Briefing> others)
    {
        var list = new List<string>();
        if (start.TimeOfDay < BriefingEarliest)
            list.Add($"Брифинги HAD проводятся не раньше {BriefingEarliest:hh\\:mm} МСК.");
        foreach (var o in others.Where(b => b.Role == BriefingRole.Organizer))
        {
            if (start >= o.StartMsk && start < o.EndMsk + BriefingCooldown)
            { list.Add($"Между брифингами нужно 2 часа: предыдущий кончается в {o.EndMsk:HH:mm}, следующий можно с {(o.EndMsk + BriefingCooldown):HH:mm}."); break; }
            if (start < o.StartMsk && end + BriefingCooldown > o.StartMsk)
            { list.Add($"Между брифингами нужно 2 часа: следующий уже в {o.StartMsk:HH:mm}."); break; }
        }
        return list;
    }
    /// <summary>Пауза до вызова следующего сотрудника после «10-4» предыдущего.</summary>
    public static readonly TimeSpan RadioAfterDone = TimeSpan.FromMinutes(5);

    /// <summary>Когда можно вызвать следующего сотрудника: через 5 минут после того, как пройден круг предыдущего (переход дальше с последнего шага).</summary>
    public static DateTime RadioNextCallAt(HadEvent e) =>
        e.People.Where(p => !p.Excluded && p.DoneMsk != null)
            .Select(p => p.DoneMsk!.Value + RadioAfterDone)
            .DefaultIfEmpty(DateTime.MinValue).Max();

    public static readonly TimeSpan RadioSamePerson = TimeSpan.FromHours(1);
    public static readonly TimeSpan RadioBetweenReports = TimeSpan.FromHours(1);
    public static readonly TimeSpan AbsenceBetween = TimeSpan.FromHours(1);
    public static readonly TimeSpan ItemsBetweenPeople = TimeSpan.FromMinutes(30);

    static string Norm(string s) => s.Trim().ToLowerInvariant();

    /// <summary>Сколько ждать до следующего события этого вида (ноль — можно сейчас).</summary>
    public static TimeSpan EventWait(HadKind kind, IEnumerable<HadEvent> all, DateTime now)
    {
        var gap = kind switch { HadKind.Radio => RadioBetweenReports, HadKind.Absence => AbsenceBetween, _ => TimeSpan.Zero };
        if (gap == TimeSpan.Zero) return TimeSpan.Zero;
        var list = all.Where(e => e.Kind == kind && e.StartMsk <= now && !e.CooldownCleared);
        DateTime last;
        if (kind == HadKind.Radio)
        {
            // Час между отчётами идёт от отметки «отчёт залит», и только у отчёта от трёх человек: неполный отчёт откат не включает.
            last = list.Where(e => e.ReportPosted && Units(e) >= RadioMinPeople)
                .Select(e => e.ReportPostedAtMsk ?? e.EndedAtMsk ?? e.EffectiveEnd).DefaultIfEmpty(DateTime.MinValue).Max();
        }
        else last = list.Select(e => e.EndedAtMsk ?? (now > e.EffectiveEnd ? e.EffectiveEnd : now)).DefaultIfEmpty(DateTime.MinValue).Max();
        var wait = last + gap - now;
        return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
    }

    /// <summary>Можно ли добавить сотрудника сейчас: null — можно, иначе причина по-русски и время ожидания.</summary>
    public static (string Reason, TimeSpan Wait)? PersonBlock(HadKind kind, HadEvent current, IEnumerable<HadEvent> all, string name, DateTime now)
    {
        if (kind == HadKind.Absence) return ("В проверке на прогулы нет списка сотрудников.", TimeSpan.Zero);
        if (string.IsNullOrWhiteSpace(name)) return ("Укажите имя сотрудника.", TimeSpan.Zero);
        if (kind == HadKind.Radio && current.People.Count >= RadioMaxPeople)
            return ($"В отчёт принимаются вызовы до {RadioMaxPeople} человек.", TimeSpan.Zero);
        var n = Norm(name);
        if (kind == HadKind.Radio)
        {
            var same = all.Where(e => e.Kind == HadKind.Radio).SelectMany(e => e.People)
                .Where(p => Norm(p.Name) == n && p.StartedMsk <= now).Select(p => p.StartedMsk).DefaultIfEmpty(DateTime.MinValue).Max();
            if (same + RadioSamePerson > now) return ("Этого сотрудника уже вызывали: повторно можно через час.", same + RadioSamePerson - now);
        }
        // Рация: пауза между людьми идёт после круга предыдущего (таймер на странице), добавлять в список можно заранее.
        if (kind == HadKind.Radio) return null;
        var prev = current.People.Select(p => p.StartedMsk).DefaultIfEmpty(DateTime.MinValue).Max();
        if (prev + ItemsBetweenPeople > now)
            return ("Между проверками сотрудников нужна пауза 30 минут.", prev + ItemsBetweenPeople - now);
        return null;
    }

    /// <summary>Сколько «единиц» события идёт в счётчик недели: человек для рации и предметов, 1 за маршрут прогулов.</summary>
    /// <summary>Какие маршруты прогулов уже пройдены за неделю (регламент HAD: у среднего состава по одному разу каждый из трёх).</summary>
    public static HashSet<HadRoute> AbsenceRoutesDone(IEnumerable<HadEvent> events, string week, DateTime now) =>
        events.Where(e => e.Week == week && e.Kind == HadKind.Absence && e.StartMsk <= now).Select(e => e.Route ?? HadRoute.LosSantos).ToHashSet();

    /// <summary>Сколько проверок на прогулы за неделю на каждом маршруте (индекс — HadRoute).</summary>
    public static int[] AbsenceRouteCounts(IEnumerable<HadEvent> events, string week, DateTime now)
    {
        var counts = new int[Enum.GetValues<HadRoute>().Length];
        foreach (var e in events.Where(e => e.Week == week && e.Kind == HadKind.Absence && e.StartMsk <= now))
            counts[(int)(e.Route ?? HadRoute.LosSantos)]++;
        return counts;
    }

    public static int Units(HadEvent e) => e.Kind == HadKind.Absence ? 1 : e.People.Count(p => !p.Excluded);
}

/// <summary>Завершение события HAD с проверкой кадров: без кадров рация и прогулы не засчитываются, пустые папки убираются.</summary>
public static class HadFinish
{
    public static string EventDir(Settings s, HadEvent e) => Path.Combine(s.RootFolder, e.Week, s.HadFolderOf(e.Kind), e.Name);

    static int Shots(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.png", SearchOption.AllDirectories).Count() : 0; }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Удаляет папку, если в ней (и во вложенных) нет файлов; иначе не трогает.</summary>
    public static void DeleteIfNoFiles(string dir)
    {
        try
        {
            if (!Directory.Exists(dir) || Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any()) return;
            Directory.Delete(dir, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Переименовывает сотрудника в событии вместе с его папкой кадров. Возвращает причину отказа или null.</summary>
    public static string? RenamePerson(ScheduleStore store, Settings s, HadEvent e, HadPerson p, string newName)
    {
        var name = newName.Trim();
        if (name.Length == 0) return "Введите имя сотрудника.";
        if (name == p.Name) return null;
        var dir = EventDir(s, e);
        var oldDir = Path.Combine(dir, HadNaming.PersonDir(e, p));
        var newDir = Path.Combine(dir, $"{(e.People.IndexOf(p) + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture)} {HadNaming.Safe(name)}");
        try
        {
            if (Directory.Exists(oldDir) && !string.Equals(oldDir, newDir, StringComparison.Ordinal))
            {
                if (Directory.Exists(newDir)) return "Папка с таким именем уже есть.";
                Directory.Move(oldDir, newDir);
            }
        }
        catch (IOException ex) { return "Не удалось переименовать папку: " + ex.Message; }
        catch (UnauthorizedAccessException ex) { return "Не удалось переименовать папку: " + ex.Message; }
        store.RenameHadPerson(e, p, name);
        return null;
    }

    /// <summary>
    /// Убирает сотрудника из события. Нельзя, если у него уже есть кадры (их не удаляем). Папки следующих сотрудников
    /// получают новые номера, чтобы нумерация осталась по порядку.
    /// </summary>
    public static string? RemovePerson(ScheduleStore store, Settings s, HadEvent e, HadPerson p)
    {
        var dir = EventDir(s, e);
        int i = e.People.IndexOf(p);
        if (i < 0) return null;
        var own = Path.Combine(dir, HadNaming.PersonDir(e, p));
        if (Shots(own) > 0) return "У сотрудника уже есть кадры: убрать нельзя. Можно изменить имя.";
        DeleteIfNoFiles(own);
        var done = new List<(string From, string To)>();
        try
        {
            for (int k = i + 1; k < e.People.Count; k++)
            {
                var from = Path.Combine(dir, HadNaming.PersonDir(e, e.People[k]));
                var to = Path.Combine(dir, $"{k.ToString("00", System.Globalization.CultureInfo.InvariantCulture)} {HadNaming.Safe(e.People[k].Name)}");
                if (!Directory.Exists(from) || from == to) continue;
                if (Directory.Exists(to)) throw new IOException("папка " + Path.GetFileName(to) + " уже есть");
                Directory.Move(from, to);
                done.Add((from, to));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var (from, to) in Enumerable.Reverse(done)) { try { Directory.Move(to, from); } catch { } }
            return "Не удалось сдвинуть папки сотрудников: " + ex.Message;
        }
        store.RemoveHadPerson(e, p);
        return null;
    }

    /// <summary>Завершает событие и возвращает пояснение для человека (пусто — всё засчитано как есть).</summary>
    public static string Run(ScheduleStore store, Settings s, HadEvent e, DateTime now)
    {
        var dir = EventDir(s, e);
        var notes = new List<string>();
        if (e.Kind == HadKind.Absence && Shots(dir) == 0)
        {
            store.RemoveHad(e); DeleteIfNoFiles(dir);
            return "В папке нет кадров: проверка на прогулы не засчитана, событие убрано.";
        }
        if (e.Kind == HadKind.Radio)
        {
            foreach (var p in e.People.ToList())
                if (Shots(Path.Combine(dir, HadNaming.PersonDir(e, p))) == 0)
                { store.ExcludeHadPerson(e, p); notes.Add(p.Name); }
            if (e.People.Count == 0 || notes.Count == e.People.Count)
            {
                store.RemoveHad(e); DeleteIfNoFiles(dir);
                return e.People.Count == 0 ? "Событие пустое: убрано из расписания." : "Ни у одного сотрудника нет кадров: проверка рации не засчитана, событие убрано.";
            }
        }
        var res = store.EndHad(e, now);
        if (res == EndResult.Cancelled) { DeleteIfNoFiles(dir); return "Событие пустое: убрано из расписания."; }
        return notes.Count == 0 ? "" : "Без кадров, не засчитаны: " + string.Join(", ", notes) + ".";
    }
}

public static class HadNaming
{
    static readonly char[] Bad = Path.GetInvalidFileNameChars();

    public static string Safe(string s)
    {
        var t = new string(s.Trim().Where(c => !Bad.Contains(c)).ToArray());
        return t.Length == 0 ? "сотрудник" : t.Replace('_', ' ');
    }

    public static string PersonDir(HadEvent e, HadPerson p)
    {
        int i = e.People.IndexOf(p) + 1;
        return $"{i.ToString("00", CultureInfo.InvariantCulture)} {Safe(p.Name)}";
    }

    public static string StepFile(string label) => label.Replace(' ', '-').Replace('_', '-');

    /// <summary>
    /// Подпись кадра события по метке из имени файла: «Рация-Ответ-10-20» → «Рация · Ответ 10-20».
    /// Дефисы внутри шага («10-20») сохраняются: заменяется только граница между видом события и шагом.
    /// </summary>
    public static string Caption(string fileLabel, Settings s)
    {
        foreach (var kind in Enum.GetValues<HadKind>())
        {
            var kindLabel = s.HadLabelOf(kind);
            var prefix = StepFile(kindLabel) + "-";
            if (!fileLabel.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var rest = fileLabel[prefix.Length..];
            var step = HadSteps.For(kind).FirstOrDefault(x => StepFile(x) == rest);
            return kindLabel + " · " + (step ?? rest.Replace('-', ' '));
        }
        return fileLabel.Replace('-', ' ');
    }
}
