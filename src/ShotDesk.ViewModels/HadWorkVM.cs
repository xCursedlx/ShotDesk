using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Шаг идущего события: подпись и признак «сейчас».</summary>
public sealed class HadStepChip : ObservableObject
{
    bool _current;
    public HadStepChip(string label, int index, ICommand select) { Label = label; Index = index; SelectCommand = select; }
    public string Label { get; }
    public int Index { get; }
    public ICommand SelectCommand { get; }
    public bool IsCurrent { get => _current; set => Set(ref _current, value); }
}

/// <summary>Кнопка результата проверки сотрудника («Ответил», «Чисто»…).</summary>
public sealed class HadOutcomeButton : ObservableObject
{
    bool _current;
    public HadOutcomeButton(string label, HadOutcome outcome, ICommand command) { Label = label; Outcome = outcome; Command = command; }
    public string Label { get; }
    public HadOutcome Outcome { get; }
    public ICommand Command { get; }
    public bool IsCurrent { get => _current; set => Set(ref _current, value); }
}

/// <summary>Строка проверенного сотрудника в идущем событии.</summary>
public sealed class HadPersonRow : ObservableObject
{
    readonly HadPerson _person;
    string _repeat = "";
    public HadPersonRow(HadPerson person, string title, string time, IReadOnlyList<HadOutcomeButton> outcomes, string status = "",
                        ICommand? edit = null, ICommand? remove = null)
    { _person = person; Title = title; Time = time; Outcomes = outcomes; Status = status; EditCommand = edit; RemoveCommand = remove; }
    public ICommand? EditCommand { get; }
    public ICommand? RemoveCommand { get; }
    /// <summary>Рация и предметы: «● кадры идут сюда» у текущего сотрудника, «круг пройден ✓», «в очереди».</summary>
    public string Status { get; }
    public bool HasStatus => Status.Length > 0;
    public bool IsCurrent => Status.StartsWith("●", StringComparison.Ordinal);
    public string Title { get; }
    public string Time { get; }
    public IReadOnlyList<HadOutcomeButton> Outcomes { get; }
    /// <summary>«Повторный вызов через 2:41» после «Не ответил»; пусто, если повтор не нужен.</summary>
    public string RepeatText { get => _repeat; private set { if (Set(ref _repeat, value)) Raise(nameof(HasRepeat)); } }
    public bool HasRepeat => _repeat.Length > 0;

    public void UpdateTimer(DateTime now)
    {
        RepeatText = HadRules.RepeatWait(_person, now) switch
        {
            null => "",
            { } w when w > TimeSpan.Zero => $"Повторный вызов через {(int)w.TotalMinutes}:{w.Seconds:00}",
            _ => "Можно звать повторно: кадр на шаге «Вызов»",
        };
    }
}

/// <summary>Организованный брифинг недели: отчёт заливают после его окончания.</summary>
public sealed class HadBriefingRow : ObservableObject
{
    readonly Briefing _b;
    readonly Action<Briefing, bool> _report;
    bool _posted, _canPost;
    public HadBriefingRow(Briefing b, Action<Briefing, bool> report)
    { _b = b; _report = report; _posted = b.ReportPosted; Title = b.Name; Summary = $"{b.StartMsk:dd.MM HH:mm}–{b.EndMsk:HH:mm}"; }
    public string Title { get; }
    public string Summary { get; }
    public string Name => _b.Name;
    /// <summary>Отчёт можно отметить, только когда брифинг закончился.</summary>
    public bool CanPost { get => _canPost; private set { if (Set(ref _canPost, value)) Raise(nameof(PostHint)); } }
    public string PostHint => _canPost ? "" : "Отчёт заливают после окончания брифинга";
    public bool ReportPosted
    {
        get => _posted;
        set { if (_canPost && Set(ref _posted, value)) _report(_b, value); else Raise(nameof(ReportPosted)); }
    }
    public void Update(DateTime now) => CanPost = now >= _b.EndMsk;
}

