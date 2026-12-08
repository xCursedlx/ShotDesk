using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Пункт нормы отдела: «Таблетки в городе — 28 из 40».</summary>
public sealed class ChecklistVM
{
    public const double BarMax = 150;
    public ChecklistVM(ChecklistItem c) { Title = c.Title; Text = c.Text; Done = c.Done; Mark = c.Done ? "✓" : "○"; BarWidth = Math.Round(c.Fraction * BarMax); }
    public double BarWidth { get; }
    public string Title { get; }
    public string Text { get; }
    public bool Done { get; }
    public string Mark { get; }
    public override string ToString() => string.IsNullOrEmpty(Text) ? Title : Title + ": " + Text;
}

public sealed class ReportLineVM
{
    public ReportLineVM(ReportLine l, int hue = 0, double fraction = 0)
    { Section = l.Section; Title = l.Title; CountText = l.CountText; Each = l.Each; Sum = l.Sum; HueIndex = hue;
      _unpriced = l.Each == 0 && l.Key?.StartsWith($"act:{ActionKind.GovWave.Id}:", StringComparison.Ordinal) == true; BarFraction = Math.Clamp(fraction, 0, 1); BarWidth = Math.Round(BarFraction * BarMax); }
    public double BarFraction { get; }
    public const double BarMax = 260;
    public int HueIndex { get; }
    public double BarWidth { get; }
    public string Section { get; }
    public string Title { get; }
    public string CountText { get; }
    public int Each { get; }
    public int Sum { get; }
    readonly bool _unpriced;
    /// <summary>У DI гос. волна по умолчанию без цены: «× 0» выглядело бы как ошибка.</summary>
    public string Detail => _unpriced ? $"{CountText} · без баллов" : $"{CountText} × {Each}";
}

/// <summary>Раздел отчёта: «Скриншоты», «Дежурства и брифинги».</summary>
public sealed class ReportSectionVM
{
    public ReportSectionVM(string title, List<ReportLineVM> lines) { Title = title.ToUpperInvariant(); Lines = lines; }
    public string Title { get; }
    public List<ReportLineVM> Lines { get; }
}

/// <summary>Строка разбора дня: «ПМП · День · Город — 12 × 3 = 36».</summary>
public sealed class DayItemVM
{
    public DayItemVM(DayItem i, int hue, double fraction)
    { Title = i.Title; Count = i.Count; Points = i.Points; HueIndex = hue; BarFraction = Math.Clamp(fraction, 0, 1); }
    public string Title { get; }
    public int Count { get; }
    public int Points { get; }
    public int HueIndex { get; }
    public double BarFraction { get; }
    /// <summary>Как в полном отчёте: «12 × 3» (сколько раз × цена одного).</summary>
    public string Detail => $"{Count} × {Points / Math.Max(1, Count)}";
}

/// <summary>Столбик баллов за день в отчёте.</summary>
public sealed class DayBarVM : ObservableObject
{
    bool _selected;
    readonly string? _hint;
    public DayBarVM(string day, string date, int points, double height, bool today, bool isMax, ICommand? select = null, string? hint = null)
    { Day = day; Date = date; Points = points; Height = height; IsToday = today; IsMax = isMax; SelectCommand = select ?? new RelayCommand(() => { }); _hint = hint; }
    /// <summary>Нажатие на столбик: показать, из чего сложились баллы этого дня.</summary>
    public ICommand SelectCommand { get; }
    public override string ToString() => $"{Day} {Date}: {Points}";
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public string Day { get; }
    public string Date { get; }
    public int Points { get; }
    public double Height { get; }
    public bool IsToday { get; }
    public bool IsMax { get; }
    public string PointsText => Points > 0 ? Points.ToString(CultureInfo.InvariantCulture) : "";
    public string Tooltip => _hint ?? $"{Day} {Date}: {Points}";
}

