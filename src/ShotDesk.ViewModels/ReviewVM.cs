using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Кнопка действия в окне «На проверку».</summary>
public sealed class ReviewActionVM
{
    public ReviewActionVM(ActionKind kind, string label, int number, int hue = -1)
    {
        Kind = kind; Label = label; Number = number; HueIndex = hue;
        Caption = number <= 9 ? $"{number}  {label}" : label;
    }
    public ActionKind Kind { get; }
    public string Label { get; }
    public int Number { get; }
    public int HueIndex { get; }
    public string KeyText => Number <= 9 ? Number.ToString() : "";
    /// <summary>Подпись на кнопке: цифра горячей клавиши и название.</summary>
    public string Caption { get; }
}

/// <summary>
/// Разбор папок «На проверку»: кадры по одному, крупно, с причиной.
/// Кнопка действия переносит кадр в нужную папку (неделя, ранг и смена определяются сами), «Удалить» отправляет в корзину.
/// </summary>
public sealed class ReviewVM : ObservableObject
{
    readonly Settings _s;
    readonly MoveService _mover;
    readonly ITrash _trash;
    readonly ReviewLog _log;
    List<string> _files = new();
    // время кадра по пути: при отмене или удалении список перечитывается, но файлы не меняются, читать их заново незачем
    readonly Dictionary<string, DateTime> _times = new(StringComparer.OrdinalIgnoreCase);
    int _index;
    int _moves;
    string _status = "";

    public ReviewVM(Settings s, MoveService mover, ITrash trash, ReviewLog log)
    {
        _s = s; _mover = mover; _trash = trash; _log = log;
        Actions = s.ShownActions().Select((a, i) => new ReviewActionVM(a.Kind, a.Label, i + 1, ActionPalette.HueOf(s, a.Kind))).ToList();
        AssignCommand = new RelayCommand<ReviewActionVM>(a => { if (a != null) Assign(a.Kind); });
        DeleteCommand = new RelayCommand(Delete);
        NextCommand = new RelayCommand(() => Move(1));
        PrevCommand = new RelayCommand(() => Move(-1));
        UndoCommand = new RelayCommand(Undo);
        CloseCommand = new RelayCommand(() => Closed?.Invoke());
        PopOutCommand = new RelayCommand(() => PopOutRequested?.Invoke());
        ToFolderCommand = new RelayCommand(ToFolder);
        ToBriefingCommand = new RelayCommand(ToBriefing);
        ToDutyCommand = new RelayCommand(ToDuty);
        ToHadCommand = new RelayCommand(ToHad);
        Reload(null);
    }

    public IReadOnlyList<ReviewActionVM> Actions { get; }
    public ICommand AssignCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand PrevCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand PopOutCommand { get; }
    /// <summary>Показывать кнопку «в отдельном окне»: только на странице главного окна.</summary>
    public bool CanPopOut { get; set; }
    public event Action? PopOutRequested;
    public ICommand ToFolderCommand { get; }
    public ICommand ToBriefingCommand { get; }
    public ICommand ToDutyCommand { get; }
    public ICommand ToHadCommand { get; }
    /// <summary>Кнопка «В событие» (рация, прогулы, инвентарь) есть только в отделе HAD.</summary>
    public bool IsHad => _s.Department == Department.HAD;
    /// <summary>Выбор дежурства из списка имён; задаётся приложением.</summary>
    public Func<IReadOnlyList<string>, string?>? PickDuty { get; set; }
    public Func<IReadOnlyList<string>, string?>? PickHadEvent { get; set; }
    /// <summary>Выбор брифинга из списка имён; задаётся приложением.</summary>
    public Func<IReadOnlyList<string>, string?>? PickBriefing { get; set; }
    /// <summary>Вопрос «да/нет» (предупреждение, что кадр снят вне брифинга); задаётся приложением.</summary>
    public Func<string, bool>? Confirm { get; set; }
    /// <summary>Выбор своей папки (например, «Документы»); задаётся приложением.</summary>
    public Func<IReadOnlyList<string>, Func<string, string?>, string?>? PickFolder { get; set; }

    public event Action? Closed;
    /// <summary>Файлы изменились (перенос, удаление, отмена): главное окно обновляет дерево.</summary>
    public event Action? Changed;
    public event Action<string>? OpenFileRequested;

    public string? CurrentPath => _index >= 0 && _index < _files.Count ? _files[_index] : null;
    public bool HasItems => _files.Count > 0;
    public bool IsEmpty => _files.Count == 0;
    public int Total => _files.Count;
    public bool CanUndo => _moves > 0;
    public string Status { get => _status; private set => Set(ref _status, value); }

