using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Часть главного окна: строка состояния, проверки камеры и копии, настройки, переходы между папками, страницы отделов. Поля, конструктор и общие помощники лежат в MainViewModel.cs.</summary>
public sealed partial class MainViewModel
{
    // ---- строка состояния: брифинг, дежурство, бодикамера ----------------
    string _briefingStatus = "Брифинг: нет", _dutyStatus = "Дежурство: нет", _cameraStatus = "Бодикамера: проверка ещё не выполнялась";
    public string BriefingStatus { get => _briefingStatus; private set => Set(ref _briefingStatus, value); }
    public string DutyStatus { get => _dutyStatus; private set => Set(ref _dutyStatus, value); }
    public string CameraStatus { get => _cameraStatus; private set => Set(ref _cameraStatus, value); }
    public void SetCameraStatus(string text) { CameraStatus = text; _diag?.SetStatus(text); }
    public void SetStatus(string text) => StatusText = text;

    public void UpdateScheduleStatus()
    {
        if (_schedule == null) return;
        BriefingStatus = ScheduleStatus.Briefing(_schedule, _now);
        DutyStatus = ScheduleStatus.Duty(_schedule, _s, _now);
        DutyCard.Update(_now, true);
    }

    /// <summary>Окну нужно показать диалог или панель.</summary>
    public event Action<NewBriefingVM>? NewBriefingRequested;
    public event Action<NewDutyVM>? NewDutyRequested;
    public event Action<DutyPanelVM>? DutyPanelRequested;
    public event Action<ScheduleVM>? ScheduleRequested;
    public event Action<SettingsVM>? SettingsRequested;
    /// <summary>Настройки просят показать плашку поверх игры для расстановки мышью.</summary>
    public event Action<SettingsVM>? HudPlaceRequested;

    /// <summary>Журнал проверок бодикамеры; заполняется приложением.</summary>
    public CameraCheckLog CameraLog { get; } = new();
    /// <summary>Приложение выполняет проверку через N секунд (0 — сразу).</summary>
    public Action<int>? CheckCameraRequested { get; set; }
    /// <summary>Приложение показывает тестовую карточку: camera, cameraon, duty, soon, missed, summary, saved, review.</summary>
    public Action<string>? TestCardRequested { get; set; }
    CameraDiagVM? _diag;

    /// <summary>Скопировать в буфер отчёт для разработчика (собирает приложение).</summary>
    public Action? CopyReportRequested { get; set; }
    /// <summary>Сделать резервную копию сейчас; возвращает текст результата.</summary>
    public Func<string>? BackupNowRequested { get; set; }
    /// <summary>Список копий и восстановление выбранной (приложение перезапускается).</summary>
    public Func<IReadOnlyList<BackupInfo>>? ListBackupsRequested { get; set; }
    public Action<string>? RestoreBackupRequested { get; set; }

    void OpenCameraDiag()
    {
        if (_page is CameraDiagVM) return;
        var vm = new CameraDiagVM(CameraLog, CameraStatus, secs => CheckCameraRequested?.Invoke(secs), key => TestCardRequested?.Invoke(key));
        vm.CopyReportAction = () => CopyReportRequested?.Invoke();
        _diag = vm;
        vm.CloseRequested += () => { vm.Detach(); if (ReferenceEquals(_diag, vm)) _diag = null; PageClosed(vm); };
        ShowPage(vm, compact: true, maxWidth: 720);
    }
    /// <summary>Окно настроек сохранило изменения.</summary>
    public event Action<SettingsSaveResult>? SettingsApplied;
    public IAutoStart? AutoStart { get; set; }

    /// <summary>Приложение сообщает, что настройки изменены: обновляет дерево и статус.</summary>
    public void NotifySettingsApplied(SettingsSaveResult r)
    {
        RecomputePoints();           // ранг, отдел или цель недели могли измениться
        Raise(nameof(Rank));
        Raise(nameof(HotkeyHint));   // клавиши могли измениться: подсказка внизу справа
        Raise(nameof(IsHad));
        Raise(nameof(IsPsed));
        ((RelayCommand)OpenPsedChecksCommand).RaiseCanExecuteChanged();        // отдел мог смениться: кнопка «Работа отдела»
        ((RelayCommand)OpenHadWorkCommand).RaiseCanExecuteChanged();
        Refresh();
        StatusText = r.Warning.Length > 0 ? "Настройки сохранены. " + r.Warning : "Настройки сохранены.";
        SettingsApplied?.Invoke(r);
    }

