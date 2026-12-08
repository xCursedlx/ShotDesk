using System.Globalization;
using System.Text;

namespace ShotDesk.Core;

/// <summary>Пункт, который считается по количеству, вводимому вручную (например, «Выговор»).</summary>
public sealed class PointCounter
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public int Points { get; set; }
}

/// <summary>Набор цен в баллах (например, «Средний состав»).</summary>
public sealed class PointProfile
{
    public string Name { get; set; } = "";
    /// <summary>Цены автоматических строк: ключ → баллы за единицу (за скриншот, за час дежурства, за брифинг).</summary>
    public Dictionary<string, int> Values { get; set; } = new();
    public List<PointCounter> Counters { get; set; } = new();

    public int ValueOf(string key) => Values.TryGetValue(key, out var v) ? v : 0;

    /// <summary>Совпадают ли цены и ручные строки (для проверки, менял ли пользователь стандартный профиль).</summary>
    public bool SameAs(PointProfile o) =>
        Name == o.Name && Values.Count == o.Values.Count && Values.All(kv => o.Values.TryGetValue(kv.Key, out var v) && v == kv.Value)
        && Counters.Count == o.Counters.Count
        && Counters.Zip(o.Counters).All(p => p.First.Id == p.Second.Id && p.First.Title == p.Second.Title && p.First.Points == p.Second.Points);

    public PointProfile Copy() => new()
    {
        Name = Name,
        Values = new Dictionary<string, int>(Values),
        Counters = Counters.Select(c => new PointCounter { Id = c.Id, Title = c.Title, Points = c.Points }).ToList(),
    };
}

/// <summary>Ключи автоматических строк таблицы баллов.</summary>
public static class PointKeys
{
    public static string Action(ActionKind k, Place p, Shift? shift) =>
        shift == null ? $"act:{k.Id}:{p}" : $"act:{k.Id}:{p}:{shift}";
    public static string Duty(Place p, Shift shift) => $"duty:{p}:{shift}";
    public const string Briefing = "briefing";
    /// <summary>Сумма баллов, вводимая вручную: то, что назначает руководство (РП-приёмы, доп. баллы).</summary>
    public const string Manual = "manual";
}

public sealed record PointRow(string Key, string Title, string Group);

public static class PointTable
{
    public const string Medium = "Средний состав";
    public const string Senior = "Старший состав";
    public const string HadMedium = "HAD · средний состав";
    public const string HadSenior = "HAD · старший состав";
    public const string PsedMedium = "PSED · средний состав";
    public const string PsedSenior = "PSED · старший состав";
    public const string DiMedium = "DI · средний состав";
    public const string DiSenior = "DI · старший состав";

    /// <summary>Строки из общей системы баллов: поставка и мероприятия у всех, проверка отработки у старшего состава.</summary>
    static IEnumerable<PointCounter> CommonRows(bool senior)
    {
        if (senior) yield return new() { Id = "otr", Title = "Проверка отработки", Points = 15 };
        yield return new() { Id = "supply", Title = "Поставка", Points = 67 };
        yield return new() { Id = "event", Title = "Мероприятие / благодарность", Points = 69 };
    }

    static PointCounter ApplicationsRow() => new() { Id = "apps", Title = "Квалификации, заявки в отдел и на должность", Points = 20 };

    /// <summary>
    /// Профили DI: действия и дежурства по общим ценам, гос. волна о наборе 40, свои строки отдела.
    /// У старшего состава ещё кадровый аудит, проверки отчётов, отработки и заявки.
    /// </summary>
    public static List<PointProfile> DiDefaults()
    {
        var baseProfiles = Defaults();
        PointProfile Make(string name, PointProfile src, bool senior)
        {
            var p = src.Copy();
            p.Name = name;
            foreach (var pl in Enum.GetValues<Place>()) p.Values[PointKeys.Action(ActionKind.GovWave, pl, null)] = 40;
            p.Counters = new()
            {
                new() { Id = "accept-ok", Title = "Собеседование успешное", Points = 20 },
                new() { Id = "accept-fail", Title = "Собеседование неуспешное", Points = 10 },
                new() { Id = "instr", Title = "Проведение инструктажа", Points = 35 },
                new() { Id = "exam", Title = "Принятие экзамена", Points = 20 },
                new() { Id = "di-apply", Title = "Проверка заявления на трудоустройство", Points = 15 },
                new() { Id = "promo", Title = "Проверка одного отчёта на повышение", Points = 15 },
            };
            if (senior)
            {
                p.Counters.Add(new() { Id = "audit", Title = "Заполнение кадрового аудита", Points = 10 });
                p.Counters.Add(new() { Id = "weekly", Title = "Проверка одного еженедельного отчёта", Points = 20 });
                p.Counters.Add(new() { Id = "dutyrep", Title = DutyReportTitle, Points = 15 });
                p.Counters.Add(ApplicationsRow());
            }
            p.Counters.AddRange(CommonRows(senior));
            return p;
        }
        return new()
        {
            Make(DiMedium, baseProfiles.First(p => p.Name == Medium), false),
            Make(DiSenior, baseProfiles.First(p => p.Name == Senior), true),
        };
    }
    const string DutyReportTitle = "Проверка отчёта о дежурстве";

