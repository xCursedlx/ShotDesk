using System.Globalization;

namespace ShotDesk.Core;

/// <summary>Отдел EMS, в котором работает человек. От него зависят норма на неделю и минимумы для отчёта.</summary>
public enum Department { PM, HAD, DI, PSED, IN }

/// <summary>Что считается для пункта нормы.</summary>
public enum DeptMetric
{
    /// <summary>ПМП в дневную смену (штук).</summary>
    PmpDay,
    /// <summary>Таблетки в городе (штук).</summary>
    PillsCity,
    /// <summary>Таблетки в Sandy Shores и Paleto Bay (штук).</summary>
    PillsSuburb,
    /// <summary>Баллы за ПМП: это и есть «работа отдела» у PM.</summary>
    PmpPoints,
    /// <summary>Часы дежурств за неделю.</summary>
    DutyHours,
    /// <summary>Брифинги за неделю по расписанию.</summary>
    Briefings,
    /// <summary>Значение ручного счётчика недели (по CounterId).</summary>
    Counter,
    /// <summary>Баллы «работы отдела»: у HAD дежурства и ручные строки отдела, у PSED справки, гос. волны, дежурства, проверки и реестр.</summary>
    DeptWork,
    /// <summary>Выданные справки (штук).</summary>
    Certs,
    /// <summary>Поданные гос. волны (штук).</summary>
    GovWaves,
    /// <summary>Дней недели, в которые есть баллы (отчёт за 4 и более дня).</summary>
    WorkDays,
    /// <summary>Сколько разных маршрутов прогулов пройдено за неделю (у среднего состава HAD нужны все три).</summary>
    AbsenceRoutes,
}

/// <summary>PerRoute — для метрики AbsenceRoutes: сколько раз нужно пройти каждый маршрут (Need — сколько маршрутов должно быть закрыто).</summary>
public sealed record DeptRequirement(string Title, DeptMetric Metric, int Need, string? CounterId = null, int PerRoute = 1);

public sealed record DepartmentProfile(Department Dept, string Code, string Title, int WeeklyGoal, IReadOnlyList<DeptRequirement> Requirements, string Note)
{
    /// <summary>Пункты нормы для старшего состава (если отличаются от среднего).</summary>
    public IReadOnlyList<DeptRequirement>? SeniorRequirements { get; init; }
}

/// <summary>Как часто и с каким допуском снимать кадры на дежурстве.</summary>
/// <summary>Правило дежурства: интервал и допуск в минутах; FirstAtStart — первый скриншот снимается в момент начала дежурства.</summary>
public sealed record DutyRule(int IntervalMin, int ToleranceMin, bool FirstAtStart = false);

/// <summary>Пункт нормы с результатом недели.</summary>
public sealed record ChecklistItem(string Title, double Have, int Need)
{
    public bool Done => Have >= Need;
    /// <summary>Доля выполнения от 0 до 1 (для полоски).</summary>
    public double Fraction => Need <= 0 ? 1 : Math.Clamp(Have / Need, 0, 1);
    public string Text => $"{Have.ToString("0.##", CultureInfo.InvariantCulture)} из {Need}";
}

public static class DepartmentProfiles
{
    static readonly DepartmentProfile Pm = new(Department.PM, "PM", "Paramedic", 500, new DeptRequirement[]
    {
        new("ПМП днём", DeptMetric.PmpDay, 30),
        new("Таблетки в городе", DeptMetric.PillsCity, 40),
        new("Таблетки в пригороде", DeptMetric.PillsSuburb, 40),
        new("Работа отдела (ПМП)", DeptMetric.PmpPoints, 350),
    }, "Норма 500 баллов, из них 350 — ПМП. Отчёт нужно сдать до воскресенья 18:00.");