/// <summary>Строка, которую вводят вручную: «сколько раз».</summary>
public sealed class CounterInputVM : ObservableObject
{
    readonly Action _changed;
    int _count;
    public override string ToString() => Title;
    public CounterInputVM(string id, string title, int points, int count, Action changed)
    {
        Id = id; Title = title; Points = points; _count = count; _changed = changed;
        IncCommand = new RelayCommand(() => Count++);
        DecCommand = new RelayCommand(() => Count--);
    }
    public ICommand IncCommand { get; }
    public ICommand DecCommand { get; }
    public string Id { get; }
    public string Title { get; }
    public int Points { get; }
    public int Count
    {
        get => _count;
        set { if (Set(ref _count, Math.Clamp(value, 0, MaxCount))) { Raise(nameof(Sum)); _changed(); } }
    }
    public int Sum => _count * Points;
    /// <summary>Верхний предел ввода: иначе сумма могла бы переполнить int.</summary>
    public const int MaxCount = 100000;
}

public sealed class ReportVM : ObservableObject
{
    readonly Settings _s;
    readonly AppState _state;
    readonly string _statePath;
    readonly ScheduleStore? _schedule;
    readonly Func<DateTime> _now;
    string _week = "", _profile = "";
    int _manualSum;
    string _total = "", _text = "", _reviewNote = "", _info = "";
    bool _loading;

    public ReportVM(Settings s, AppState state, string statePath, ScheduleStore? schedule, Func<DateTime> now)
    {
        _s = s; _state = state; _statePath = statePath; _schedule = schedule; _now = now;
        var current = TimeRules.WeekFolder(now(), state.ForcedMonday);
        var names = new List<string> { current };
        try
        {
            if (Directory.Exists(s.RootFolder))
                names.AddRange(Directory.EnumerateDirectories(s.RootFolder).Select(Path.GetFileName).Where(n => n != null && LibraryScanner.IsWeekFolder(n!))!);
        }
        catch (Exception ex) { AppLog.Write("Отчёт: список недель: " + ex.Message); }   // корень недоступен: остаются недели из расписания
        if (schedule != null) names.AddRange(schedule.Data.Duties.Select(d => d.Week).Concat(schedule.Data.Briefings.Select(b => b.Week)));
        Weeks = names.Where(n => !string.IsNullOrEmpty(n)).Distinct().OrderBy(n => n == current ? 0 : 1)
            .ThenByDescending(n => SortKey(n)).Select(n => new Choice<string>(LibraryScanner.WeekTitle(System.IO.Path.Combine(s.RootFolder, n), now().Year) + (n == current ? " (текущая)" : ""), n)).ToList();
        var visible = s.PointProfiles.Where(p => ProfileVisible(s, p)).ToList();
        if (visible.Count == 0) visible = s.PointProfiles.ToList();
        Profiles = visible.Select(p => p.Name).ToList();
        ProfileChoices = visible.Select(p => new Choice<string>(p.Name.Replace(" состав", ""), p.Name)).ToList();
        _profile = PointTable.ForDepartment(s)?.Name ?? "";
        if (!Profiles.Contains(_profile)) _profile = Profiles.FirstOrDefault() ?? "";
        _week = current;

        CopyCommand = new RelayCommand(() => { CopyRequested?.Invoke(_text); Info = "Отчёт скопирован."; });
        SaveFileCommand = new RelayCommand(() => SaveRequested?.Invoke(_text, $"Отчёт {_week.Replace('_', '-')}.txt"));
        RefreshCommand = new RelayCommand(Recalculate);
        CloseCommand = new RelayCommand(() => Closed?.Invoke());
        OpenReviewCommand = new RelayCommand(() => OpenReviewRequested?.Invoke());
        Rebuild();
    }

    /// <summary>Профили HAD показываются только у отдела HAD, стандартные профили PM — у остальных (свои профили видны всегда).</summary>
    public static bool ProfileVisible(Settings s, PointProfile p)
    {
        bool had = p.Name is PointTable.HadMedium or PointTable.HadSenior;
        bool psed = p.Name is PointTable.PsedMedium or PointTable.PsedSenior;
        bool di = p.Name is PointTable.DiMedium or PointTable.DiSenior;
        bool std = p.Name is PointTable.Medium or PointTable.Senior;
        return s.Department switch
        {
            Department.HAD => !std && !psed && !di,
            Department.PSED => !std && !had && !di,
            Department.DI => !std && !had && !psed,
            _ => !had && !psed && !di,
        };
    }