    /// <summary>Ручные строки PSED: проверки гос. структур (участие и проведение) и реестр психбольных.</summary>
    public static class Psed
    {
        public const string Gov = "psed-gov", GovLead = "psed-gov-lead", Psych = "psych";
        /// <summary>Строки, входящие в «работу отдела» PSED вместе со справками, гос. волнами и дежурствами.</summary>
        public static readonly string[] DeptWork = { Gov, GovLead, Psych };
    }

    /// <summary>Идентификаторы ручных строк HAD (счётчики недели).</summary>
    public static class Had
    {
        public const string Radio = "had-radio", Absence = "had-absence", Items = "had-items", Penalty = "had-penalty",
            BriefOrg = "had-brief-org", BriefCo = "had-brief-co", Calls = "had-calls",
            PenaltyCheck = "had-penalty-check", AbsenceCheck = "had-absence-check";
        /// <summary>Строки, которые входят в «работу отдела» (350 из 500 баллов): события, брифинги, взыскания, проверки отчётов
        /// и кадровый аудит. Своих пунктов нормы у проверок нет, но в сумму работы отдела они идут.</summary>
        public static readonly string[] DeptWork = { Radio, Absence, Items, Penalty, BriefOrg, BriefCo, PenaltyCheck, AbsenceCheck, "promo", "weekly", "dutyrep", "audit" };
        /// <summary>Строки, которые считаются только по событиям и брифингам: вручную их вводить нельзя.</summary>
        public static readonly string[] EventDriven = { Radio, Absence, Items, BriefOrg, BriefCo };
    }

    /// <summary>
    /// Профили HAD: цены действий и дежурств как у PM, плюс ручные строки отдела.
    /// Рация и взыскания — за человека, прогулы — за проверку, предметы — за сотрудника, брифинг — организатор 80, соучастие 15 у среднего и 20 у старшего состава.
    /// </summary>
    public static List<PointProfile> HadDefaults()
    {
        var baseProfiles = Defaults();
        PointProfile Make(string name, PointProfile src)
        {
            var p = src.Copy();
            p.Name = name;
            var psych = p.Counters.Where(c => c.Id == "psych").ToList();
            var senior = name == HadSenior;
            p.Counters = new()
            {
                new() { Id = Had.Radio, Title = "Проверка рации (сотрудников)", Points = 10 },
                new() { Id = Had.Absence, Title = "Проверка на прогулы", Points = 50 },
                new() { Id = Had.Items, Title = "Проверка на запрещённые предметы (сотрудников)", Points = 5 },
                new() { Id = Had.Penalty, Title = "Выдача / одобрение взыскания (человек)", Points = 10 },
                new() { Id = Had.BriefOrg, Title = "Брифинг: организатор", Points = 80 },
                new() { Id = Had.BriefCo, Title = "Брифинг: соучастие в проведении", Points = senior ? 20 : 15 },
                new() { Id = Had.Calls, Title = "Обзвон (заявки в отдел и на должность)", Points = 20 },
                new() { Id = "promo", Title = "Проверка одного отчёта на повышение", Points = 15 },
                new() { Id = "weekly", Title = "Проверка одного еженедельного отчёта", Points = 20 },
                new() { Id = "dutyrep", Title = DutyReportTitle, Points = 15 },
                new() { Id = Had.PenaltyCheck, Title = "Проверка взыскания", Points = 15 },
                new() { Id = Had.AbsenceCheck, Title = "Проверка отчёта о прогулах", Points = 15 },
                new() { Id = "audit", Title = "Заполнение кадрового аудита", Points = 10 },
            };
            p.Counters.AddRange(psych);
            p.Counters.AddRange(CommonRows(senior));
            return p;
        }
        return new()
        {
            Make(HadMedium, baseProfiles.First(p => p.Name == Medium)),
            Make(HadSenior, baseProfiles.First(p => p.Name == Senior)),
        };
    }

