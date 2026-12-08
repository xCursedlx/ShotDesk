using System.Collections.ObjectModel;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Куда переносим: по действию (неделя, ранг, действие, место), в папку брифинга или в папку дежурства.</summary>
public enum TransferTarget { Action, Briefing, Duty }

/// <summary>Панель «Перенос»: поля подставлены сами, каждое можно изменить; показывается итоговый путь.</summary>
public sealed class TransferVM : ObservableObject
{
    readonly MoveService _mover;
    readonly Settings _s;
    readonly string _path;
    readonly Dictionary<string, string> _origins;
    bool _loading = true;

    string? _week; int? _rank; ActionKind? _action; Place? _place; Shift? _shift;
    string _pathText = ""; string _error = ""; bool _canApply;
    MovePlan? _plan;
    TransferTarget _target = TransferTarget.Action;
    string? _briefing, _duty;

    public TransferVM(MoveService mover, Settings s, string filePath, MoveDraft draft,
        IReadOnlyDictionary<string, string> origins, IReadOnlyList<string> weekFolders, IReadOnlyList<string>? allPaths = null)
    {
        _mover = mover; _s = s; _path = filePath;
        _origins = new Dictionary<string, string>(origins);

        var weeks = weekFolders.ToList();
        if (draft.Week != null && !weeks.Contains(draft.Week)) weeks.Insert(0, draft.Week);
        Weeks = weeks.Select(w => new Choice<string>(w.Replace('_', '–'), w)).ToList();
        Ranks = Enumerable.Range(1, 14).Select(r => new Choice<int>($"Ранг {r:00}", r)).ToList();
        // у кадра, уже лежащего в чужом для отдела действии (старая гос. волна), оно остаётся в списке
        Actions = s.Actions.Where(a => s.IsActionShown(a.Kind) || a.Kind == draft.Action)
            .Select(a => new Choice<ActionKind>(a.Label, a.Kind)).ToList();
        Shifts = new List<Choice<Shift>> { new(s.DayName, Shift.Day), new(s.NightName, Shift.Night) };
        Places = Enum.GetValues<Place>().Select(p => new Choice<Place>(s.PlaceNames[p], p)).ToList();

        // Брифинги и дежурства: по умолчанию тот, что шёл в момент снимка, иначе самый новый.
        Briefings = mover.Briefings().Select(b => new Choice<string>(b.Name, b.Name)).ToList();
        Duties = mover.Duties().Select(d => new Choice<string>(d.Name, d.Name)).ToList();
        _briefing = mover.BriefingsAt(filePath).Select(b => b.Name).FirstOrDefault() ?? Briefings.FirstOrDefault()?.Value;
        _duty = mover.DutiesAt(filePath).Select(d => d.Name).FirstOrDefault() ?? Duties.FirstOrDefault()?.Value;

        _week = draft.Week; _rank = draft.Rank; _action = draft.Action; _place = draft.Place; _shift = draft.Shift;
        Paths = allPaths is { Count: > 1 } ? allPaths : new[] { filePath };
        FileName = Paths.Count > 1 ? MainViewModel.Plural(Paths.Count, "кадр", "кадра", "кадров") : System.IO.Path.GetFileName(filePath);
        ApplyCommand = new RelayCommand(Apply, () => CanApply);
        CancelCommand = new RelayCommand(() => Closed?.Invoke(null));
        _loading = false;
        Recalc();
    }

    public string FileName { get; }
    /// <summary>Все переносимые кадры: у группового переноса их несколько (первый показывает путь и предупреждения).</summary>
    public IReadOnlyList<string> Paths { get; }
    public bool IsGroup => Paths.Count > 1;
    /// <summary>Итог группового переноса, который показывает главная модель.</summary>
    public int GroupMoved { get; private set; }
    public string? GroupError { get; private set; }
    /// <summary>Вопрос перед групповым переносом; задаёт главная модель.</summary>
    public Func<string, bool>? ConfirmGroup { get; set; }
    bool _placeTouched, _shiftTouched;
    /// <summary>Полный путь переносимого файла.</summary>
    public string FilePath => _path;

