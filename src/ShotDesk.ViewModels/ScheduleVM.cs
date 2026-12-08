using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

public sealed class ScheduleItemVM
{
    public ScheduleItemVM(string title, string timeText, string statusText, bool canEnd,
        ICommand edit, ICommand end, ICommand delete, ICommand? open = null, bool canEdit = true)
    {
        CanEdit = canEdit;
        Title = title; TimeText = timeText; StatusText = statusText; CanEnd = canEnd;
        EditCommand = edit; EndCommand = end; DeleteCommand = delete;
        OpenCommand = open ?? new RelayCommand(() => { });
    }

    /// <summary>Перейти к папке с кадрами в главном окне.</summary>
    public ICommand OpenCommand { get; }

    public string Title { get; }
    public string TimeText { get; }
    public string StatusText { get; }
    public bool CanEnd { get; }
    /// <summary>Изменить можно брифинг и дежурство; события HAD только завершают и убирают.</summary>
    public bool CanEdit { get; }
    public ICommand EditCommand { get; }
    public ICommand EndCommand { get; }
    public ICommand DeleteCommand { get; }
}

/// <summary>Окно «Расписание»: все брифинги и дежурства с возможностью изменить, завершить и убрать.</summary>
public sealed class ScheduleVM : ObservableObject
{
    readonly Settings _s;
    readonly ScheduleStore _store;
    readonly AppState _state;
    readonly Func<DateTime> _now;
    readonly Func<string, bool> _confirm;
    readonly Action? _onChanged;
    readonly Action<string>? _report;
    readonly Action<string>? _deleteFolder;

    public ScheduleVM(Settings s, ScheduleStore store, AppState state, Func<DateTime> now,
        Func<string, bool>? confirm = null, Action? onChanged = null, Action<string>? report = null,
        Action<string>? deleteFolder = null)
    {
        _report = report; _deleteFolder = deleteFolder;
        _s = s; _store = store; _state = state; _now = now;
        _confirm = confirm ?? (_ => true);
        _onChanged = onChanged;
        Refresh();
    }

    public ObservableCollection<ScheduleItemVM> Briefings { get; } = new();
    public ObservableCollection<ScheduleItemVM> Duties { get; } = new();
    public ObservableCollection<ScheduleItemVM> HadEvents { get; } = new();
    /// <summary>События HAD по видам: у каждого вида свой короткий список под своим заголовком.</summary>
    public ObservableCollection<ScheduleItemVM> HadRadio { get; } = new();
    public ObservableCollection<ScheduleItemVM> HadAbsence { get; } = new();
    public ObservableCollection<ScheduleItemVM> HadItems { get; } = new();
    public bool HasHadRadio => HadRadio.Count > 0;
    public bool HasHadAbsence => HadAbsence.Count > 0;
    public bool HasHadItems => HadItems.Count > 0;

    bool _onlyThisWeek = true;
    /// <summary>По умолчанию в расписании только текущая неделя: прошлые недели не загромождают список. Выключатель показывает всё.</summary>
    public bool OnlyThisWeek { get => _onlyThisWeek; set { if (Set(ref _onlyThisWeek, value)) Refresh(); } }
    /// <summary>Раздел событий HAD показывается в отделе HAD или если такие события уже есть.</summary>
    public bool ShowHad => _s.Department == Department.HAD || HadEvents.Count > 0;
    public bool HasNoHad => HadEvents.Count == 0;
    public bool HasNoBriefings => Briefings.Count == 0;
    public bool HasNoDuties => Duties.Count == 0;
    /// <summary>Показывать нечего ни в одном списке: вместо трёх пустых карточек — одно сообщение.</summary>
    public bool IsBlank => HasNoBriefings && HasNoDuties && HasNoHad;
    public bool HasAny => !IsBlank;
    public string BlankTitle => _onlyThisWeek ? "На этой неделе пусто" : "Расписание пусто";
    public string BlankText =>
        "Брифинг: «+\u00A0Брифинг» в шапке или Ctrl+B. Дежурство: «+\u00A0Дежурство» или Ctrl+D."
        + (ShowHad ? " Проверки запускаются в «Работе отдела»." : "")
        + (_onlyThisWeek && HasAnyRecords ? " Прошлые недели видны, если выключить «Только текущая неделя»." : "");
    bool HasAnyRecords => _store.Data.Briefings.Count + _store.Data.Duties.Count + _store.Data.HadEvents.Count > 0;