    // Порядок недель: сначала по месяцу, затем по дню начала (убывание).
    static int SortKey(string w)
    {
        var p = w.Split('_')[0].Split('.');
        return p.Length == 2 && int.TryParse(p[0], out var d) && int.TryParse(p[1], out var m) ? m * 100 + d : 0;
    }

    public IReadOnlyList<Choice<string>> Weeks { get; }
    public IReadOnlyList<string> Profiles { get; }
    public IReadOnlyList<Choice<string>> ProfileChoices { get; }
    public ObservableCollection<ReportSectionVM> Sections { get; } = new();
    string _manualTotal = "0", _reviewShort = "";
    public string ManualTotal { get => _manualTotal; private set => Set(ref _manualTotal, value); }
    public string ReviewShort { get => _reviewShort; private set => Set(ref _reviewShort, value); }
    public ICommand OpenReviewCommand { get; }
    public event Action? OpenReviewRequested;
    public ObservableCollection<ReportLineVM> Lines { get; } = new();
    public ObservableCollection<ChecklistVM> Checklist { get; } = new();
    public bool HasChecklist => Checklist.Count > 0;
    string _checklistTitle = "";
    public string ChecklistTitle { get => _checklistTitle; private set => Set(ref _checklistTitle, value); }
    public ObservableCollection<CounterInputVM> Counters { get; } = new();
    public ObservableCollection<DayBarVM> DayBars { get; } = new();

    // ── разбор дня: нажали на столбик — справа показано, за что набраны баллы дня; «Весь отчёт» (или повторное нажатие) возвращает полный отчёт ──
    static readonly string[] DayNamesFull = { "Понедельник", "Вторник", "Среда", "Четверг", "Пятница", "Суббота", "Воскресенье" };
    const int OutsideDay = 7;
    int _selDay = -1;
    List<DayItem>[] _dayItems = Enumerable.Range(0, 8).Select(_ => new List<DayItem>()).ToArray();
    string _dayHeader = "";
    public ObservableCollection<DayItemVM> DayRows { get; } = new();
    public bool IsDayView => _selDay >= 0;
    public bool IsFullView => _selDay < 0;
    public string DayHeader { get => _dayHeader; private set => Set(ref _dayHeader, value); }
    public bool HasDayRows => DayRows.Count > 0;
    public bool NoDayRows => DayRows.Count == 0;
    public string DayNote => _selDay == OutsideDay
        ? "У этих кадров дата в имени файла и время файла вне дней этой недели, поэтому день определить нельзя. В итог они входят."
        : _manualSum + Counters.Sum(c => c.Sum) > 0
            ? "Введённое вручную (выдача взысканий, обзвон, проверки отчётов и т. п.) к дням не привязано: оно есть только в полном отчёте." : "";
    public ICommand BackToFullCommand => new RelayCommand(() => SelectDay(-1));

    void SelectDay(int i)
    {
        _selDay = i == _selDay ? -1 : i;
        UpdateDayView();
    }

    void UpdateDayView()
    {
        for (int d = 0; d < DayBars.Count; d++) DayBars[d].IsSelected = d == _selDay;
        DayRows.Clear();
        if (_selDay >= 0)
        {
            var groups = _dayItems[_selDay].GroupBy(x => x.Title)
                .Select(g => new DayItem(g.Key, g.Sum(x => x.Count), g.Sum(x => x.Points), g.First().Key))
                .OrderByDescending(x => x.Points).ToList();
            var max = Math.Max(1, groups.Count == 0 ? 1 : groups.Max(x => x.Points));
            foreach (var g in groups) DayRows.Add(new DayItemVM(g, HueOfKey(g.Key), (double)g.Points / max));
            var sum = groups.Sum(x => x.Points);
            DayHeader = _selDay == OutsideDay
                ? $"Без привязки к дню · {sum} б."
                : $"{DayNamesFull[_selDay]} {DayBars[_selDay].Date} · {sum} б.";
        }
        Raise(nameof(IsDayView)); Raise(nameof(IsFullView)); Raise(nameof(HasDayRows)); Raise(nameof(NoDayRows)); Raise(nameof(DayNote));
    }
    public bool HasLines => Lines.Count > 0;
    public bool NoLines => Lines.Count == 0;
    public bool HasCounters => Counters.Count > 0;