    static readonly DepartmentProfile Had = new(Department.HAD, "HAD", "Hospital Administration Department", 500, new DeptRequirement[]
    {
        new("Работа отдела", DeptMetric.DeptWork, 350),
        new("Рация: человек в отчёте", DeptMetric.Counter, 3, PointTable.Had.Radio),
        new("Проверки на прогулы", DeptMetric.Counter, 3, PointTable.Had.Absence),
        new("Прогулы: маршруты (по одному разу)", DeptMetric.AbsenceRoutes, 3),
        new("Брифинги (организатор)", DeptMetric.Counter, 1, PointTable.Had.BriefOrg),
        new("Дежурства", DeptMetric.DutyHours, 2),
    }, "Средний состав: 500 баллов (350 работа отдела), 1 отчёт о проверке рации (от 3 сотрудников), 3 проверки на прогулы (по одному разу каждый маршрут: Лос-Сантос, Сэнди-Шорс, Палето), 1 брифинг как организатор, 2 дежурства.\nСтарший состав и инструкторы: 2 отчёта по рации, 6 прогулов (по 2 на маршрут), 2 брифинга, 4 дежурства.\nЛимиты дежурных: ELSH 2, Сэнди-Шорс 1, Палето 1.")
    {
        SeniorRequirements = new DeptRequirement[]
        {
            new("Работа отдела", DeptMetric.DeptWork, 350),
            new("Рация: человек в отчётах (2 отчёта по 3)", DeptMetric.Counter, 6, PointTable.Had.Radio),
            new("Проверки на прогулы", DeptMetric.Counter, 6, PointTable.Had.Absence),
            new("Прогулы: маршруты (по 2 раза)", DeptMetric.AbsenceRoutes, 3, null, 2),
            new("Брифинги (организатор)", DeptMetric.Counter, 2, PointTable.Had.BriefOrg),
            new("Дежурства", DeptMetric.DutyHours, 4),
        },
    };

    static readonly DepartmentProfile Di = new(Department.DI, "DI", "Department of Internship", 500, Array.Empty<DeptRequirement>(),
        "Заготовка: цель 500 баллов. Собеседования, гос. волны и приёмки вводятся вручную. Дежурство в этом отделе 15 минут по 5 кадров.");

    static readonly DepartmentProfile Psed = new(Department.PSED, "PSED", "Psychological And Sanitary Epidemiological Department", 600, new DeptRequirement[]
    {
        new("Работа отдела (70% нормы)", DeptMetric.DeptWork, 420),
        new("Справки", DeptMetric.Certs, 70),
        new("Гос. волны", DeptMetric.GovWaves, 3),
        new("Проверки гос. структур (участие)", DeptMetric.Counter, 3, PointTable.Psed.Gov),
        new("Дни с работой (отчёт за 4 и более дня)", DeptMetric.WorkDays, 4),
    }, "Норма 600 баллов: 70% работа отдела (справки, гос. волны, проверки, реестр психбольных, дежурства), 30% прочие; не меньше 70 справок, 3 проверок гос. структур и 3 гос. волн; отчёт за 4 и более дня. Проверки, реестр и всё остальное вводятся вручную.")
    {
        // Старший состав при выполнении задач куратора от недельной нормы освобождается (регламент PSED, п. 11).
        SeniorRequirements = Array.Empty<DeptRequirement>(),
    };

    static readonly DepartmentProfile Intern = new(Department.IN, "IN", "Internship", 0, Array.Empty<DeptRequirement>(),
        "Интернатура: недельной нормы нет, вместо неё срок 7 дней на повышение до 4 ранга.");

    public static IReadOnlyList<DepartmentProfile> All { get; } = new[] { Pm, Had, Di, Psed, Intern };

    public static DepartmentProfile Get(Department d) => All.First(p => p.Dept == d);

    /// <summary>Правило дежурства по отделу и рангу; null — оставить общие настройки программы.</summary>
    public static DutyRule? DutyFor(Department d, int rank, int seniorRank) => d switch
    {
        Department.HAD or Department.PSED => rank >= seniorRank ? new DutyRule(10, 5, true) : new DutyRule(15, 5, true),
        _ => null,
    };

    /// <summary>Сколько раз за неделю нужно пройти каждый маршрут прогулов (null — отдел без такого пункта).</summary>
    public static int? RoutePerNorm(Department d, int rank, int seniorRank)
    {
        var p = Get(d);
        var reqs = rank >= seniorRank && p.SeniorRequirements != null ? p.SeniorRequirements : p.Requirements;
        return reqs.FirstOrDefault(x => x.Metric == DeptMetric.AbsenceRoutes)?.PerRoute;
    }