    public string CounterText => HasItems ? $"{_index + 1} из {_files.Count}" : "Кадров нет";
    public string ReasonText => CurrentPath is { } p
        ? _log.Get(System.IO.Path.GetFileName(p)) ?? "Причина не сохранена: кадр попал сюда раньше или перенесён вручную"
        : "";
    public string TimeText => Meta()?.Time is { } t ? t.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) + " (МСК)" : "";
    public string PlaceText => Meta()?.Place is { } pl ? _s.PlaceNames[pl] : "не определено";
    public string FileName => CurrentPath == null ? "" : System.IO.Path.GetFileName(CurrentPath);

    ShotMeta? Meta() => CurrentPath == null ? null : ShotMetaReader.Read(_s.RootFolder, CurrentPath, _s);

    /// <summary>Перечитывает папки «На проверку»; старые кадры идут первыми.</summary>
    public void Reload(string? keepPath)
    {
        _files = LibraryScanner.ReviewFiles(_s.RootFolder, _s)
            .Select(f => (f, t: TimeOf(f)))
            .OrderBy(x => x.t).ThenBy(x => x.f, StringComparer.Ordinal)
            .Select(x => x.f).ToList();
        _index = keepPath != null && _files.IndexOf(keepPath) is var i && i >= 0 ? i : Math.Min(_index, Math.Max(0, _files.Count - 1));
        RaiseAll();
    }

    DateTime TimeOf(string f)
    {
        if (_times.TryGetValue(f, out var cached)) return cached;
        var t = ShotMetaReader.Read(_s.RootFolder, f, _s).Time ?? MoveService.FileTimeMsk(f);
        _times[f] = t;
        return t;
    }

    void RaiseAll()
    {
        Raise(nameof(CurrentPath)); Raise(nameof(HasItems)); Raise(nameof(IsEmpty)); Raise(nameof(Total));
        Raise(nameof(CounterText)); Raise(nameof(ReasonText)); Raise(nameof(TimeText)); Raise(nameof(PlaceText));
        Raise(nameof(FileName)); Raise(nameof(CanUndo));
    }

    void Move(int delta)
    {
        if (_files.Count == 0) return;
        _index = (_index + delta + _files.Count) % _files.Count;
        Status = "";
        RaiseAll();
    }

    /// <summary>Горячая клавиша 1–9: действие по номеру.</summary>
    public void AssignByNumber(int n)
    {
        var a = Actions.FirstOrDefault(x => x.Number == n);
        if (a != null) Assign(a.Kind);
    }

    public void Assign(ActionKind kind)
    {
        if (CurrentPath is not { } path) return;
        var draft = _mover.Suggest(path).Draft with { Action = kind };
        if (draft.Place == null) { Status = "Не удалось определить место по имени файла."; return; }
        var plan = _mover.Plan(path, draft);
        if (!plan.CanMove) { Status = plan.Error ?? "Перенос невозможен."; return; }
        if (!DuplicateGuard.Resolve(_mover, _trash, plan, Confirm, out var dupMsg)) { Status = dupMsg; return; }
        try
        {
            var dest = _mover.Execute(plan);
            _log.Remove(System.IO.Path.GetFileName(path));
            _moves++;
            Status = $"{_s.LabelOf(kind)}: {System.IO.Path.GetRelativePath(_s.RootFolder, System.IO.Path.GetDirectoryName(dest)!)}";
        }
        catch (Exception ex)
        {
            AppLog.Write("Разбор «На проверку»: " + ex);
            Status = "Не удалось перенести: " + ex.Message;
            return;
        }
        RemoveCurrent();
    }

    /// <summary>Кадр не относится к действиям (например, удостоверение): в свою папку.</summary>
    void ToFolder()
    {
        if (CurrentPath is not { } path) return;
        var name = PickFolder?.Invoke(CustomFolders.List(_s.RootFolder, _s), n => CustomFolders.Validate(n, _s));
        if (name == null) return;
        var plan = _mover.PlanToFolder(path, name);
        if (!plan.CanMove) { Status = plan.Error ?? "Перенос невозможен."; return; }
        if (!DuplicateGuard.Resolve(_mover, _trash, plan, Confirm, out var dupMsg)) { Status = dupMsg; return; }
        try
        {
            _mover.Execute(plan);
            _log.Remove(System.IO.Path.GetFileName(path));
            _moves++;
            Status = $"В папку «{name.Trim()}»";
        }
        catch (Exception ex)
        {
            AppLog.Write("Разбор «На проверку»: " + ex);
            Status = "Не удалось перенести: " + ex.Message;
            return;
        }
        RemoveCurrent();
    }

    /// <summary>Кадр относится к брифингу: в папку брифинга, который шёл в момент снимка.</summary>
    void ToBriefing()
    {
        if (CurrentPath is not { } path) return;
        var name = BriefingChoice.Choose(_mover, path, Confirm, PickBriefing, out var msg);
        if (name == null) { if (msg.Length > 0) Status = msg; return; }
        var plan = _mover.PlanToBriefing(path, name);
        if (!plan.CanMove) { Status = plan.Error ?? "Перенос невозможен."; return; }
        if (!DuplicateGuard.Resolve(_mover, _trash, plan, Confirm, out var dupMsg)) { Status = dupMsg; return; }
        try
        {
            _mover.Execute(plan);
            _log.Remove(System.IO.Path.GetFileName(path));
            _moves++;
            Status = $"В брифинг «{name}»";
        }
        catch (Exception ex)
        {
            AppLog.Write("Разбор «На проверку»: " + ex);
            Status = "Не удалось перенести: " + ex.Message;
            return;
        }
        RemoveCurrent();
    }

    /// <summary>Кадр относится к событию отдела: в папку рации/прогулов/инвентаря (и сотрудника).</summary>
    void ToHad()
    {
        if (CurrentPath is not { } path) return;
        var label = HadChoice.Choose(_mover, PickHadEvent ?? PickDuty, out var msg);
        if (label == null) { if (msg.Length > 0) Status = msg; return; }
        var plan = _mover.PlanToHad(path, label);
        if (!plan.CanMove) { Status = plan.Error ?? "Перенос невозможен."; return; }
        if (!DuplicateGuard.Resolve(_mover, _trash, plan, Confirm, out var dupMsg)) { Status = dupMsg; return; }
        try
        {
            _mover.Execute(plan);
            _log.Remove(System.IO.Path.GetFileName(path));
            _moves++;
            Status = $"В «{label}»";
        }
        catch (Exception ex)
        {
            AppLog.Write("Разбор «На проверку»: " + ex);
            Status = "Не удалось перенести: " + ex.Message;
            return;
        }
        RemoveCurrent();
    }

    /// <summary>Кадр относится к дежурству: в папку дежурства, которое шло в момент снимка.</summary>
    void ToDuty()
    {
        if (CurrentPath is not { } path) return;
        var name = DutyChoice.Choose(_mover, path, Confirm, PickDuty, out var msg);
        if (name == null) { if (msg.Length > 0) Status = msg; return; }
        var plan = _mover.PlanToDuty(path, name);
        if (!plan.CanMove) { Status = plan.Error ?? "Перенос невозможен."; return; }
        if (!DuplicateGuard.Resolve(_mover, _trash, plan, Confirm, out var dupMsg)) { Status = dupMsg; return; }
        try
        {
            _mover.Execute(plan);
            _log.Remove(System.IO.Path.GetFileName(path));
            _moves++;
            Status = $"В дежурство «{name}»";
        }
        catch (Exception ex)
        {
            AppLog.Write("Разбор «На проверку»: " + ex);
            Status = "Не удалось перенести: " + ex.Message;
            return;
        }
        RemoveCurrent();
    }

    void Delete()
    {
        if (CurrentPath is not { } path) return;
        try
        {
            _trash.Delete(path);
            _log.Remove(System.IO.Path.GetFileName(path));
            Status = "В корзину: " + System.IO.Path.GetFileName(path);
        }
        catch (Exception ex)
        {
            AppLog.Write("Удаление: " + ex);
            Status = "Не удалось удалить: " + ex.Message;
            return;
        }
        RemoveCurrent();
    }

    void Undo()
    {
        if (_moves == 0) { Status = "Отменять нечего: отменяются только переносы из этого окна."; return; }
        try
        {
            var back = _mover.UndoLast();
            if (back == null) { Status = "Отменять нечего."; return; }
            _moves--;
            Status = "Перенос отменён: кадр вернулся в «На проверку».";
            Reload(back);
            Changed?.Invoke();
        }
        catch (Exception ex) { Status = "Не удалось отменить: " + ex.Message; }
    }

    void RemoveCurrent()
    {
        if (_index >= 0 && _index < _files.Count) _files.RemoveAt(_index);
        if (_index >= _files.Count) _index = Math.Max(0, _files.Count - 1);
        RaiseAll();
        Changed?.Invoke();
    }

    /// <summary>Открыть кадр в просмотрщике Windows.</summary>
    public void OpenCurrent()
    {
        if (CurrentPath is { } p) OpenFileRequested?.Invoke(p);
    }
}