    public string SelectedWeek { get => _week; set { if (Set(ref _week, value)) Rebuild(); } }
    public string SelectedProfile { get => _profile; set { if (Set(ref _profile, value)) Rebuild(); } }
    public int ManualSum
    {
        get => _manualSum;
        set
        {
            if (!Set(ref _manualSum, Math.Max(0, value)) || _loading) return;
            _state.SetManual(_week, PointKeys.Manual, _manualSum); Persist(); Recalculate();
        }
    }
    public string Total { get => _total; private set => Set(ref _total, value); }

    string _goalText = ""; double _goalFraction; bool _goalReached;
    /// <summary>Подпись цели: «Цель 500 · осталось 120» (пусто, если цель выключена).</summary>
    public string GoalText { get => _goalText; private set { if (Set(ref _goalText, value)) Raise(nameof(HasGoal)); } }
    public double GoalFraction { get => _goalFraction; private set => Set(ref _goalFraction, value); }
    public bool GoalReached { get => _goalReached; private set => Set(ref _goalReached, value); }
    public bool HasGoal => _goalText.Length > 0;
    public string Text { get => _text; private set => Set(ref _text, value); }
    public string ReviewNote { get => _reviewNote; private set { if (Set(ref _reviewNote, value)) Raise(nameof(HasReviewNote)); } }
    public bool HasReviewNote => _reviewNote.Length > 0;
    public string Info { get => _info; private set => Set(ref _info, value); }

    public ICommand CopyCommand { get; }
    public ICommand SaveFileCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand CloseCommand { get; }
    public event Action<string>? CopyRequested;
    public event Action<string, string>? SaveRequested;
    public event Action? Closed;

    PointProfile CurrentProfile => _s.PointProfiles.FirstOrDefault(p => p.Name == _profile) ?? PointTable.Active(_s) ?? new PointProfile();

    WeekReport Build() => WeekReportBuilder.Build(_s, CurrentProfile, _week, _schedule?.Data ?? new ScheduleData(), _state, _now());

    // Смена недели или профиля: строки ввода создаются заново.
    void Rebuild()
    {
        _loading = true;
        try
        {
            Counters.Clear();
            foreach (var c in CurrentProfile.Counters.Where(c => !(_s.Department == Department.HAD && PointTable.Had.EventDriven.Contains(c.Id))))
                Counters.Add(new CounterInputVM(c.Id, c.Title, c.Points, _state.GetManual(_week, c.Id), OnCounterEdited));
            _manualSum = _state.GetManual(_week, PointKeys.Manual); Raise(nameof(ManualSum));
            Raise(nameof(HasCounters));
        }
        finally { _loading = false; }
        Recalculate();
    }

    void OnCounterEdited()
    {
        if (_loading) return;
        foreach (var c in Counters) _state.SetManual(_week, c.Id, c.Count);
        Persist();
        Recalculate();
    }

    /// <summary>Пауза перед записью ручных баллов, мс (0 — сразу). Быстрые нажатия «+» пишутся одной записью.</summary>
    public int PersistDelayMs { get; set; }
    readonly SynchronizationContext? _ctx = SynchronizationContext.Current;
    System.Threading.Timer? _timer;
    bool _dirty;
    string _persistWarning = "";

    void Persist()
    {
        if (PersistDelayMs <= 0) { WriteNow(); return; }
        _dirty = true;
        _timer?.Dispose();
        _timer = new System.Threading.Timer(_ =>
        {
            if (_ctx != null) _ctx.Post(_ => FlushPending(), null); else FlushPending();
        }, null, PersistDelayMs, System.Threading.Timeout.Infinite);
    }

    /// <summary>Записать отложенные ручные баллы сейчас (при закрытии отчёта).</summary>
    public void FlushPending()
    {
        _timer?.Dispose(); _timer = null;
        if (!_dirty) return;
        _dirty = false;
        WriteNow();
        Info = _persistWarning;
    }