/// <summary>Плитка вида проверки на главной странице «Работа отдела».</summary>
public sealed class HadTile : ObservableObject
{
    string _progress = "", _wait = "", _note = "";
    bool _canStart;
    public HadTile(HadKind kind, string title, string hint, ICommand start, ICommand reset) { Kind = kind; Title = title; Hint = hint; StartCommand = start; ResetWaitCommand = reset; }
    public HadKind Kind { get; }
    public string Title { get; }
    public string Hint { get; }
    public ICommand StartCommand { get; }
    /// <summary>Резервная кнопка «Сбросить откат».</summary>
    public ICommand ResetWaitCommand { get; }
    public string Progress { get => _progress; set => Set(ref _progress, value); }
    /// <summary>Пусто — можно начинать; иначе причина и время ожидания.</summary>
    public string Wait { get => _wait; set { if (Set(ref _wait, value)) Raise(nameof(HasWait)); } }
    public bool HasWait => _wait.Length > 0;
    /// <summary>Пояснение под счётчиком: «Начать продолжит Рация_…».</summary>
    public string Note { get => _note; set { if (Set(ref _note, value)) Raise(nameof(HasNote)); } }
    public bool HasNote => _note.Length > 0;
    public bool CanStart { get => _canStart; set => Set(ref _canStart, value); }
}

/// <summary>Событие недели в списке «На этой неделе»: итог и отметка «отчёт залит».</summary>
public sealed class HadRecentRow : ObservableObject
{
    readonly Action<HadRecentRow, bool> _report;
    bool _posted;
    public HadRecentRow(HadEvent e, string summary, Action<HadRecentRow, bool> report)
    { Event = e; Summary = summary; _posted = e.ReportPosted; _report = report; }
    public HadEvent Event { get; }
    public string Title => Event.Name;
    public string Summary { get; }
    public bool ReportPosted
    {
        get => _posted;
        set { if (Set(ref _posted, value)) _report(this, value); }
    }
}

/// <summary>Страница «Работа отдела» (HAD): запуск рации, прогулов и предметов, шаги идущего события, список недели.</summary>
public sealed class HadWorkVM : ObservableObject
{
    readonly Settings _s;
    readonly ScheduleStore _store;
    readonly AppState _state;
    readonly Func<DateTime> _now;
    readonly Action? _changed;
    readonly Action? _saveState;
    HadEvent? _active;
    string _newName = "", _message = "";
    HadRoute _route = HadRoute.LosSantos;
    int _lastPeople = -1;
    HadEvent? _peopleOf;