    /// <summary>
    /// Профили PSED по «Калькулятору баллов PSED»: цены справок, таблеток, вакцин и ПМП те же, дежурство 40 и 50, гос. волна 20 (в любом месте),
    /// участие в проверке гос. структур 40, реестр психбольных 10. У старшего состава ещё проведение проверки 60, проверки отчётов, заявки.
    /// </summary>
    public static List<PointProfile> PsedDefaults()
    {
        var baseProfiles = Defaults();
        PointProfile Make(string name, PointProfile src, bool senior)
        {
            var p = src.Copy();
            p.Name = name;
            foreach (var pl in Enum.GetValues<Place>()) p.Values[PointKeys.Action(ActionKind.GovWave, pl, null)] = 20;
            var counters = new List<PointCounter>();
            if (senior)
            {
                counters.Add(new() { Id = "audit", Title = "Заполнение кадрового аудита", Points = 10 });
                counters.Add(new() { Id = "promo", Title = "Проверка одного отчёта на повышение", Points = 15 });
                counters.Add(new() { Id = "weekly", Title = "Проверка одного еженедельного отчёта", Points = 20 });
                counters.Add(new() { Id = "dutyrep", Title = "Проверка отчёта о дежурстве", Points = 15 });
                counters.Add(new() { Id = "apps", Title = "Обработка заявки в отдел / на DD", Points = 20 });
                counters.Add(new() { Id = Psed.GovLead, Title = "Проведение проверки гос. структур", Points = 60 });
            }
            counters.Add(new() { Id = Psed.Gov, Title = "Участие в проверке гос. структур", Points = 40 });
            counters.Add(new() { Id = Psed.Psych, Title = "Внесение пациента в реестр псих. больных", Points = 10 });
            counters.Add(new() { Id = "bank", Title = "Выезд на банк", Points = 30 });
            counters.AddRange(CommonRows(senior));
            p.Counters = counters;
            return p;
        }
        return new()
        {
            Make(PsedMedium, baseProfiles.First(p => p.Name == Medium), false),
            Make(PsedSenior, baseProfiles.First(p => p.Name == Senior), true),
        };
    }

    /// <summary>Профиль для отчёта: для HAD со стандартным выбранным профилем берётся профиль HAD по рангу.</summary>
    public static PointProfile? ForDepartment(Settings s)
    {
        var active = Active(s);
        if (s.Department is not (Department.HAD or Department.PSED or Department.DI) || active == null) return active;
        if (active.Name is not (Medium or Senior or HadMedium or HadSenior or PsedMedium or PsedSenior or DiMedium or DiSenior)) return active;
        bool senior = s.Rank >= s.SeniorRank;
        var name = s.Department switch
        {
            Department.HAD => senior ? HadSenior : HadMedium,
            Department.PSED => senior ? PsedSenior : PsedMedium,
            _ => senior ? DiSenior : DiMedium,
        };
        return s.PointProfiles.FirstOrDefault(p => p.Name == name) ?? active;
    }

    /// <summary>Все автоматические строки: действия × места (× смены), дежурства, брифинг.</summary>
    public static IReadOnlyList<PointRow> Rows(Settings s)
    {
        var rows = new List<PointRow>();
        foreach (var a in s.Actions)
            foreach (var p in Enum.GetValues<Place>())
            {
                if (a.SplitByShift)
                    foreach (var sh in new[] { Shift.Day, Shift.Night })
                        rows.Add(new(PointKeys.Action(a.Kind, p, sh), $"{a.Label} · {ShiftName(s, sh)} · {s.PlaceNames[p]}", a.Label));
                else
                    rows.Add(new(PointKeys.Action(a.Kind, p, null), $"{a.Label} · {s.PlaceNames[p]}", a.Label));
            }
        foreach (var sh in new[] { Shift.Day, Shift.Night })
            foreach (var p in Enum.GetValues<Place>())
                rows.Add(new(PointKeys.Duty(p, sh), $"{s.DutyLabel} (1 час) · {ShiftName(s, sh)} · {s.PlaceNames[p]}", s.DutyLabel));
        rows.Add(new(PointKeys.Briefing, $"{s.BriefingLabel}: участие / соучастие", s.BriefingLabel));
        return rows;
    }