    void WriteNow()
    {
        try { _state.Save(_statePath); _persistWarning = ""; }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось сохранить ручные баллы: " + ex.Message);
            _persistWarning = "Не удалось сохранить введённые баллы: " + ex.Message;
        }
    }

    static string FramesWord(int n)
    {
        var m100 = n % 100; var m10 = n % 10;
        return m100 is >= 11 and <= 14 ? "кадров" : m10 == 1 ? "кадр" : m10 is >= 2 and <= 4 ? "кадра" : "кадров";
    }

    int HueOfLine(ReportLine l) => HueOfKey(l.Key);

    int HueOfKey(string? key)
    {
        if (key is { } k && k.StartsWith("act:"))
        {
            var parts = k.Split(':');
            if (parts.Length > 1) return Math.Max(0, ActionPalette.HueOf(_s, new ActionKind(parts[1])));
        }
        return 0;
    }

    static readonly string[] DayNames = { "Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс" };

    void BuildBars(WeekReport r)
    {
        DayBars.Clear();
        var outside = r.OutsideItems.Sum(x => x.Points);
        var max = Math.Max(1, Math.Max(r.DayPoints.Max(), outside));
        var today = _now().Date;
        for (int i = 0; i < 7; i++)
        {
            var date = r.Monday?.AddDays(i);
            var pts = r.DayPoints[i];
            var h = pts <= 0 ? 4 : 10 + 86.0 * pts / max;
            var idx = i;
            DayBars.Add(new DayBarVM(DayNames[i], date?.ToString("dd.MM", CultureInfo.InvariantCulture) ?? "", pts, h,
                date?.Date == today, pts > 0 && pts == r.DayPoints.Max(), new RelayCommand(() => SelectDay(idx))));
        }
        for (int i = 0; i < 7; i++) _dayItems[i] = r.DayItems[i];
        _dayItems[OutsideDay] = r.OutsideItems;
        if (outside > 0)
            DayBars.Add(new DayBarVM("Др.", "", outside, 10 + 86.0 * outside / max, false, false,
                new RelayCommand(() => SelectDay(OutsideDay)), $"Др.: {outside} б. — кадры, у которых день определить нельзя (дата в имени вне этой недели)"));
        if (_selDay == OutsideDay && outside == 0) _selDay = -1;
        UpdateDayView();
        Raise(nameof(HasBars));
    }

    public bool HasBars => DayBars.Any(b => b.Points > 0);

    void Recalculate()
    {
        var r = Build();
        Lines.Clear();
        var auto = r.Lines.Where(l => l.CounterId == null || l.Auto > 0).ToList();
        var maxSum = Math.Max(1, auto.Count == 0 ? 1 : auto.Max(l => l.Sum));
        var vms = auto.Select(l => new ReportLineVM(l, HueOfLine(l), (double)l.Sum / maxSum)).ToList();
        foreach (var l in vms) Lines.Add(l);
        Sections.Clear();
        var shots = vms.Where((_, i) => auto[i].Key?.StartsWith("act:") == true).ToList();
        var rest = vms.Where((_, i) => auto[i].Key?.StartsWith("act:") != true).ToList();
        if (shots.Count > 0) Sections.Add(new ReportSectionVM("Скриншоты", shots));
        if (rest.Count > 0) Sections.Add(new ReportSectionVM("Дежурства и брифинги", rest));
        ManualTotal = (Counters.Sum(c => c.Sum) + _manualSum).ToString(CultureInfo.InvariantCulture);
        ReviewShort = r.ReviewCount > 0 ? $"{r.ReviewCount} {FramesWord(r.ReviewCount)} не учтено · разобрать" : "";
        Raise(nameof(HasReviewNote));
        Raise(nameof(HasLines)); Raise(nameof(NoLines));
        var t = r.Total;
        Total = $"{t.ToString(CultureInfo.InvariantCulture)}";
        var (gf, gt, gr) = PointsGoal.Describe(t, _s.WeeklyPointsGoal);
        GoalFraction = gf; GoalText = gt; GoalReached = gr;
        Text = r.ToText();
        Checklist.Clear();
        foreach (var c in r.Checklist) Checklist.Add(new ChecklistVM(c));
        ChecklistTitle = r.Checklist.Count == 0 ? "" : $"Норма отдела {r.DepartmentCode}";
        Raise(nameof(HasChecklist));
        BuildBars(r);
        ReviewNote = r.ReviewCount > 0 ? $"В «На проверку» ещё {r.ReviewCount} {FramesWord(r.ReviewCount)}. Они не вошли в отчёт — разберите их, чтобы баллы были верными." : "";
        Info = _persistWarning;
    }
}