    /// <summary>Плашка распознана уже после открытия панели: подставляем действие, если пользователь его не выбирал.</summary>
    public void SuggestAction(ActionKind a)
    {
        if (_action != null) return;
        _loading = true;
        try { SelectedAction = a; _origins["Действие"] = "по плашке"; Raise(nameof(ActionOrigin)); }
        finally { _loading = false; }
        Recalc();
    }
    public IReadOnlyList<Choice<string>> Weeks { get; }
    public IReadOnlyList<Choice<int>> Ranks { get; }
    public IReadOnlyList<Choice<ActionKind>> Actions { get; }
    public IReadOnlyList<Choice<Shift>> Shifts { get; }
    public IReadOnlyList<Choice<Place>> Places { get; }
    /// <summary>Варианты переключателя «Куда» (подписи те же, что в панели).</summary>
    public IReadOnlyList<Choice<TransferTarget>> TargetChoices { get; } = new List<Choice<TransferTarget>>
    {
        new("По действию", TransferTarget.Action), new("В брифинг", TransferTarget.Briefing), new("В дежурство", TransferTarget.Duty),
    };
    public IReadOnlyList<Choice<string>> Briefings { get; }
    public IReadOnlyList<Choice<string>> Duties { get; }

    public TransferTarget Target
    {
        get => _target;
        set
        {
            if (!Set(ref _target, value)) return;
            Raise(nameof(IsActionMode)); Raise(nameof(IsBriefingMode)); Raise(nameof(IsDutyMode)); Raise(nameof(HintText));
            Recalc();
        }
    }
    // Три кнопки-переключателя привязаны к этим свойствам (RadioButton ставит false предыдущей, это игнорируется).
    public bool IsActionMode { get => _target == TransferTarget.Action; set { if (value) Target = TransferTarget.Action; } }
    public bool IsBriefingMode { get => _target == TransferTarget.Briefing; set { if (value) Target = TransferTarget.Briefing; } }
    public bool IsDutyMode { get => _target == TransferTarget.Duty; set { if (value) Target = TransferTarget.Duty; } }
    public string? SelectedBriefing { get => _briefing; set { if (Set(ref _briefing, value)) Recalc(); } }
    public string? SelectedDuty { get => _duty; set { if (Set(ref _duty, value)) Recalc(); } }

    /// <summary>Подсказка над полями: что подставлено и что можно менять.</summary>
    public string HintText => _target switch
    {
        TransferTarget.Briefing => "Подставлен брифинг по времени снимка. Имя файла не меняется.",
        TransferTarget.Duty => "Подставлено дежурство по времени снимка. Имя файла не меняется.",
        _ => "Всё подставлено само. Любое поле можно изменить.",
    };
    public ObservableCollection<string> Notes { get; } = new();
    public ICommand ApplyCommand { get; }
    public ICommand CancelCommand { get; }

    /// <summary>Вызывается после закрытия: путь перенесённого файла или null, если отменили.</summary>
    public event Action<string?>? Closed;

    public string? SelectedWeek { get => _week; set { if (Set(ref _week, value)) Touch("Неделя", nameof(WeekOrigin)); } }
    public int? SelectedRank { get => _rank; set { if (Set(ref _rank, value)) Touch("Ранг", nameof(RankOrigin)); } }
    public ActionKind? SelectedAction
    {
        get => _action;
        set { if (Set(ref _action, value)) { Raise(nameof(ShiftVisible)); Touch("Действие", nameof(ActionOrigin)); } }
    }
    public Place? SelectedPlace { get => _place; set { if (Set(ref _place, value)) Touch("Место", nameof(PlaceOrigin)); } }
    public Shift? SelectedShift { get => _shift; set { if (Set(ref _shift, value)) Touch("Смена", nameof(ShiftOrigin)); } }

    /// <summary>Если у действия нет деления по смене, поле скрывается.</summary>
    public bool ShiftVisible => _action is { } a && _s.SplitsByShift(a);

    public string WeekOrigin => _origins.GetValueOrDefault("Неделя", "");
    public string RankOrigin => _origins.GetValueOrDefault("Ранг", "");
    public string ActionOrigin => _origins.GetValueOrDefault("Действие", "");
    public string PlaceOrigin => _origins.GetValueOrDefault("Место", "");
    public string ShiftOrigin => _origins.GetValueOrDefault("Смена", "");

    public string PathText { get => _pathText; private set => Set(ref _pathText, value); }
    public string ErrorText { get => _error; private set { if (Set(ref _error, value)) Raise(nameof(HasError)); } }
    public bool HasError => _error.Length > 0;
    public bool HasNotes => Notes.Count > 0;
    public bool CanApply { get => _canApply; private set { if (Set(ref _canApply, value)) ((RelayCommand)ApplyCommand).RaiseCanExecuteChanged(); } }

    void Touch(string field, string originProperty)
    {
        if (_loading) return;
        _origins[field] = "вы выбрали";
        if (field == "Место") _placeTouched = true;
        if (field == "Смена") _shiftTouched = true;
        Raise(originProperty);
        Recalc();
    }