    public static string ShiftName(Settings s, Shift sh) => sh == Shift.Day ? s.DayName : s.NightName;

    public static PointProfile? Active(Settings s) =>
        s.PointProfiles.FirstOrDefault(p => p.Name == s.ActivePointProfile) ?? s.PointProfiles.FirstOrDefault();

    /// <summary>Прежний тариф (до обновления таблиц): нужен, чтобы отличить нетронутые профили от изменённых вами.</summary>
    public static List<PointProfile> DefaultsV1()
    {
        PointProfile Make(string name, bool senior)
        {
            var p = new PointProfile { Name = name };
            void A(ActionKind k, Place pl, Shift? sh, int pts) => p.Values[PointKeys.Action(k, pl, sh)] = pts;
            A(ActionKind.Pill, Place.City, null, 1); A(ActionKind.Pill, Place.SandyShores, null, 3); A(ActionKind.Pill, Place.Paleto, null, 3);
            A(ActionKind.Vaccine, Place.City, null, 3); A(ActionKind.Vaccine, Place.SandyShores, null, 6); A(ActionKind.Vaccine, Place.Paleto, null, 6);
            A(ActionKind.Pmp, Place.City, Shift.Day, 3); A(ActionKind.Pmp, Place.SandyShores, Shift.Day, 6); A(ActionKind.Pmp, Place.Paleto, Shift.Day, 6);
            A(ActionKind.Pmp, Place.City, Shift.Night, 6); A(ActionKind.Pmp, Place.SandyShores, Shift.Night, 12); A(ActionKind.Pmp, Place.Paleto, Shift.Night, 12);
            A(ActionKind.Cert, Place.City, Shift.Day, 4); A(ActionKind.Cert, Place.SandyShores, Shift.Day, 8); A(ActionKind.Cert, Place.Paleto, Shift.Day, 8);
            A(ActionKind.Cert, Place.City, Shift.Night, 10); A(ActionKind.Cert, Place.SandyShores, Shift.Night, 11); A(ActionKind.Cert, Place.Paleto, Shift.Night, 11);
            if (senior)
            {
                foreach (var pl in Enum.GetValues<Place>()) foreach (var sh in new[] { Shift.Day, Shift.Night }) p.Values[PointKeys.Duty(pl, sh)] = 50;
                p.Values[PointKeys.Briefing] = 15;
                p.Counters = new()
                {
                    new() { Id = "audit", Title = "Заполнение кадрового аудита", Points = 10 },
                    new() { Id = "promo", Title = "Проверка одного отчёта на повышение", Points = 15 },
                    new() { Id = "weekly", Title = "Проверка одного еженедельного отчёта", Points = 10 },
                    new() { Id = "instr", Title = "Инструктаж", Points = 20 },
                    new() { Id = "warn", Title = "Выговор", Points = 10 },
                    new() { Id = "accept-ok", Title = "Принятие (успешное)", Points = 20 },
                    new() { Id = "accept-fail", Title = "Принятие (неуспешное)", Points = 10 },
                    new() { Id = "gov", Title = "Проверка гос. структур", Points = 0 },
                    new() { Id = "psych", Title = "Внесение пациента в реестр псих. больных", Points = 0 },
                    new() { Id = "wave", Title = "Гос. волна о выдаче справок", Points = 0 },
                };
            }
            else
            {
                p.Values[PointKeys.Duty(Place.City, Shift.Day)] = 10; p.Values[PointKeys.Duty(Place.SandyShores, Shift.Day)] = 15; p.Values[PointKeys.Duty(Place.Paleto, Shift.Day)] = 20;
                p.Values[PointKeys.Duty(Place.City, Shift.Night)] = 25; p.Values[PointKeys.Duty(Place.SandyShores, Shift.Night)] = 30; p.Values[PointKeys.Duty(Place.Paleto, Shift.Night)] = 40;
                p.Values[PointKeys.Briefing] = 10;
            }
            return p;
        }
        return new() { Make(Medium, false), Make(Senior, true) };
    }
    /// <summary>
    /// Тариф по таблицам «Калькулятор баллов» (средний и старший состав): дежурство — 40 и 50 баллов за час независимо от места и смены,
    /// участие или соучастие в брифинге — 20 у старшего состава (у среднего баллов не даёт), добавлено «Внесение пациента в реестр псих. больных».
    /// </summary>
    public static List<PointProfile> Defaults()
    {
        PointProfile Make(string name, bool senior)
        {
            var p = new PointProfile { Name = name };
            void A(ActionKind k, Place pl, Shift? sh, int pts) => p.Values[PointKeys.Action(k, pl, sh)] = pts;
            A(ActionKind.Pill, Place.City, null, 1); A(ActionKind.Pill, Place.SandyShores, null, 3); A(ActionKind.Pill, Place.Paleto, null, 3);
            A(ActionKind.Vaccine, Place.City, null, 3); A(ActionKind.Vaccine, Place.SandyShores, null, 6); A(ActionKind.Vaccine, Place.Paleto, null, 6);
            A(ActionKind.Pmp, Place.City, Shift.Day, 3); A(ActionKind.Pmp, Place.SandyShores, Shift.Day, 6); A(ActionKind.Pmp, Place.Paleto, Shift.Day, 6);
            A(ActionKind.Pmp, Place.City, Shift.Night, 6); A(ActionKind.Pmp, Place.SandyShores, Shift.Night, 12); A(ActionKind.Pmp, Place.Paleto, Shift.Night, 12);
            A(ActionKind.Cert, Place.City, Shift.Day, 4); A(ActionKind.Cert, Place.SandyShores, Shift.Day, 8); A(ActionKind.Cert, Place.Paleto, Shift.Day, 8);
            A(ActionKind.Cert, Place.City, Shift.Night, 10); A(ActionKind.Cert, Place.SandyShores, Shift.Night, 11); A(ActionKind.Cert, Place.Paleto, Shift.Night, 11);
            foreach (var pl in Enum.GetValues<Place>())
                foreach (var sh in new[] { Shift.Day, Shift.Night })
                    p.Values[PointKeys.Duty(pl, sh)] = senior ? 50 : 40;
            p.Values[PointKeys.Briefing] = senior ? 20 : 0;
            p.Counters = senior
                ? new()
                {
                    new() { Id = "audit", Title = "Заполнение кадрового аудита", Points = 10 },
                    new() { Id = "promo", Title = "Проверка одного отчёта на повышение", Points = 15 },
                    new() { Id = "weekly", Title = "Проверка одного еженедельного отчёта", Points = 20 },
                    new() { Id = "dutyrep", Title = DutyReportTitle, Points = 15 },
                    ApplicationsRow(),
                    new() { Id = "psych", Title = "Внесение пациента в реестр псих. больных", Points = 10 },
                }
                : new() { new() { Id = "psych", Title = "Внесение пациента в реестр псих. больных", Points = 10 } };
            p.Counters.AddRange(CommonRows(senior));
            return p;
        }
        return new() { Make(Medium, false), Make(Senior, true) };
    }
}