    ICommand? _close;
    public ICommand CloseCommand => _close ??= new RelayCommand(() => Closed?.Invoke());
    public event Action? Closed;
    /// <summary>Окну нужно показать форму изменения.</summary>
    public event Action<NewBriefingVM>? EditBriefingRequested;
    public event Action<NewDutyVM>? EditDutyRequested;
    /// <summary>Нужно показать в главном окне папку брифинга или дежурства (полный путь).</summary>
    public event Action<string>? OpenFolderRequested;

    public void Refresh()
    {
        var now = _now();
        var calendarWeek = TimeRules.WeekFolder(now);
        var thisWeek = TimeRules.WeekFolder(now, _state.ForcedMonday);   // при «Новой неделе» это следующая
        bool Shown(string week) => !_onlyThisWeek || week == calendarWeek || week == thisWeek;
        Briefings.Clear();
        foreach (var b in _store.Data.Briefings.Where(x => Shown(x.Week)).OrderByDescending(x => x.StartMsk).ToList())
        {
            var active = now >= b.StartMsk && now < b.EndMsk;
            var status = now < b.StartMsk ? "впереди" : active ? "идёт" : "завершён";
            var br = b;
            Briefings.Add(new ScheduleItemVM(br.Name, Range(br.StartMsk, br.EndMsk), status, active,
                new RelayCommand(() => EditBriefing(br)),
                new RelayCommand(() => EndBriefing(br)),
                new RelayCommand(() => DeleteBriefing(br)),
                new RelayCommand(() => OpenFolderRequested?.Invoke(Path.Combine(_s.RootFolder, br.Week, _s.BriefingFolderIn(br.Week), br.Name)))));
        }

        Duties.Clear();
        foreach (var d in _store.Data.Duties.Where(x => Shown(x.Week)).OrderByDescending(x => x.StartMsk).ToList())
        {
            var active = d.IsActiveAt(now) && now < d.EffectiveEndAt(now);
            var status = now < d.StartMsk ? "впереди" : active ? (d.IsPausedAt(now) ? "на паузе" : "идёт") : "завершено";
            var du = d;
            Duties.Add(new ScheduleItemVM(du.Name, Range(du.StartMsk, du.EffectiveEndAt(now)), status, active,
                new RelayCommand(() => EditDuty(du)),
                new RelayCommand(() => EndDuty(du)),
                new RelayCommand(() => DeleteDuty(du)),
                new RelayCommand(() => OpenFolderRequested?.Invoke(Path.Combine(_s.RootFolder, du.Week, _s.DutyFolder, du.Name)))));
        }
        HadEvents.Clear(); HadRadio.Clear(); HadAbsence.Clear(); HadItems.Clear();
        foreach (var h in _store.Data.HadEvents.Where(x => Shown(x.Week)).OrderByDescending(x => x.StartMsk).ToList())
        {
            var active = h.EndedAtMsk == null && h.IsActiveAt(now);
            var status = active ? "идёт" : h.EndedAtMsk == null ? "не завершено" : "завершено";
            var who = h.Kind == HadKind.Absence ? "" : $" · {h.People.Count} чел.";
            var ev = h;
            var item = new ScheduleItemVM(ev.Name, Range(ev.StartMsk, ev.EndedAtMsk ?? ev.StartMsk) + who, status, ev.EndedAtMsk == null,
                new RelayCommand(() => { }),
                new RelayCommand(() => EndHad(ev)),
                new RelayCommand(() => DeleteHad(ev)),
                new RelayCommand(() => OpenFolderRequested?.Invoke(Path.Combine(_s.RootFolder, ev.Week, _s.HadFolderOf(ev.Kind), ev.Name))),
                canEdit: false);
            HadEvents.Add(item);
            (ev.Kind switch { HadKind.Radio => HadRadio, HadKind.Absence => HadAbsence, _ => HadItems }).Add(item);
        }
        Raise(nameof(HasHadRadio)); Raise(nameof(HasHadAbsence)); Raise(nameof(HasHadItems));
        Raise(nameof(HasNoBriefings));
        Raise(nameof(HasNoDuties));
        Raise(nameof(HasNoHad));
        Raise(nameof(ShowHad));
        Raise(nameof(IsBlank)); Raise(nameof(HasAny)); Raise(nameof(BlankTitle)); Raise(nameof(BlankText));
    }