    void Recalc()
    {
        _plan = _target switch
        {
            TransferTarget.Briefing => PlanToList(Briefings.Count == 0, "Брифингов пока нет: создайте его кнопкой «+ Брифинг».",
                () => _briefing == null ? Fail("Брифинг не выбран.") : _mover.PlanToBriefing(_path, _briefing),
                () => _briefing != null && _mover.BriefingsAt(_path).Any(b => b.Name == _briefing), "брифинга"),
            TransferTarget.Duty => PlanToList(Duties.Count == 0, "Дежурств пока нет: создайте его кнопкой «+ Дежурство».",
                () => _duty == null ? Fail("Дежурство не выбрано.") : _mover.PlanToDuty(_path, _duty),
                () => _duty != null && _mover.DutiesAt(_path).Any(d => d.Name == _duty), "дежурства"),
            _ => _mover.Plan(_path, new MoveDraft(_week, _rank, _action, _place, _shift)),
        };
        Notes.Clear();
        foreach (var n in _plan.Notes) Notes.Add(n);
        Raise(nameof(HasNotes));
        ErrorText = _plan.Error ?? "";
        CanApply = _plan.CanMove;
        if (_plan.CanMove)
        {
            var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetRelativePath(_s.RootFolder, _plan.DestPath!)) ?? "";
            PathText = string.Join(" / ", dir.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => LibraryScanner.IsWeekFolder(p) ? p.Replace('_', '–') : p));
        }
        else PathText = "";
    }

    MovePlan Fail(string error) => new(_path, null, Array.Empty<string>(), error);

    /// <summary>План переноса в брифинг или дежурство; если выбранный не шёл в момент снимка, предупреждение в заметках.</summary>
    MovePlan PlanToList(bool empty, string emptyText, Func<MovePlan> plan, Func<bool> coversShotTime, string noun)
    {
        if (empty) return Fail(emptyText);
        var p = plan();
        if (!p.CanMove || coversShotTime()) return p;
        var t = _mover.ShotTime(_path);
        return p with { Notes = new[] { $"Кадр снят {t:dd.MM HH:mm} (МСК), в это время {noun} не было." } };
    }

    /// <summary>Проверка дубля перед переносом; задаёт главная модель. False — перенос отменён.</summary>
    public Func<MovePlan, bool>? ResolveDuplicate { get; set; }

    /// <summary>План для одного кадра группы: неделя, ранг и действие общие, место и смена свои у каждого кадра, пока их не выбрали вручную.</summary>
    MovePlan PlanFor(string path)
    {
        switch (_target)
        {
            case TransferTarget.Briefing: return _briefing == null ? new(path, null, Array.Empty<string>(), "Брифинг не выбран.") : _mover.PlanToBriefing(path, _briefing);
            case TransferTarget.Duty: return _duty == null ? new(path, null, Array.Empty<string>(), "Дежурство не выбрано.") : _mover.PlanToDuty(path, _duty);
            default:
                var own = _mover.Suggest(path).Draft;
                return _mover.Plan(path, new MoveDraft(_week, _rank, _action, _placeTouched ? _place : own.Place, _shiftTouched ? _shift : own.Shift));
        }
    }

    void ApplyGroup()
    {
        var question = $"Перенести {MainViewModel.Plural(Paths.Count, "кадр", "кадра", "кадров")}? Папка: {PathText}.";
        if (ConfirmGroup != null && !ConfirmGroup(question)) return;
        var batch = Guid.NewGuid().ToString("N");
        string? first = null;
        foreach (var p in Paths)
        {
            try
            {
                var plan = PlanFor(p);
                if (!plan.CanMove) { GroupError = plan.Error; continue; }
                if (ResolveDuplicate != null && !ResolveDuplicate(plan)) { GroupError = "такой кадр уже есть в папке"; continue; }
                var dest = _mover.Execute(plan, batch);
                first ??= dest;
                GroupMoved++;
            }
            catch (Exception ex)
            {
                AppLog.Write("Групповой перенос: " + ex);
                GroupError = ex.Message;
            }
        }
        Closed?.Invoke(first);
    }

    void Apply()
    {
        if (IsGroup) { ApplyGroup(); return; }
        if (_plan is not { CanMove: true }) return;
        if (ResolveDuplicate != null && !ResolveDuplicate(_plan)) return;
        Closed?.Invoke(_mover.Execute(_plan));
    }
}