/// <summary>Что набрано за день: вид деятельности, сколько раз и сколько баллов.</summary>
public sealed record DayItem(string Title, int Count, int Points, string? Key = null);

public sealed record ReportLine(string Section, string Title, string CountText, int Each, int Sum, string? CounterId = null, int Count = 0, string? Key = null, int Auto = 0);

/// <summary>Итог недели: сколько сделано и сколько это баллов.</summary>
public sealed class WeekReport
{
    public string Week { get; init; } = "";
    public string ProfileName { get; init; } = "";
    public int Rank { get; init; }
    public List<ReportLine> Lines { get; } = new();
    public int ManualSum { get; set; }
    public int ReviewCount { get; set; }
    /// <summary>Часы дежурств и число брифингов за неделю (для нормы отдела).</summary>
    public double DutyHours { get; set; }
    public int BriefingCount { get; set; }
    /// <summary>Сколько разных маршрутов прогулов пройдено за неделю (HAD).</summary>
    /// <summary>Сколько проверок на прогулы за неделю пройдено на каждом маршруте (индекс — HadRoute).</summary>
    public int[] AbsenceRouteCounts { get; set; } = new int[3];
    /// <summary>Отдел и пункты его нормы с результатом (пусто, если у отдела нет автоматических пунктов).</summary>
    public string DepartmentCode { get; set; } = "";
    public List<ChecklistItem> Checklist { get; } = new();
    /// <summary>Понедельник этой недели (пусто, если имя папки не разобралось).</summary>
    public DateTime? Monday { get; set; }
    /// <summary>Баллы по дням недели (пн–вс) из того, что считается само: скриншоты, дежурства, брифинги.</summary>
    public int[] DayPoints { get; } = new int[7];
    /// <summary>Из чего сложились баллы каждого дня (пн–вс), по записям: скриншоты, дежурства, события и брифинги.</summary>
    public List<DayItem>[] DayItems { get; } = Enumerable.Range(0, 7).Select(_ => new List<DayItem>()).ToArray();
    /// <summary>Баллы, чья дата не попала в эту неделю (кадр с чужой датой в имени, например перенесённый из другой недели).</summary>
    public List<DayItem> OutsideItems { get; } = new();
    public int Total => Lines.Sum(l => l.Sum) + ManualSum;