    void OpenNewBriefing()
    {
        if (_schedule == null) return;
        var vm = new NewBriefingVM(_s, _schedule, _state, () => _now);
        vm.Closed += b =>
        {
            if (b == null) return;
            StatusText = $"Брифинг создан: {b.Name}";
            UpdateScheduleStatus();
        };
        NewBriefingRequested?.Invoke(vm);
        vm.Closed += _ => PageClosed(vm);
        ShowPage(vm, compact: true, closeOnScrim: false);
    }

    void OpenNewDuty()
    {
        if (_schedule == null) return;
        var vm = new NewDutyVM(_s, _schedule, _state, () => _now);
        vm.Closed += d =>
        {
            if (d == null) return;
            StatusText = $"Дежурство создано: {d.Name}";
            UpdateScheduleStatus();
        };
        NewDutyRequested?.Invoke(vm);
        vm.Closed += _ => PageClosed(vm);
        ShowPage(vm, closeOnScrim: false, compact: true);
    }

    void OpenSettings()
    {
        if (_page is SettingsVM) return;
        ShowSettings(0);
    }

    void ShowSettings(int section)
    {
        var vm = new SettingsVM(_s, _settingsPath, AutoStart) { Section = section };
        // «Отменить»: та же страница со свежими значениями, без вопроса о несохранённом
        vm.RevertAction = () => { if (!ReferenceEquals(_page, vm)) return; _pageKeepOnScrim = false; ShowSettings(vm.Section); };
        vm.Saved += NotifySettingsApplied;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SettingsVM.ThemeMode) or nameof(SettingsVM.ThemeScheme)) ThemePreviewChanged?.Invoke();
        };
        vm.HudPlaceAction = v => HudPlaceRequested?.Invoke(v);
        vm.CopyReportAction = () => CopyReportRequested?.Invoke();
        vm.BackupNowAction = () => BackupNowRequested?.Invoke() ?? "";
        vm.AppVersion = AppVersion;
        vm.ActiveUiStyle = ActiveUiStyle;
        vm.Cloud = Cloud; vm.OpenUrlAction = OpenUrl; vm.CloudPendingCount = () => Sync?.Pending ?? 0;
        vm.CheckUpdatesFunc = async src => await CheckUpdatesAsync(src);
        vm.ListBackupsFunc = () => ListBackupsRequested?.Invoke() ?? Array.Empty<BackupInfo>();
        vm.ConfirmFunc = t => Confirm?.Invoke(t) ?? true;
        vm.RestoreBackupAction = name => RestoreBackupRequested?.Invoke(name);
        vm.AuditFactory = () => new LibraryAudit(_s, _trash);
        SettingsRequested?.Invoke(vm);
        vm.Closed += _ => PageClosed(vm);
        ShowPage(vm, closeOnScrim: false);
    }

    /// <summary>Перейти в окне программы к папке (например, брифинга или дежурства из расписания).</summary>
    public void GoToFolder(string path)
    {
        if (!Directory.Exists(path)) { StatusText = "Папки ещё нет: в неё пока не попал ни один кадр."; return; }
        var root = Path.GetFullPath(_s.RootFolder).TrimEnd('\\', '/');
        var dir = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(dir) && Path.GetFullPath(dir).TrimEnd('\\', '/').Length > root.Length)
        {
            _expanded.Add(dir);
            dir = Path.GetDirectoryName(dir);
        }
        Refresh();                                              // папка могла появиться уже после последнего обновления
        var row = Rows.FirstOrDefault(r => r.Kind == RowKind.Folder && string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        if (row == null) { StatusText = "Не удалось найти папку в дереве."; return; }
        SelectedRow = row;
    }

    void OpenSchedule()
    {
        if (_schedule == null) return;
        if (_page is ScheduleVM) return;
        var vm = new ScheduleVM(_s, _schedule, _state, () => _now,
            text => Confirm?.Invoke(text) ?? true, UpdateScheduleStatus, ReportError,
            p => { _trash.Delete(p); Refresh(); });
        vm.Closed += () => PageClosed(vm);
        vm.OpenFolderRequested += p => { vm.CloseCommand.Execute(null); GoToFolder(p); };
        // изменение брифинга или дежурства из расписания: форма открывается поверх, после неё возвращается расписание
        vm.EditBriefingRequested += d => { d.Closed += _ => PageClosed(d); ShowPage(d, compact: true, nested: true, closeOnScrim: false); };
        vm.EditDutyRequested += d => { d.Closed += _ => PageClosed(d); ShowPage(d, compact: true, nested: true, closeOnScrim: false); };
        ScheduleRequested?.Invoke(vm);
        ShowPage(vm);
    }

    /// <summary>Страница «Работа отдела» открыта: приложение обновляет её раз в секунду.</summary>
    public event Action<HadWorkVM>? HadWorkRequested;
    void OpenHadWork()
    {
        if (_schedule == null || _page is HadWorkVM) return;
        var vm = new HadWorkVM(_s, _schedule, _state, () => _now, UpdateScheduleStatus, () => _state.Save(_statePath));
        vm.CloseRequested += () => PageClosed(vm);
        // форма новой проверки открывается поверх страницы «Работа отдела», после неё страница возвращается
        vm.NewEventRequested += d => { d.Closed += _ => PageClosed(d); ShowPage(d, compact: true, nested: true, closeOnScrim: false); };
        HadWorkRequested?.Invoke(vm);
        ShowPage(vm, compact: true, maxWidth: 820);
    }

    /// <summary>Страница «Проверки гос. структур» открыта: приложение обновляет её раз в секунду.</summary>
    public event Action<PsedChecksVM>? PsedChecksRequested;
    void OpenPsedChecks()
    {
        if (_schedule == null || _page is PsedChecksVM) return;
        var vm = new PsedChecksVM(_schedule, () => _now, () => { UpdateScheduleStatus(); });
        vm.CloseRequested += () => PageClosed(vm);
        PsedChecksRequested?.Invoke(vm);
        ShowPage(vm, compact: true, maxWidth: 760);
    }

    /// <summary>Клавиша шага: переключает шаг идущего события HAD. Возвращает подпись нового шага или null.</summary>
    public string? HadStepHotkey(int delta)
    {
        if (_schedule == null || !IsHad) return null;
        var label = _schedule.StepActiveHad(_now, delta);
        if (_page is HadWorkVM w) w.Refresh(_now);
        return label;
    }

    void OpenDutyPanel()
    {
        if (_schedule == null) return;
        var duty = _schedule.ActiveDuty(_now)
                   ?? _schedule.Data.Duties.Where(d => d.StartMsk > _now).OrderBy(d => d.StartMsk).FirstOrDefault()
                   ?? _schedule.Data.Duties.OrderBy(d => d.StartMsk).LastOrDefault();
        if (duty == null) { StatusText = "Дежурств пока нет: создайте его кнопкой «+ Дежурство»."; return; }
        if (_page is DutyPanelVM) return;
        var panel = new DutyPanelVM(_s, _schedule, duty, _now, text => Confirm?.Invoke(text) ?? true, ReportError);
        panel.CloseRequested += () => PageClosed(panel);
        DutyPanelRequested?.Invoke(panel);                 // приложение следит за панелью, пока она открыта
        ShowPage(panel, compact: true, maxWidth: 780);
        UpdateScheduleStatus();
    }

    public string HotkeyHint => string.Join("  ·  ", _s.Hotkeys.Select(kv => $"{kv.Value} {_s.PlaceNames[kv.Key]}"));

    public TreeRowVM? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (_rebuilding) return;
            if (Set(ref _selectedRow, value)) LoadFiles();
        }
    }

    public ThumbVM? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (_suspendSelection && value == null) return;   // список перестраивается: выбор не теряем
            if (!Set(ref _selectedFile, value)) return;
            if (value != null) _panelHidden = false;           // выбрали кадр: панель справа снова показывается
            Raise(nameof(HasSelection));
            Raise(nameof(HasNoSelection));
            Raise(nameof(IsSidePanelVisible));
            ShowDetails();
            RetargetTransfer(value);
            if (value != null) _ = AnalyzeAsync(value);
        }
    }
}
