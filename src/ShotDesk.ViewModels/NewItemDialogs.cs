using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>
/// Разбор даты и времени из полей ввода. Допускается и «25.10.2026», и «25102026», и «2510»;
/// время и «15:30», и «1530», «930», «15».
/// </summary>
internal static class DateInput
{
    static readonly char[] Separators = { ':', '.', ',', '-', ' ', '/' };

    static bool AllDigits(string s) => s.Length > 0 && s.All(char.IsDigit);

    public static bool TryParseTime(string text, out TimeSpan time)
    {
        time = default;
        var parts = (text ?? "").Trim().Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        int h = 0, m = 0;
        if (parts.Length == 2 && AllDigits(parts[0]) && AllDigits(parts[1]) && parts[0].Length <= 2 && parts[1].Length <= 2)
        {
            h = int.Parse(parts[0], CultureInfo.InvariantCulture);
            m = int.Parse(parts[1], CultureInfo.InvariantCulture);
        }
        else if (parts.Length == 1 && AllDigits(parts[0]))
        {
            var d = parts[0];
            switch (d.Length)
            {
                case 1: case 2: h = int.Parse(d, CultureInfo.InvariantCulture); break;
                case 3: h = int.Parse(d[..1], CultureInfo.InvariantCulture); m = int.Parse(d[1..], CultureInfo.InvariantCulture); break;
                case 4: h = int.Parse(d[..2], CultureInfo.InvariantCulture); m = int.Parse(d[2..], CultureInfo.InvariantCulture); break;
                default: return false;
            }
        }
        else return false;
        if (h is < 0 or > 23 || m is < 0 or > 59) return false;
        time = new TimeSpan(h, m, 0);
        return true;
    }