    static string Plural(int n, string one, string few, string many)
    {
        var m100 = n % 100; var m10 = n % 10;
        return m100 is >= 11 and <= 14 ? many : m10 == 1 ? one : m10 is >= 2 and <= 4 ? few : many;
    }

    /// <summary>Текст отчёта для буфера обмена или файла; строки без результата не включаются.</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Отчёт за неделю {Week.Replace('_', '–')} · ранг {Rank} · {ProfileName}");
        sb.AppendLine();
        string? section = null;
        foreach (var l in Lines.Where(l => l.Sum != 0 || l.Count != 0))
        {
            if (l.Section != section) { section = l.Section; sb.AppendLine(section + ":"); }
            sb.AppendLine($"  {l.Title}: {l.CountText} × {l.Each} = {l.Sum}");
        }
        if (ManualSum != 0) { sb.AppendLine("Прочее:"); sb.AppendLine($"  Дополнительные баллы: {ManualSum}"); }
        if (Checklist.Count > 0)
        {
            sb.AppendLine($"Норма отдела {DepartmentCode}:");
            foreach (var c in Checklist) sb.AppendLine($"  {(c.Done ? "выполнено" : "не хватает")} · {c.Title}: {c.Text}");
        }
        sb.AppendLine();
        sb.AppendLine($"ИТОГО: {Total} {Plural(Total, "балл", "балла", "баллов")}");
        if (ReviewCount > 0)
            sb.AppendLine($"Не учтено (в папке «На проверку»): {ReviewCount} {Plural(ReviewCount, "кадр", "кадра", "кадров")}");
        return sb.ToString().TrimEnd();
    }
}

public static class WeekReportBuilder
{
    /// <summary>Цена строки-счётчика (рация, прогулы, брифинги HAD): они хранятся в Counters, а не в Values.</summary>
    static int CounterPoints(PointProfile p, string id) => p.Counters.FirstOrDefault(c => c.Id == id)?.Points ?? 0;

    static string CounterTitle(PointProfile p, string id) => p.Counters.FirstOrDefault(c => c.Id == id)?.Title ?? id;