    static string Range(DateTime a, DateTime b) => TimeText.Range(a, b);

    /// <summary>Действие над расписанием: сбой записи не роняет окно, а сообщается человеку.</summary>
    void Do(Action action, string what)
    {
        try { action(); }
        catch (Exception ex)
        {
            AppLog.Write($"Расписание ({what}): {ex}");
            _report?.Invoke($"Не удалось {what}: {ex.Message}");
        }
        Changed();
    }

    void Changed()
    {
        Refresh();
        _onChanged?.Invoke();
    }

    void EditBriefing(Briefing b)
    {
        var vm = new NewBriefingVM(_s, _store, _state, _now, b);
        vm.Closed += saved => { if (saved != null) Changed(); };
        EditBriefingRequested?.Invoke(vm);
    }

    void EditDuty(Duty d)
    {
        var vm = new NewDutyVM(_s, _store, _state, _now, d);
        vm.Closed += saved => { if (saved != null) Changed(); };
        EditDutyRequested?.Invoke(vm);
    }

    void EndBriefing(Briefing b)
    {
        if (!_confirm($"Завершить брифинг {b.Name} сейчас? Папка и скриншоты останутся.")) return;
        Do(() => _store.EndBriefing(b, _now()), "завершить брифинг");
    }

    void EndDuty(Duty d)
    {
        if (!_confirm($"Завершить дежурство {d.Name} сейчас? Папка и скриншоты останутся.")) return;
        Do(() => _store.End(d, _now()), "завершить дежурство");
    }

    void EndHad(HadEvent e)
    {
        if (!_confirm($"Завершить событие {e.Name} сейчас? Папка и скриншоты останутся.")) return;
        Do(() => HadFinish.Run(_store, _s, e, _now()), "завершить событие");
    }

    void DeleteHad(HadEvent e)
    {
        if (!_confirm($"Убрать событие {e.Name} из расписания? {FolderNote()}")) return;
        var dir = HadFinish.EventDir(_s, e);
        Do(() => { _store.RemoveHad(e); DropFolder(dir); }, "убрать событие");
    }

    void DeleteBriefing(Briefing b)
    {
        if (!_confirm($"Убрать брифинг {b.Name} из расписания? {FolderNote()}")) return;
        var dir = System.IO.Path.Combine(_s.RootFolder, b.Week, _s.BriefingFolderIn(b.Week), b.Name);
        Do(() => { _store.RemoveBriefing(b); DropFolder(dir); }, "убрать брифинг");
    }

    void DeleteDuty(Duty d)
    {
        if (!_confirm($"Убрать дежурство {d.Name} из расписания? {FolderNote()}")) return;
        var dir = System.IO.Path.Combine(_s.RootFolder, d.Week, _s.DutyFolder, d.Name);
        Do(() => { _store.RemoveDuty(d); DropFolder(dir); }, "убрать дежурство");
    }

    string FolderNote() => _deleteFolder == null
        ? "Папка со скриншотами останется на диске."
        : "Папка события со всеми скриншотами уйдёт в корзину.";

    /// <summary>Папка убранного события уходит в корзину (если приложение это подключило и папка есть).</summary>
    void DropFolder(string dir)
    {
        if (_deleteFolder != null && System.IO.Directory.Exists(dir)) _deleteFolder(dir);
    }
}