    /// <summary>Год и месяц, если они не введены, берутся из reference (текущая дата).</summary>
    public static bool TryParseDate(string text, DateTime reference, out DateTime date)
    {
        date = default;
        var parts = (text ?? "").Trim().Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        int day, month = reference.Month, year = reference.Year;
        if (parts.Length is 2 or 3 && parts.All(AllDigits))
        {
            day = int.Parse(parts[0], CultureInfo.InvariantCulture);
            month = int.Parse(parts[1], CultureInfo.InvariantCulture);
            if (parts.Length == 3)
            {
                if (parts[2].Length == 4) year = int.Parse(parts[2], CultureInfo.InvariantCulture);
                else if (parts[2].Length == 2) year = 2000 + int.Parse(parts[2], CultureInfo.InvariantCulture);
                else return false;
            }
        }
        else if (parts.Length == 1 && AllDigits(parts[0]))
        {
            var d = parts[0];
            switch (d.Length)
            {
                case 1: case 2: day = int.Parse(d, CultureInfo.InvariantCulture); break;
                case 4: day = int.Parse(d[..2], CultureInfo.InvariantCulture); month = int.Parse(d[2..], CultureInfo.InvariantCulture); break;
                case 6: day = int.Parse(d[..2], CultureInfo.InvariantCulture); month = int.Parse(d[2..4], CultureInfo.InvariantCulture);
                        year = 2000 + int.Parse(d[4..], CultureInfo.InvariantCulture); break;
                case 8: day = int.Parse(d[..2], CultureInfo.InvariantCulture); month = int.Parse(d[2..4], CultureInfo.InvariantCulture);
                        year = int.Parse(d[4..], CultureInfo.InvariantCulture); break;
                default: return false;
            }
        }
        else return false;
        if (year < 2000 || year > 2100 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return false;
        date = new DateTime(year, month, day);
        return true;
    }

    public static bool TryParse(string date, string time, DateTime reference, out DateTime value)
    {
        value = default;
        if (!TryParseDate(date, reference, out var d) || !TryParseTime(time, out var t)) return false;
        value = d.Date + t;
        return true;
    }

    public static string FormatDate(DateTime d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    public static string FormatTime(DateTime d) => d.ToString("HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>Окно «Новый брифинг» (и «Изменить брифинг»).</summary>
/// <summary>Круглые времена для кнопок быстрого выбора.</summary>
public static class QuickTimes
{
    /// <summary>Ближайшие :00 или :30 строго после текущего момента.</summary>
    public static DateTime NextHalfHour(DateTime n)
    {
        var floor = new DateTime(n.Year, n.Month, n.Day, n.Hour, n.Minute < 30 ? 0 : 30, 0);
        return floor.AddMinutes(30);
    }
}

public sealed class NewBriefingVM : ObservableObject
{
    readonly Settings _s;
    readonly ScheduleStore _store;
    readonly AppState _state;
    readonly Func<DateTime> _now;
    readonly Briefing? _editing;
    string _date, _time;
    int _minutes = 60;
    BriefingRole _role;

    public NewBriefingVM(Settings s, ScheduleStore store, AppState state, Func<DateTime> now, Briefing? editing = null)
    {
        _s = s; _store = store; _state = state; _now = now; _editing = editing;
        var start = editing?.StartMsk ?? now();
        _date = DateInput.FormatDate(start);
        _time = DateInput.FormatTime(start);
        var durations = new List<Choice<int>> { new("30 минут", 30), new("1 час", 60), new("1,5 часа", 90), new("2 часа", 120) };
        if (editing != null)
        {
            _minutes = (int)Math.Round((editing.EndMsk - editing.StartMsk).TotalMinutes);
            if (durations.All(d => d.Value != _minutes)) durations.Add(new Choice<int>($"{_minutes} мин", _minutes));
        }
        Durations = durations;
        Roles = RolesFor(s, editing);
        var usual = s.Department == Department.HAD ? BriefingRole.Organizer : BriefingRole.Attendee;
        _role = editing == null || editing.Role == BriefingRole.None ? usual : editing.Role;
        if (s.Department == Department.HAD && _role == BriefingRole.Attendee) _role = BriefingRole.Participant;
        NowCommand = new RelayCommand(() => { var t = _now(); DateText = DateInput.FormatDate(t); TimeText = DateInput.FormatTime(t); });
        if (editing == null)
        {
            var n = now();
            var minute = new DateTime(n.Year, n.Month, n.Day, n.Hour, n.Minute, 0);
            var half = QuickTimes.NextHalfHour(n);
            var picks = new List<Choice<DateTime>>
            {
                new($"Сейчас {minute:HH:mm}", minute),
                new($"Через 5 мин {minute.AddMinutes(5):HH:mm}", minute.AddMinutes(5)),
                new($"Ближайшие полчаса {half:HH:mm}", half),
            };
            QuickStarts = picks;
        }
        SetStartCommand = new RelayCommand<Choice<DateTime>>(c =>
        {
            if (c == null) return;
            DateText = DateInput.FormatDate(c.Value);
            TimeText = DateInput.FormatTime(c.Value);
        });
        CreateCommand = new RelayCommand(Create, () => CanCreate);
        CancelCommand = new RelayCommand(() => Closed?.Invoke(null));
    }

    public bool IsNew => _editing == null;
    public string WindowTitle => IsNew ? "Новый брифинг" : "Изменить брифинг";
    public string ConfirmText => IsNew ? "Создать" : "Сохранить";

    public IReadOnlyList<Choice<int>> Durations { get; }
    /// <summary>Выбор роли показывается, когда есть из чего выбирать: у HAD и у старшего состава любого отдела.</summary>
    public bool ShowRole => Roles.Count > 1;
    /// <summary>HAD: организатор или соучастие. Другие отделы: участие, у старшего состава ещё соучастие.</summary>
    public IReadOnlyList<Choice<BriefingRole>> Roles { get; }

    static IReadOnlyList<Choice<BriefingRole>> RolesFor(Settings s, Briefing? editing)
    {
        var list = new List<Choice<BriefingRole>>();
        if (s.Department == Department.HAD)
        {
            list.Add(new("Организатор", BriefingRole.Organizer));
            list.Add(new("Соучастие", BriefingRole.Participant));
            return list;
        }
        // брифинг, сохранённый с соучастием, не теряет его при изменении, даже если ранг с тех пор другой
        if (s.Rank >= s.SeniorRank || editing?.Role == BriefingRole.Participant) list.Add(new("Соучастие", BriefingRole.Participant));
        list.Add(new("Участие", BriefingRole.Attendee));
        return list;
    }
    public BriefingRole SelectedRole
    {
        get => _role;
        set
        {
            if (value == BriefingRole.None || !Set(ref _role, value)) return;
            Raise(nameof(IsOrganizer)); Raise(nameof(RoleText)); Raise(nameof(Warning)); Raise(nameof(HasWarning));
        }
    }
    public bool IsOrganizer { get => SelectedRole == BriefingRole.Organizer; set => SelectedRole = value ? BriefingRole.Organizer : _s.Department == Department.HAD ? BriefingRole.Participant : BriefingRole.Attendee; }

    /// <summary>Подсказка под выбором: сколько баллов по действующему профилю и нужны ли кадры.</summary>
    public string RoleText
    {
        get
        {
            var had = _s.Department == Department.HAD;
            var profile = PointTable.ForDepartment(_s);
            var id = SelectedRole == BriefingRole.Organizer ? PointTable.Had.BriefOrg : PointTable.Had.BriefCo;
            // у HAD цены по ролям; если в выбранном профиле таких строк нет, берётся стандартная цена по рангу
            var standard = PointTable.HadDefaults().First(p => p.Name == (_s.Rank >= _s.SeniorRank ? PointTable.HadSenior : PointTable.HadMedium));
            var points = had ? (profile?.Counters.FirstOrDefault(c => c.Id == id) ?? standard.Counters.First(c => c.Id == id)).Points
                             : profile?.ValueOf(PointKeys.Briefing) ?? 0;
            var shots = SelectedRole == BriefingRole.Organizer ? $"{HudModel.BriefingShotsMin}–{HudModel.BriefingShotsMax} скриншотов"
                : had && SelectedRole == BriefingRole.Participant ? "скриншоты не нужны"
                : "кадры как на обычном брифинге";
            return $"Баллов: {points} · {shots}";
        }
    }
    /// <summary>Кнопки быстрого выбора времени начала.</summary>
    public IReadOnlyList<Choice<DateTime>> QuickStarts { get; } = new List<Choice<DateTime>>();
    public ICommand SetStartCommand { get; }
    public ICommand NowCommand { get; }
    public ICommand CreateCommand { get; }
    public ICommand CancelCommand { get; }
    public event Action<Briefing?>? Closed;

    public string DateText { get => _date; set { if (Set(ref _date, value)) Changed(); } }
    public string TimeText { get => _time; set { if (Set(ref _time, value)) Changed(); } }
    public int SelectedMinutes { get => _minutes; set { if (Set(ref _minutes, value)) Changed(); } }

    public string FolderName => Start is { } st ? TimeRules.BriefingFolderName(st, _s) : "";
    public string WindowText => Start is { } st ? $"{st:HH:mm}–{st.AddMinutes(_minutes):HH:mm}" : "";
    public string WeekText => Start is { } st
        ? $"Папка создаётся в папке недели {TimeRules.WeekFolder(st, _state.ForcedMonday).Replace('_', '–')}."
        : "";
    public string Warning => BuildWarning();
    public bool HasWarning => Warning.Length > 0;
    public string Error => Start == null ? "Введите дату (например 25.10.2026 или 2510) и время (например 15:30 или 1530)." : "";
    public bool HasError => Error.Length > 0;
    public bool CanCreate => Start != null;

    DateTime? Start => DateInput.TryParse(_date, _time, _now(), out var v) ? v : null;

    /// <summary>Приводит введённое к виду дд.мм.гггг и чч:мм (вызывается, когда поле теряет фокус).</summary>
    public void NormalizeInputs()
    {
        if (DateInput.TryParseDate(_date, _now(), out var d)) DateText = DateInput.FormatDate(d);
        if (DateInput.TryParseTime(_time, out var t)) TimeText = DateInput.FormatTime(DateTime.Today + t);
    }

    string BuildWarning()
    {
        var overlap = BuildOverlapWarning();
        if (Start is not { } st || !ShowRole || SelectedRole != BriefingRole.Organizer) return overlap;
        var others = _store.Data.Briefings.Where(b => !ReferenceEquals(b, _editing) && b.Name != _editing?.Name);
        var rules = string.Join(" ", HadRules.BriefingProblems(st, st.AddMinutes(_minutes), others));
        return overlap.Length == 0 ? rules : rules.Length == 0 ? overlap : rules + " " + overlap;
    }

    string BuildOverlapWarning()
    {
        if (Start is not { } st) return "";
        var end = st.AddMinutes(_minutes);
        var now = _now();
        // Прошедшие дежурства и брифинги не мешают: в них уже ничего не снять.
        var duty = _store.Data.Duties.FirstOrDefault(d => d.EffectiveEnd > now && st < d.EffectiveEnd && d.StartMsk < end);
        if (duty != null)
            return $"Пересечение с дежурством {duty.StartMsk:HH:mm}–{duty.EffectiveEnd:HH:mm}. Скриншоты с плашкой действия попадут в обе папки.";
        var other = _store.Data.Briefings.FirstOrDefault(b => !ReferenceEquals(b, _editing) && b.Name != _editing?.Name
                                                              && b.EndMsk > now && st < b.EndMsk && b.StartMsk < end);
        return other == null ? "" : $"Пересечение с брифингом {other.StartMsk:HH:mm}–{other.EndMsk:HH:mm}. Скриншоты попадут в обе папки.";
    }

    void Changed()
    {
        foreach (var n in new[] { nameof(FolderName), nameof(WindowText), nameof(WeekText), nameof(Warning), nameof(HasWarning),
                                  nameof(Error), nameof(HasError), nameof(CanCreate) })
            Raise(n);
        ((RelayCommand)CreateCommand).RaiseCanExecuteChanged();
    }

    void Create()
    {
        if (Start is not { } st) return;
        if (_editing != null)
        {
            _store.UpdateBriefing(_editing, st, _minutes, _state.ForcedMonday, ShowRole ? SelectedRole : null);
            Closed?.Invoke(_editing);
            return;
        }
        var created = _store.AddBriefing(st, _minutes, _state.ForcedMonday, ShowRole ? SelectedRole : BriefingRole.None);
        Closed?.Invoke(created);
    }
}

/// <summary>Окно «Новое дежурство» (и «Изменить дежурство»).</summary>
public sealed class NewDutyVM : ObservableObject
{
    readonly Settings _s;
    readonly ScheduleStore _store;
    readonly AppState _state;
    readonly Func<DateTime> _now;
    readonly Duty? _editing;
    string _date, _start, _end;
    int _interval, _tolerance;
    bool _firstAtStart;
    int _durationMin;                       // конец следует за началом на эту длительность
    bool _sound = true;
    Place _place = Place.City;

    public NewDutyVM(Settings s, ScheduleStore store, AppState state, Func<DateTime> now, Duty? editing = null)
    {
        _s = s; _store = store; _state = state; _now = now; _editing = editing;
        _interval = s.DefaultDutyIntervalMin; _tolerance = s.DefaultDutyToleranceMin;
        var rule = DepartmentProfiles.DutyFor(s.Department, s.Rank, s.SeniorRank);
        _firstAtStart = rule?.FirstAtStart ?? false;
        if (rule != null) { _interval = rule.IntervalMin; _tolerance = rule.ToleranceMin; }   // у HAD интервал по рангу, не по старым сохранённым значениям
        _durationMin = Math.Max(1, s.DefaultDutyDurationMin);
        var n = now();
        _place = editing?.Place ?? store.Data.Duties.OrderByDescending(d => d.StartMsk).Select(d => d.Place).FirstOrDefault();
        Places = Enum.GetValues<Place>().Select(p => new Choice<Place>(s.PlaceNames[p], p)).ToList();
        var start = editing?.StartMsk ?? n;
        _date = DateInput.FormatDate(start);
        _start = DateInput.FormatTime(start);
        if (editing != null)
        {
            _durationMin = Math.Max(1, (int)Math.Round((editing.EndMsk - editing.StartMsk).TotalMinutes));
            _interval = editing.IntervalMin; _tolerance = editing.ToleranceMin; _sound = editing.Sound; _firstAtStart = editing.FirstAtStart;
        }
        _end = DateInput.FormatTime(start.AddMinutes(_durationMin));

        var intervals = new List<Choice<int>> { new("5 мин", 5), new("7 мин", 7), new("10 мин", 10), new("15 мин", 15), new("20 мин", 20) };
        if (intervals.All(c => c.Value != _interval)) intervals.Add(new Choice<int>($"{_interval} мин", _interval));
        var tolerances = new List<Choice<int>> { new("±2 мин", 2), new("±3 мин", 3), new("±4 мин", 4), new("±5 мин", 5) };
        if (tolerances.All(c => c.Value != _tolerance)) tolerances.Add(new Choice<int>($"±{_tolerance} мин", _tolerance));
        Intervals = intervals;
        Tolerances = tolerances;

        if (editing == null)
        {
            // Быстрый выбор начала: по умолчанию поле уже содержит текущее время, но дежурство часто начинается в круглое время
            var minute = new DateTime(n.Year, n.Month, n.Day, n.Hour, n.Minute, 0);
            var half = QuickTimes.NextHalfHour(n);
            var picks = new List<Choice<DateTime>>
            {
                new($"Сейчас {minute:HH:mm}", minute),
                new($"Через 5 мин {minute.AddMinutes(5):HH:mm}", minute.AddMinutes(5)),
                new($"Ближайшие полчаса {half:HH:mm}", half),
            };
            QuickStarts = picks;
            StartNowText = $"Начать сейчас ({minute:HH:mm})";
        }
        SetStartCommand = new RelayCommand<Choice<DateTime>>(c =>
        {
            if (c == null) return;
            DateText = DateInput.FormatDate(c.Value);
            StartText = DateInput.FormatTime(c.Value);   // конец сдвигается сам
        });
        CreateCommand = new RelayCommand(() => Create(false), () => CanCreate);
        StartNowCommand = new RelayCommand(() => Create(true), () => CanStartNow);
        CancelCommand = new RelayCommand(() => Closed?.Invoke(null));
    }

    public bool IsNew => _editing == null;
    public string WindowTitle => IsNew ? "Новое дежурство" : "Изменить дежурство";
    public string ConfirmText => IsNew ? "Создать" : "Сохранить";

    public IReadOnlyList<Choice<Place>> Places { get; }
    public Place SelectedPlace { get => _place; set => Set(ref _place, value); }
    public IReadOnlyList<Choice<int>> Intervals { get; }
    public IReadOnlyList<Choice<int>> Tolerances { get; }
    /// <summary>Кнопки быстрого выбора времени начала.</summary>
    public IReadOnlyList<Choice<DateTime>> QuickStarts { get; } = new List<Choice<DateTime>>();
    public string StartNowText { get; } = "Начать сейчас";
    public ICommand SetStartCommand { get; }
    public ICommand CreateCommand { get; }
    public ICommand StartNowCommand { get; }
    public ICommand CancelCommand { get; }
    public event Action<Duty?>? Closed;

    public string DateText { get => _date; set { if (Set(ref _date, value)) { FollowStart(); Changed(); } } }
    public string StartText { get => _start; set { if (Set(ref _start, value)) { FollowStart(); Changed(); } } }
    public string EndText
    {
        get => _end;
        set
        {
            if (!Set(ref _end, value)) return;
            if (Start != null && End is { } en && en > Start) _durationMin = (int)Math.Round((en - Start.Value).TotalMinutes);   // запоминаем длительность
            Changed();
        }
    }
    public int SelectedInterval { get => _interval; set { if (Set(ref _interval, value)) Changed(); } }
    public int SelectedTolerance { get => _tolerance; set { if (Set(ref _tolerance, value)) Changed(); } }
    public bool Sound { get => _sound; set => Set(ref _sound, value); }

    public string FolderName => Start is { } st ? TimeRules.DutyFolderName(st, _s) : "";
    public int SlotCount => Preview()?.Total ?? 0;
    public string SlotsTitle => $"Слоты проверки: {SlotCount}";
    public IReadOnlyList<string> SlotLabels => Preview()?.Slots.Select(x => x.Time.ToString("HH:mm", CultureInfo.InvariantCulture)).ToList()
        ?? new List<string>();
    public string EndNote => Start is { } st && End is { } en && en.Date > st.Date ? "Конец на следующий день." : "";
    public string Warning => BuildWarning();
    public bool HasWarning => Warning.Length > 0;
    public string Error => BuildError();
    public bool HasError => Error.Length > 0;
    public bool CanCreate => Start != null && End != null && Error.Length == 0;
    public bool CanStartNow => IsNew && CanCreate;

    DateTime? Start => DateInput.TryParse(_date, _start, _now(), out var v) ? v : null;

    // Если время конца не позже начала, считаем, что дежурство заканчивается на следующий день.
    DateTime? End
    {
        get
        {
            if (Start is not { } st) return null;
            if (!DateInput.TryParse(_date, _end, _now(), out var en)) return null;
            return en <= st ? en.AddDays(1) : en;
        }
    }

    // Конец сам следует за началом, сохраняя длительность.
    void FollowStart()
    {
        if (Start is not { } st) return;
        _end = DateInput.FormatTime(st.AddMinutes(_durationMin));
        Raise(nameof(EndText));
    }

    /// <summary>Приводит введённое к виду дд.мм.гггг и чч:мм (вызывается, когда поле теряет фокус).</summary>
    public void NormalizeInputs()
    {
        if (DateInput.TryParseDate(_date, _now(), out var d)) DateText = DateInput.FormatDate(d);
        if (DateInput.TryParseTime(_start, out var t)) StartText = DateInput.FormatTime(DateTime.Today + t);
        if (DateInput.TryParseTime(_end, out var e)) EndText = DateInput.FormatTime(DateTime.Today + e);
    }

    string BuildError()
    {
        if (Start == null || End == null) return "Введите дату (например 25.10.2026 или 2510) и время (например 15:30 или 1530).";
        if ((End.Value - Start.Value).TotalHours > 12) return "Дежурство не может быть длиннее 12 часов.";
        return "";
    }

    DutyProgress? Preview()
    {
        if (Start is not { } st || End is not { } en || BuildError().Length > 0) return null;
        var tmp = new Duty { StartMsk = st, EndMsk = en, IntervalMin = _interval, ToleranceMin = _tolerance, FirstAtStart = _firstAtStart };
        return DutyScheduler.Build(tmp, st, Array.Empty<DateTime>());
    }

    string BuildWarning()
    {
        if (Start is not { } st || End is not { } en) return "";
        var now = _now();
        var br = _store.Data.Briefings.FirstOrDefault(b => b.EndMsk > now && st < b.EndMsk && b.StartMsk < en);
        if (br != null)
            return $"Пересечение с брифингом {br.StartMsk:HH:mm}–{br.EndMsk:HH:mm}. Скриншоты в это время попадут в обе папки.";
        var du = _store.Data.Duties.FirstOrDefault(d => d.Name != _editing?.Name && d.EffectiveEnd > now
                                                        && st < d.EffectiveEnd && d.StartMsk < en);
        return du == null ? "" : $"Пересечение с другим дежурством {du.StartMsk:HH:mm}–{du.EffectiveEnd:HH:mm}.";
    }

    void Changed()
    {
        foreach (var n in new[] { nameof(FolderName), nameof(SlotCount), nameof(SlotsTitle), nameof(SlotLabels), nameof(EndNote),
                                  nameof(Warning), nameof(HasWarning), nameof(Error), nameof(HasError), nameof(CanCreate), nameof(CanStartNow) })
            Raise(n);
        ((RelayCommand)CreateCommand).RaiseCanExecuteChanged();
        ((RelayCommand)StartNowCommand).RaiseCanExecuteChanged();
    }

    void Create(bool startNow)
    {
        if (Start is not { } st || End is not { } en) return;
        if (startNow)
        {
            // Начать сейчас: старт = текущая минута, конец = старт + введённая длительность.
            var length = en - st;
            var n = _now();
            st = new DateTime(n.Year, n.Month, n.Day, n.Hour, n.Minute, 0);
            en = st + length;
        }
        if (_editing != null)
        {
            _store.UpdateDuty(_editing, st, en, _interval, _tolerance, _sound, _state.ForcedMonday, _place, _firstAtStart);
            Closed?.Invoke(_editing);
            return;
        }
        var createdDuty = _store.AddDuty(st, en, _interval, _tolerance, _sound, _state.ForcedMonday, _place, _firstAtStart);
        Closed?.Invoke(createdDuty);
    }
}