    static string Hours(double h) => h.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ',') + " ч";

    public static WeekReport Build(Settings s, PointProfile profile, string week, ScheduleData schedule, AppState state, DateTime nowMsk)
    {
        var report = new WeekReport { Week = week, ProfileName = profile.Name, Rank = s.Rank };
        var monday = MondayOfWeek(week, nowMsk);
        report.Monday = monday;
        var perDay = new double[7];
        // Кадр с датой вне недели (старое имя, перенос из другой недели) пробуем отнести по времени файла; иначе он идёт в «Др.» (вне дат недели).
        void AddDay(DateTime when, double points, string title, int count = 1, string? key = null, DateTime? alt = null)
        {
            if (points <= 0) return;
            var item = new DayItem(title, count, (int)Math.Round(points, MidpointRounding.AwayFromZero), key);
            int? DayOf(DateTime t) => monday is { } m0 && (t.Date - m0.Date).Days is >= 0 and < 7 and var d ? d : null;
            // Папка недели переключается кнопкой «Новая неделя» раньше понедельника: кадры вечера воскресенья (и субботы) лежат уже в новой неделе, их место на понедельнике.
            int? Edge(DateTime t) => monday is { } m1 ? ((t.Date - m1.Date).Days switch { -2 or -1 => 0, 7 => 6, _ => (int?)null }) : null;
            var day = DayOf(when) ?? Edge(when) ?? (alt is { } a ? DayOf(a) : null);
            if (day is { } i) { perDay[i] += points; report.DayItems[i].Add(item); }
            else report.OutsideItems.Add(item);
        }
        var rows = PointTable.Rows(s);
        string RowTitle(string key) => rows.FirstOrDefault(r => r.Key == key)?.Title ?? key;
        var weekDir = Path.Combine(s.RootFolder, week);

        // Скриншоты действий
        var counts = new Dictionary<string, int>();
        int review = 0;
        if (Directory.Exists(weekDir))
        {
            foreach (var f in Directory.EnumerateFiles(weekDir, "*.png", SearchOption.AllDirectories))
            {
                var m = ShotMetaReader.Read(s.RootFolder, f, s);
                if (m.Kind == ShotKind.Review) { review++; continue; }
                if (m.Kind != ShotKind.Action || m.Action is not { } act || m.Place is not { } place) continue;
                if (!s.IsActionShown(act)) continue;   // гос. волна: кадры могли остаться с прежнего отдела
                Shift? sh = s.SplitsByShift(act) ? m.FolderShift ?? TimeRules.ShiftOf(m.Time ?? MoveService.FileTimeMsk(f), s, s.Rank, act) : null;
                var key = PointKeys.Action(act, place, sh);
                counts[key] = counts.GetValueOrDefault(key) + 1;
                AddDay(m.Time ?? MoveService.FileTimeMsk(f), profile.ValueOf(key), RowTitle(key), 1, key, MoveService.FileTimeMsk(f));
            }
        }
        report.ReviewCount = review;

        foreach (var r in rows.Where(r => r.Key.StartsWith("act:")))
        {
            if (!counts.TryGetValue(r.Key, out var n)) continue;
            var each = profile.ValueOf(r.Key);
            report.Lines.Add(new ReportLine(r.Group, r.Title, n.ToString(CultureInfo.InvariantCulture), each, n * each, Key: r.Key));
        }

        // Дежурства: каждое начатое дежурство = 1 час, независимо от длины и пауз
        var hours = new Dictionary<string, double>();
        foreach (var d in schedule.Duties.Where(d => d.Week == week && d.StartMsk <= nowMsk))
        {
            var key = PointKeys.Duty(d.Place, TimeRules.ShiftOf(d.StartMsk, s));
            hours[key] = hours.GetValueOrDefault(key) + 1.0;
            AddDay(d.StartMsk, profile.ValueOf(key), RowTitle(key), 1, key);
        }
        report.DutyHours = Math.Round(hours.Values.Sum(), 2);
        foreach (var r in rows.Where(r => r.Key.StartsWith("duty:")))
        {
            if (!hours.TryGetValue(r.Key, out var h)) continue;
            h = Math.Round(h, 2);
            var each = profile.ValueOf(r.Key);
            report.Lines.Add(new ReportLine(r.Group, r.Title, Hours(h), each, (int)Math.Round(h * each, MidpointRounding.AwayFromZero), Key: r.Key));
        }

        // Брифинги. У HAD баллы за них считаются по роли в строках событий (организатор / соучастие), общая строка не нужна: иначе они посчитались бы дважды.
        bool had = s.Department == Department.HAD;
        if (!had)
            foreach (var b in schedule.Briefings.Where(b => b.Week == week && b.StartMsk <= nowMsk))
                AddDay(b.StartMsk, profile.ValueOf(PointKeys.Briefing), s.BriefingLabel);
        var br = schedule.Briefings.Count(b => b.Week == week && b.StartMsk <= nowMsk);
        report.BriefingCount = br;
        if (!had && br > 0 && profile.ValueOf(PointKeys.Briefing) > 0)
        {
            var each = profile.ValueOf(PointKeys.Briefing);
            report.Lines.Add(new ReportLine(s.BriefingLabel, $"{s.BriefingLabel}: участие / соучастие", br.ToString(CultureInfo.InvariantCulture), each, br * each, Key: PointKeys.Briefing));
        }

        // Вводимое вручную; строки HAD пополняются сами по событиям и брифингам (ручной ввод к ним добавляется)
        foreach (var c in profile.Counters)
        {
            var manual = state.GetManual(week, c.Id);
            var auto = s.Department == Department.HAD ? HadAutoCount(schedule, week, nowMsk, c.Id)
                       : s.Department == Department.PSED && c.Id == PointTable.Psed.Gov ? PsedChecks.AttendedCount(schedule.PsedChecks.Where(x => x.Date <= nowMsk), week) : 0;
            var driven = had && PointTable.Had.EventDriven.Contains(c.Id);
            var n = driven ? auto : manual + auto;   // события и брифинги HAD вручную не вводятся
            report.Lines.Add(new ReportLine(auto > 0 ? (s.Department == Department.PSED ? "Проверки PSED" : "События HAD") : "Вручную", c.Title, n.ToString(CultureInfo.InvariantCulture), c.Points, n * c.Points, c.Id, n, Auto: auto));
        }
        // Столбики по дням: события и брифинги HAD приходятся на день начала
        if (had)
        {
            foreach (var e in schedule.HadEvents.Where(e => e.Week == week && e.StartMsk <= nowMsk))
            {
                var id = e.Kind switch { HadKind.Radio => PointTable.Had.Radio, HadKind.Absence => PointTable.Had.Absence, _ => PointTable.Had.Items };
                AddDay(e.StartMsk, HadRules.Units(e) * CounterPoints(profile, id), CounterTitle(profile, id), HadRules.Units(e));
            }
            foreach (var b in schedule.Briefings.Where(b => b.Week == week && b.StartMsk <= nowMsk && b.Role != BriefingRole.None))
                {
                var bid = b.Role == BriefingRole.Organizer ? PointTable.Had.BriefOrg : PointTable.Had.BriefCo;
                AddDay(b.StartMsk, CounterPoints(profile, bid), CounterTitle(profile, bid));
            }
        }
        if (s.Department == Department.PSED)
            foreach (var c in schedule.PsedChecks.Where(c => c.Attended && c.Date <= nowMsk && TimeRules.WeekFolder(c.Date) == week))
                AddDay(c.Date, CounterPoints(profile, PointTable.Psed.Gov), CounterTitle(profile, PointTable.Psed.Gov));
        report.ManualSum = state.GetManual(week, PointKeys.Manual);
        report.DepartmentCode = DepartmentProfiles.Get(s.Department).Code;
        if (had) report.AbsenceRouteCounts = HadRules.AbsenceRouteCounts(schedule.HadEvents, week, nowMsk);
        for (int i = 0; i < 7; i++) report.DayPoints[i] = (int)Math.Round(perDay[i], MidpointRounding.AwayFromZero);
        report.Checklist.AddRange(DepartmentProfiles.Evaluate(s.Department, report, s.SeniorRank));
        return report;
    }

    /// <summary>Сколько единиц строки HAD набрано событиями недели: проверенные люди, маршруты, брифинги по роли.</summary>
    public static int HadAutoCount(ScheduleData schedule, string week, DateTime nowMsk, string counterId)
    {
        int Units(HadKind k) => schedule.HadEvents.Where(e => e.Week == week && e.Kind == k && e.StartMsk <= nowMsk).Sum(HadRules.Units);
        int Briefs(BriefingRole r) => schedule.Briefings.Count(b => b.Week == week && b.Role == r && b.StartMsk <= nowMsk);
        return counterId switch
        {
            PointTable.Had.Radio => Units(HadKind.Radio),
            PointTable.Had.Absence => Units(HadKind.Absence),
            PointTable.Had.Items => Units(HadKind.Items),
            PointTable.Had.BriefOrg => Briefs(BriefingRole.Organizer),
            PointTable.Had.BriefCo => Briefs(BriefingRole.Participant) + Briefs(BriefingRole.Attendee),
            _ => 0,
        };
    }

    /// <summary>Понедельник недели по имени папки «12.10_18.10»; год берётся из текущей даты.</summary>
    public static DateTime? MondayOfWeek(string week, DateTime nowMsk)
    {
        var parts = week.Split('_')[0].Split('.');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var d) || !int.TryParse(parts[1], out var mo)) return null;
        try
        {
            var cand = new DateTime(nowMsk.Year, mo, d);
            if (cand > nowMsk.AddDays(7)) cand = cand.AddYears(-1);
            return cand;
        }
        catch { return null; }
    }
}

/// <summary>Цель по баллам на неделю: доля выполнения и подпись. Цель 0 выключает показ.</summary>
public static class PointsGoal
{
    public static (double Fraction, string Text, bool Reached) Describe(int total, int goal)
    {
        if (goal <= 0) return (0, "", false);
        var f = Math.Clamp((double)total / goal, 0, 1);
        return total >= goal
            ? (1, total == goal ? $"Цель {goal} выполнена" : $"Цель {goal} выполнена · +{total - goal}", true)
            : (f, $"Цель {goal} · осталось {goal - total}", false);
    }
}