    /// <summary>Сколько нужно на неделе по счётчику (рация, прогулы…) для отдела и ранга; null — для этого ранга пункта нет (у старшего состава HAD нет нормы по рации).</summary>
    public static int? CounterNorm(Department d, int rank, int seniorRank, string counterId)
    {
        var p = Get(d);
        var reqs = rank >= seniorRank && p.SeniorRequirements != null ? p.SeniorRequirements : p.Requirements;
        return reqs.FirstOrDefault(x => x.Metric == DeptMetric.Counter && x.CounterId == counterId)?.Need;
    }

    /// <summary>Считает пункты нормы отдела по итогам недели (для старшего состава — свой список, если он есть).</summary>
    public static List<ChecklistItem> Evaluate(Department d, WeekReport r, int seniorRank = 10)
    {
        var list = new List<ChecklistItem>();
        var p = Get(d);
        var reqs = r.Rank >= seniorRank && p.SeniorRequirements != null ? p.SeniorRequirements : p.Requirements;
        foreach (var req in reqs)
            list.Add(new ChecklistItem(req.Title, Measure(d, req, r), req.Need));
        return list;
    }

    static double Measure(Department d, DeptRequirement req, WeekReport r)
    {
        var m = req.Metric;
        string Pmp(string tail = "") => $"act:{ActionKind.Pmp.Id}:{tail}";
        var act = r.Lines.Where(l => l.Key is { } k && k.StartsWith("act:", StringComparison.Ordinal));
        int Count(ReportLine l) => int.TryParse(l.CountText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
        switch (m)
        {
            case DeptMetric.PmpDay:
                return act.Where(l => l.Key!.StartsWith(Pmp(), StringComparison.Ordinal) && l.Key.EndsWith($":{Shift.Day}", StringComparison.Ordinal)).Sum(Count);
            case DeptMetric.PillsCity:
                return act.Where(l => l.Key == PointKeys.Action(ActionKind.Pill, Place.City, null)).Sum(Count);
            case DeptMetric.PillsSuburb:
                return act.Where(l => l.Key == PointKeys.Action(ActionKind.Pill, Place.SandyShores, null) || l.Key == PointKeys.Action(ActionKind.Pill, Place.Paleto, null)).Sum(Count);
            case DeptMetric.PmpPoints:
                return act.Where(l => l.Key!.StartsWith(Pmp(), StringComparison.Ordinal)).Sum(l => l.Sum);
            case DeptMetric.DutyHours:
                return r.DutyHours;
            case DeptMetric.Briefings:
                return r.BriefingCount;
            case DeptMetric.Counter:
                return r.Lines.Where(l => l.CounterId == req.CounterId).Sum(l => l.Count);
            case DeptMetric.AbsenceRoutes:
                return r.AbsenceRouteCounts.Count(n => n >= req.PerRoute);
            case DeptMetric.Certs:
                return act.Where(l => l.Key!.StartsWith($"act:{ActionKind.Cert.Id}:", StringComparison.Ordinal)).Sum(Count);
            case DeptMetric.GovWaves:
                return act.Where(l => l.Key!.StartsWith($"act:{ActionKind.GovWave.Id}:", StringComparison.Ordinal)).Sum(Count);
            case DeptMetric.WorkDays:
                return r.DayPoints.Count(x => x > 0);
            case DeptMetric.DeptWork when d == Department.PSED:
                return r.Lines.Where(l => l.Key is { } k && (k.StartsWith($"act:{ActionKind.Cert.Id}:", StringComparison.Ordinal)
                                                              || k.StartsWith($"act:{ActionKind.GovWave.Id}:", StringComparison.Ordinal)
                                                              || k.StartsWith("duty:", StringComparison.Ordinal))
                                          || (l.CounterId != null && PointTable.Psed.DeptWork.Contains(l.CounterId))).Sum(l => l.Sum);
            case DeptMetric.DeptWork:
                return r.Lines.Where(l => l.Key?.StartsWith("duty:", StringComparison.Ordinal) == true
                                          || (l.CounterId != null && PointTable.Had.DeptWork.Contains(l.CounterId))).Sum(l => l.Sum);
            default:
                return 0;
        }
    }
}