    public HadWorkVM(Settings s, ScheduleStore store, AppState state, Func<DateTime> now, Action? changed = null, Action? saveState = null)
    {
        _s = s; _store = store; _state = state; _now = now; _changed = changed; _saveState = saveState;
        Tiles = new[]
        {
            new HadTile(HadKind.Radio, "Проверка рации", "Вызов по рации, до 5 человек в отчёт. Только отделы PM и IN, ранги 2–9", new RelayCommand(() => Start(HadKind.Radio)), new RelayCommand(() => ResetWait(HadKind.Radio))),
            new HadTile(HadKind.Absence, "Проверка на прогулы", "Маршрут из точек, кадр с телефоном на каждой", new RelayCommand(() => Start(HadKind.Absence)), new RelayCommand(() => ResetWait(HadKind.Absence))),
            new HadTile(HadKind.Items, "Проверка предметов", "Сообщение сотруднику, кадр сообщения или карточки", new RelayCommand(() => Start(HadKind.Items)), new RelayCommand(() => ResetWait(HadKind.Items))),
        };
        Routes = new List<Choice<HadRoute>>
        {
            new("Лос-Сантос", HadRoute.LosSantos), new("Сэнди-Шорс", HadRoute.SandyShores), new("Палето", HadRoute.Paleto),
        };
        PrevStepCommand = new RelayCommand(() => StepBy(-1), () => HasActive);
        NextStepCommand = new RelayCommand(() => StepBy(1), () => HasActive);
        AddPersonCommand = new RelayCommand(AddPerson, () => ShowPeople);
        EndCommand = new RelayCommand(End, () => HasActive);
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke());
        RecoverCommand = new RelayCommand(Recover);
        PauseCommand = new RelayCommand(TogglePause, () => HasActive);
        Refresh(now());
    }

    public event Action? CloseRequested;
    public ICommand CloseCommand { get; }
    public ICommand RecoverCommand { get; }
    public ICommand PauseCommand { get; }
    public bool IsPaused => _active?.Paused == true;
    public string PauseText => IsPaused ? "▶ Продолжить" : "⏸ Пауза";

    /// <summary>Пауза: кадры в событие не идут (например, началось дежурство), таймер до вызова следующего сотрудника продолжает идти.</summary>
    void TogglePause()
    {
        if (_active == null) return;
        _store.SetHadPaused(_active, !_active.Paused, _now());
        Refresh(_now());
        _changed?.Invoke();
    }

    /// <summary>Возвращает в расписание события, чьи папки есть на диске, а записей нет (убрали по ошибке).</summary>
    void Recover()
    {
        try
        {
            var n = _store.RecoverHadFromFolders();
            Info(n == 0 ? "Папок без записи в расписании не найдено." : $"Восстановлено событий: {n}. Они снова считаются в отчёте.");
            _changed?.Invoke();
        }
        catch (Exception ex) { Message = "Не удалось восстановить: " + ex.Message; }
        Refresh(_now());
    }
    public ICommand PrevStepCommand { get; }
    public ICommand NextStepCommand { get; }
    public ICommand AddPersonCommand { get; }
    public ICommand EndCommand { get; }

    public IReadOnlyList<HadTile> Tiles { get; }
    public IReadOnlyList<Choice<HadRoute>> Routes { get; }
    public ObservableCollection<HadStepChip> Steps { get; } = new();
    public ObservableCollection<HadPersonRow> People { get; } = new();
    public ObservableCollection<HadRecentRow> Recent { get; } = new();
    /// <summary>Завершённых событий на этой неделе нет: показать пустое состояние вместо списка.</summary>
    public bool HasNoRecent => Recent.Count == 0;
    public ObservableCollection<HadBriefingRow> Briefings { get; } = new();
    public bool HasBriefings => Briefings.Count > 0;

    /// <summary>Недельный отчёт сдан (за текущую неделю); срок такой же, как в ПМ: воскресенье 18:00 МСК.</summary>
    public bool WeeklySent
    {
        get => _state.IsWeeklySent(Week(_now()));
        set
        {
            _state.SetWeeklySent(Week(_now()), value);
            try { _saveState?.Invoke(); } catch (Exception ex) { Message = "Не удалось сохранить отметку: " + ex.Message; }
            Raise(nameof(WeeklySent)); Raise(nameof(WeeklyText));
        }
    }
    public string WeeklyText
    {
        get
        {
            if (WeeklySent) return "Недельный отчёт сдан";
            var now = _now();
            var monday = _state.ForcedMonday is { } fm && fm.Date > TimeRules.MondayOf(now) ? fm.Date : TimeRules.MondayOf(now);
            var due = monday.AddDays(6).AddHours(18);
            var left = due - now;
            if (left <= TimeSpan.Zero) return "Недельный отчёт: срок прошёл (воскресенье 18:00)";
            return left.TotalHours < 24 ? $"Недельный отчёт: осталось {(int)left.TotalHours} ч {left.Minutes} мин" : $"Недельный отчёт: срок в воскресенье 18:00 (осталось {(int)left.TotalDays} дн.)";
        }
    }

    public HadRoute SelectedRoute { get => _route; set => Set(ref _route, value); }
    public string NewName { get => _newName; set => Set(ref _newName, value); }
    /// <summary>Подсказка или причина отказа под полем имени.</summary>
    public string Message { get => _message; private set { _info = false; Raise(nameof(MessageIsInfo)); if (Set(ref _message, value)) Raise(nameof(HasMessage)); } }
    bool _info;
    /// <summary>Сообщение не об ошибке (круг пройден, события восстановлены): показывается не красным.</summary>
    public bool MessageIsInfo => _info;
    void Info(string text) { Message = text; _info = text.Length > 0; Raise(nameof(MessageIsInfo)); }
    public bool HasMessage => _message.Length > 0;

    /// <summary>Идущие события: можно вести рацию, предметы и прогулы одновременно; кадры идут в выбранное.</summary>
    public ObservableCollection<HadTabVM> Tabs { get; } = new();
    public bool HasTabs => Tabs.Count > 1;

    void RefreshTabs(List<HadEvent> running, HadEvent? focus)
    {
        var key = string.Join("|", running.Select(e => e.Week + "/" + e.Name + e.Paused)) + "#" + focus?.Name;
        if (key == _tabsKey) return;
        _tabsKey = key;
        Tabs.Clear();
        foreach (var e in running)
        {
            var ev = e;
            Tabs.Add(new HadTabVM($"{_s.HadLabelOf(ev.Kind)} · {ev.StartMsk:dd.MM HH:mm}" + (ev.Paused ? " · пауза" : ""), ReferenceEquals(ev, focus),
                new RelayCommand(() => { _store.FocusHad(ev, _now()); Refresh(_now()); _changed?.Invoke(); })));
        }
        Raise(nameof(HasTabs));
    }
    string _tabsKey = "";

    public bool HasActive => _active != null;
    public bool NoActive => _active == null;
    public bool ShowPeople => _active != null && _active.Kind != HadKind.Absence;
    public bool ShowRoute => _active == null;
    string _title = "", _stepText = "", _hint = "", _absence = "";
    public string ActiveTitle { get => _title; private set => Set(ref _title, value); }
    public string StepText { get => _stepText; private set => Set(ref _stepText, value); }
    public string StepHint { get => _hint; private set => Set(ref _hint, value); }
    /// <summary>Для прогулов: маршрут и сколько кадров уже в папке из нужного числа.</summary>
    public string AbsenceText { get => _absence; private set { if (Set(ref _absence, value)) Raise(nameof(HasAbsenceText)); } }
    public bool HasAbsenceText => _absence.Length > 0;
    public string HotkeyHint => $"Шаги: {_s.HadStepPrevKey} назад, {_s.HadStepNextKey} вперёд (когда игра в фокусе).";

    string Week(DateTime now) => TimeRules.WeekFolder(now, _state.ForcedMonday);

    // ---- действия -------------------------------------------------------

    /// <summary>Окну нужно показать форму новой проверки (время начала, маршрут).</summary>
    public event Action<NewHadEventVM>? NewEventRequested;

    void ResetWait(HadKind kind)
    {
        _store.ResetHadCooldown(kind, _now());
        Message = "";
        RefreshTiles(_now());
    }

    void Start(HadKind kind)
    {
        var now = _now();
        if (_store.RunningHad(now).Any(e => e.Kind == kind)) { Message = $"{_s.HadLabelOf(kind)} уже идёт: выберите её во вкладках."; return; }
        if (HadRules.EventWait(kind, _store.Data.HadEvents, now) > TimeSpan.Zero) { Message = "Пока рано: дождитесь отката или нажмите «Сбросить откат».";; return; }
        Message = "";
        if (kind != HadKind.Absence || NewEventRequested == null)
        {
            // Рация и предметы делаются по месту и заранее не бронируются: начинаем сразу. Окно с временем и маршрутом нужно только прогулам.
            try { _store.StartHad(kind, now, kind == HadKind.Absence ? _route : null, _state.ForcedMonday); }
            catch (InvalidOperationException ex) { Message = ex.Message; }
            Refresh(_now());
            _changed?.Invoke();
            return;
        }
        var dialog = new NewHadEventVM(_s, _store, _state, _now, kind);
        dialog.Closed += _ => { Refresh(_now()); _changed?.Invoke(); };
        NewEventRequested?.Invoke(dialog);
    }

    HadPerson? _editing;
    public string AddButtonText => _editing == null ? "Добавить" : "Сохранить";
    public bool IsEditing => _editing != null;
    public ICommand CancelEditCommand => _cancelEdit ??= new RelayCommand(() => EndEdit(true));
    ICommand? _cancelEdit;

    void BeginEdit(HadPerson p)
    {
        _editing = p; NewName = p.Name; Message = "";
        Raise(nameof(AddButtonText)); Raise(nameof(IsEditing));
    }

    void EndEdit(bool clear)
    {
        _editing = null;
        if (clear) NewName = "";
        Raise(nameof(AddButtonText)); Raise(nameof(IsEditing));
    }

    void RemovePerson(HadPerson p)
    {
        if (_active == null) return;
        Message = HadFinish.RemovePerson(_store, _s, _active, p) ?? "";
        if (ReferenceEquals(_editing, p)) EndEdit(true);
        Refresh(_now());
        _changed?.Invoke();
    }

    void AddPerson()
    {
        if (_active == null) return;
        if (_editing != null)
        {
            var err = HadFinish.RenamePerson(_store, _s, _active, _editing, _newName);
            Message = err ?? "";
            if (err == null) EndEdit(true);
            _lastPeople = -1;
            Refresh(_now());
            _changed?.Invoke();
            return;
        }
        try
        {
            _store.AddHadPerson(_active, _newName, _now());
            NewName = "";
            Message = "";
        }
        catch (InvalidOperationException ex) { Message = ex.Message; }
        Refresh(_now());
        _changed?.Invoke();
    }

    void StepBy(int delta)
    {
        if (_active == null) return;
        // Рация: переход дальше с последнего шага завершает круг сотрудника, запускает паузу 5 минут и переводит кадры на следующего.
        if (_active.Kind == HadKind.Radio && delta > 0 && _active.Step >= HadSteps.For(HadKind.Radio).Count - 1)
        {
            var more = _store.CompleteRadioCircle(_active, _now());
            Info(more
                ? $"Круг сотрудника пройден. Пауза {(int)HadRules.RadioAfterDone.TotalMinutes} минут до вызова следующего; кадры теперь идут в его папку."
                : "Круг сотрудника пройден. Добавьте следующего или завершите событие.");
            Refresh(_now());
            return;
        }
        var n = Math.Clamp(_active.Step + delta, 0, HadSteps.For(_active.Kind).Count - 1);
        _store.SetHadStep(_active, n);
        Refresh(_now());
    }

    string? _endWarnedFor;

    void End()
    {
        if (_active == null) return;
        // Рация: в одном отчёте должно быть от 3 до 5 человек. С меньшим числом предупреждаем, второе нажатие завершает как есть.
        if (_active.Kind == HadKind.Radio)
        {
            var n = _active.People.Count(p => !p.Excluded);
            if (n < HadRules.RadioMinPeople && _endWarnedFor != _active.Name)
            {
                _endWarnedFor = _active.Name;
                Message = $"В отчёте по рации должно быть от {HadRules.RadioMinPeople} до {HadRules.RadioMaxPeople} человек, сейчас {n}. Отчёт не будет засчитан. Нажмите «Завершить событие» ещё раз, чтобы завершить как есть.";
                return;
            }
        }
        _endWarnedFor = null;
        Message = HadFinish.Run(_store, _s, _active, _now());
        Refresh(_now());
        _changed?.Invoke();
    }

    void SetOutcome(HadPerson p, HadOutcome o)
    {
        if (_active == null) return;
        _store.SetHadOutcome(_active, p, o, _now());
        Refresh(_now());
    }

    void SetReport(HadRecentRow row, bool posted)
    {
        _store.SetHadReport(row.Event, posted, row.Event.ReportLink, _now());
        RefreshTiles(_now());
    }

    // ---- обновление -----------------------------------------------------

    /// <summary>Перечитывает расписание (вызывается после действий и раз в секунду, пока страница открыта).</summary>
    /// <summary>
    /// Кадры разбираются в фоне и дописывают в события сотрудников и вызовы; пока страница читает события,
    /// фоновая обработка ждёт (иначе «коллекция изменена» посреди обхода).
    /// </summary>
    public void Refresh(DateTime now)
    {
        lock (_store.Gate) RefreshLocked(now);
    }

    void RefreshLocked(DateTime now)
    {
        var running = _store.RunningHad(now);
        var active = running.FirstOrDefault();
        RefreshTabs(running, active);
        var changedActive = !ReferenceEquals(active, _active) && (active?.Name != _active?.Name || active?.Week != _active?.Week);
        _active = active;
        if (changedActive && active != null) { _endWarnedFor = null; if (HasMessage) Message = ""; }

        Raise(nameof(HasActive)); Raise(nameof(NoActive)); Raise(nameof(ShowPeople)); Raise(nameof(ShowRoute));
        Raise(nameof(IsPaused)); Raise(nameof(PauseText));
        ((RelayCommand)PauseCommand).RaiseCanExecuteChanged();
        ((RelayCommand)PrevStepCommand).RaiseCanExecuteChanged();
        ((RelayCommand)NextStepCommand).RaiseCanExecuteChanged();
        ((RelayCommand)AddPersonCommand).RaiseCanExecuteChanged();
        ((RelayCommand)EndCommand).RaiseCanExecuteChanged();

        if (active == null)
        {
            Steps.Clear(); People.Clear();
            ActiveTitle = ""; StepText = ""; StepHint = ""; AbsenceText = ""; NextCallText = ""; PeopleCounterText = "";
            _lastPeople = -1;
        }
        else
        {
            ActiveTitle = $"{_s.HadLabelOf(active.Kind)} · {active.StartMsk:HH:mm}";
            var labels = HadSteps.For(active.Kind);
            if (changedActive || Steps.Count != labels.Count)
            {
                Steps.Clear();
                for (int i = 0; i < labels.Count; i++)
                {
                    int idx = i;
                    Steps.Add(new HadStepChip(labels[i], i, new RelayCommand(() => { if (_active != null) { _store.SetHadStep(_active, idx, _now()); Refresh(_now()); } })));
                }
            }
            foreach (var c in Steps) c.IsCurrent = c.Index == active.Step;
            StepText = labels.Count > 1 ? $"Шаг {active.Step + 1} из {labels.Count}: {labels[active.Step]}" : labels[0];
            var idle = now - active.FocusKey > HadRules.IdleWindow;
            StepHint = active.Paused
                ? "Событие на паузе: кадры в него не идут, они попадут в дежурство, брифинг или на проверку. Таймер до следующего сотрудника продолжает идти. «Продолжить» возвращает событие в работу."
                : idle
                ? $"Событие на паузе: {(int)HadRules.IdleWindow.TotalMinutes} минут без действий, кадры в него не идут (их примет дежурство или брифинг). Выберите шаг или вкладку, чтобы продолжить."
                : active.Kind != HadKind.Absence && active.People.Count == 0
                ? "Сначала добавьте сотрудника: кадры без него лягут в общую папку события."
                : active.Kind switch
            {
                HadKind.Absence => "Кадры с телефоном на каждой точке маршрута: плашка бодикамеры и время обязательны.",
                HadKind.Items => "Кадры сообщения или карточки сотрудника: телефон и бодикамера не требуются.",
                _ when labels[active.Step] == "Запрос отчёта" => "Необязательный шаг: нужен, только если вы делали такой кадр.",
                _ => active.Step == 0
                    ? "Планшет с онлайном: бодикамера нужна, телефон не обязателен (человек онлайн не меньше часа, без отпуска и перерыва). Остальные шаги: с телефоном; ответ в /fb не учитывается."
                    : "Кадры подписываются текущим шагом и кладутся в папку сотрудника.",
            };

            if (active.Kind == HadKind.Absence)
            {
                var route = active.Route ?? HadRoute.LosSantos;
                AbsenceText = $"{Routes.First(r => r.Value == route).Label}: кадров в папке {CountShots(active)} из {HadSteps.AbsenceShots(route)}";
            }
            else AbsenceText = "";

            if (active.Kind == HadKind.Radio && active.People.Count > 0 && HadRules.RadioNextCallAt(active) - now is { } left && left > TimeSpan.Zero)
                NextCallText = $"Следующего сотрудника можно вызвать через {(int)left.TotalMinutes}:{left.Seconds:00}";
            else NextCallText = "";

            if (active.Kind == HadKind.Radio)
            {
                int n = HadRules.Units(active);
                PeopleCounterText = n >= HadRules.RadioMaxPeople ? $"В отчёте: {n} из {HadRules.RadioMaxPeople}, лимит достигнут"
                    : n >= HadRules.RadioMinPeople ? $"В отчёте: {n} из {HadRules.RadioMaxPeople}, минимум набран"
                    : $"В отчёте: {n} из {HadRules.RadioMaxPeople}, нужно не меньше {HadRules.RadioMinPeople}";
            }
            else PeopleCounterText = "";

            RebuildPeople(active);
        }
        foreach (var row in People) row.UpdateTimer(now);
        RefreshTiles(now);
        RefreshRecent(now);
        RefreshBriefings(now);
        Raise(nameof(WeeklyText));
    }

    void RefreshBriefings(DateTime now)
    {
        var week = Week(now);
        var rows = _store.Data.Briefings.Where(b => b.Week == week && b.Role == BriefingRole.Organizer).OrderByDescending(b => b.StartMsk).ToList();
        if (Briefings.Count != rows.Count || !Briefings.Select(r => r.Name).SequenceEqual(rows.Select(r => r.Name)))
        {
            Briefings.Clear();
            foreach (var b in rows) Briefings.Add(new HadBriefingRow(b, (br, posted) => _store.SetBriefingReport(br, posted)));
            Raise(nameof(HasBriefings));
        }
        foreach (var r in Briefings) r.Update(now);
    }

    string? _shotsKey; long _shotsAt; int _shotsCache;
    /// <summary>Считает кадры в папке события; страница обновляется раз в секунду, поэтому обход диска не чаще раза в 4 секунды.</summary>
    int CountShots(HadEvent e)
    {
        var key = e.Week + "/" + e.Name;
        var tick = Environment.TickCount64;
        if (key == _shotsKey && tick - _shotsAt < 4000) return _shotsCache;
        _shotsKey = key; _shotsAt = tick; _shotsCache = CountShotsNow(e);
        return _shotsCache;
    }

    int CountShotsNow(HadEvent e)
    {
        try
        {
            var dir = Path.Combine(_s.RootFolder, e.Week, _s.HadFolderOf(e.Kind), e.Name);
            return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.png", SearchOption.AllDirectories).Count() : 0;
        }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    void RebuildPeople(HadEvent e)
    {
        var sig = e.People.Count * 1000 + e.People.Sum(p => (int)p.Outcome) * 10 + e.ActiveIndex * 100000 + e.People.Count(p => p.DoneMsk != null) * 10000
                  + e.People.Count(p => p.Excluded) * 7;
        if (sig == _lastPeople && People.Count == e.People.Count && ReferenceEquals(_peopleOf, e)) return;
        _lastPeople = sig; _peopleOf = e;
        People.Clear();
        foreach (var p in e.People)
        {
            var person = p;
            var buttons = OutcomeChoices(e.Kind).Select(c =>
                new HadOutcomeButton(c.Label, c.Value, new RelayCommand(() => SetOutcome(person, c.Value))) { IsCurrent = p.Outcome == c.Value }).ToList();
            var status = e.Kind == HadKind.Absence ? ""
                : e.Kind == HadKind.Radio && p.DoneMsk != null ? "круг пройден ✓"
                : ReferenceEquals(p, e.CurrentPerson) ? "● кадры идут сюда"
                : e.Kind == HadKind.Radio ? "в очереди" : "";
            People.Add(new HadPersonRow(p, HadNaming.PersonDir(e, p), p.StartedMsk.ToString("HH:mm", CultureInfo.InvariantCulture), buttons, status,
                new RelayCommand(() => BeginEdit(person)), new RelayCommand(() => RemovePerson(person))));
        }
    }

    static IReadOnlyList<Choice<HadOutcome>> OutcomeChoices(HadKind k) => k == HadKind.Radio
        ? new[] { new Choice<HadOutcome>("Ответил", HadOutcome.Answered), new Choice<HadOutcome>("Не ответил", HadOutcome.NoAnswer) }
        : new[] { new Choice<HadOutcome>("Чисто", HadOutcome.Clean), new Choice<HadOutcome>("Нарушение", HadOutcome.Violation), new Choice<HadOutcome>("Отказ", HadOutcome.Refused) };

    string _counter = "";
    /// <summary>Рация: «В отчёте: 2 из 5 (нужно от 3)» — счётчик и лимит активного отчёта (от 3 до 5 человек).</summary>
    public string PeopleCounterText { get => _counter; private set { if (Set(ref _counter, value)) Raise(nameof(HasPeopleCounter)); } }
    public bool HasPeopleCounter => _counter.Length > 0;

    string _nextCall = "";
    /// <summary>Рация: «Следующего сотрудника можно вызвать через 4:12» — пауза после «10-4».</summary>
    public string NextCallText { get => _nextCall; private set { if (Set(ref _nextCall, value)) Raise(nameof(HasNextCall)); } }
    public bool HasNextCall => _nextCall.Length > 0;

    string _planned = "";
    /// <summary>Забронированные заранее проверки (прогулы со временем в будущем).</summary>
    public string PlannedText { get => _planned; private set { if (Set(ref _planned, value)) Raise(nameof(HasPlanned)); } }
    public bool HasPlanned => _planned.Length > 0;

    void RefreshTiles(DateTime now)
    {
        var planned = _store.Data.HadEvents.Where(e => e.StartMsk > now && e.EndedAtMsk == null).OrderBy(e => e.StartMsk)
            .Select(e => $"{_s.HadLabelOf(e.Kind)} · {e.StartMsk:dd.MM HH:mm}" + (e.Kind == HadKind.Absence ? $" · {Routes.First(r => r.Value == (e.Route ?? HadRoute.LosSantos)).Label}" : ""))
            .ToList();
        PlannedText = planned.Count == 0 ? "" : "Запланировано: " + string.Join("; ", planned);
        var week = Week(now);
        foreach (var t in Tiles)
        {
            var done = _store.Data.HadEvents.Where(e => e.Week == week && e.Kind == t.Kind && e.StartMsk <= now).ToList();   // идущие события тоже в счёт: так же считает отчёт недели
            int units = done.Sum(HadRules.Units);
            // Норма берётся из профиля отдела, как в отчёте: у старшего состава и рация, и прогулы больше.
            int? norm = t.Kind switch
            {
                HadKind.Radio => DepartmentProfiles.CounterNorm(_s.Department, _s.Rank, _s.SeniorRank, PointTable.Had.Radio),
                HadKind.Absence => DepartmentProfiles.CounterNorm(_s.Department, _s.Rank, _s.SeniorRank, PointTable.Had.Absence),
                _ => null,
            };
            var ok = norm is { } nm && units >= nm ? " ✓" : "";
            t.Progress = t.Kind switch
            {
                HadKind.Radio when norm is { } r => $"На неделе: {units} из {r} человек{ok}",
                HadKind.Absence when norm is { } a => $"На неделе: {units} из {a}{ok}",
                HadKind.Absence => $"На неделе: {units} маршрутов",
                _ => $"На неделе: {units} чел.",
            };
            if (t.Kind == HadKind.Absence && DepartmentProfiles.RoutePerNorm(_s.Department, _s.Rank, _s.SeniorRank) is { } per)
            {
                var got = HadRules.AbsenceRouteCounts(_store.Data.HadEvents, week, now);
                string Mark(HadRoute r) => per <= 1 ? (got[(int)r] >= 1 ? " ✓" : " —") : $" {Math.Min(got[(int)r], per)}/{per}{(got[(int)r] >= per ? " ✓" : "")}";
                t.Note = "Маршруты: " + string.Join(" · ", Routes.Select(r => r.Label + Mark(r.Value)));
            }
            else
            t.Note = t.Kind == HadKind.Radio && _store.ResumableRadio(week, now) is { } rr && !_store.RunningHad(now).Any(e => e.Kind == HadKind.Radio)
                ? $"«Начать» продолжит {rr.Name}: в отчёте пока {HadRules.Units(rr)} из {HadRules.RadioMinPeople}" : "";
            var wait = HadRules.EventWait(t.Kind, _store.Data.HadEvents, now);
            t.Wait = wait > TimeSpan.Zero ? $"Откат: ещё {(int)Math.Ceiling(wait.TotalMinutes)} мин." : "";
            t.CanStart = wait == TimeSpan.Zero && !_store.RunningHad(now).Any(e => e.Kind == t.Kind);
        }
    }

    void RefreshRecent(DateTime now)
    {
        var week = Week(now);
        var rows = _store.Data.HadEvents.Where(e => e.Week == week && (e.EndedAtMsk != null || e.IsExpiredAt(now))).OrderByDescending(e => e.StartMsk).ToList();
        if (Recent.Count == rows.Count && Recent.Select(r => r.Event.Name).SequenceEqual(rows.Select(r => r.Name))) return;
        Recent.Clear();
        foreach (var e in rows)
        {
            var who = e.Kind == HadKind.Absence ? $"маршрут {Routes.First(r => r.Value == (e.Route ?? HadRoute.LosSantos)).Label}" : $"{e.People.Count} чел.";
            Recent.Add(new HadRecentRow(e, $"{_s.HadLabelOf(e.Kind)} · {TimeText.Range(e.StartMsk, e.EndedAtMsk ?? e.EffectiveEnd)} · {who}", SetReport));
        }
        Raise(nameof(HasNoRecent));
    }
}

/// <summary>Вкладка идущего события на странице «Работа отдела».</summary>
public sealed class HadTabVM
{
    public HadTabVM(string title, bool focused, ICommand select) { Title = title; IsFocused = focused; SelectCommand = select; }
    public string Title { get; }
    public bool IsFocused { get; }
    public ICommand SelectCommand { get; }
}
