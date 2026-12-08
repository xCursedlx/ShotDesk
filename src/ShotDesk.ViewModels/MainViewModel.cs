using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Главное окно проводника: дерево папок, миниатюры, свойства и перенос. Класс разбит по темам на файлы MainViewModel.*.cs; здесь поля, конструктор, страницы и сообщения.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    const int FileLimit = 500;
    const string ReviewRowPath = "::review";

    readonly Settings _s;
    readonly AppState _state;
    readonly MoveService _mover;
    readonly ITrash _trash;
    readonly IRecognizer? _recognizer;
    readonly PlateClassifier _plates;
    readonly ScheduleStore? _schedule;
    readonly string _settingsPath;
    readonly string _statePath;
    readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);

    FolderNode _tree = new();
    DateTime _now;
    bool _rebuilding;
    TreeRowVM? _selectedRow;
    ThumbVM? _selectedFile;
    ActionKind? _plateAction;
    TransferVM? _transfer;
    bool _panelHidden;
    bool _suspendSelection;
    string? _shownRowPath;
    readonly Dictionary<string, (DateTime Stamp, FrameAnalysis Frame)> _analysisCache = new(StringComparer.OrdinalIgnoreCase);

    string _status = "Готово";
    string _folderTitle = "", _countText = "", _clockText = "", _weekText = "";
    string _actionText = "", _shiftText = "", _placeText = "", _timeText = "";
    string _cameraText = "", _plateText = "", _phoneText = "";
    int _reviewTotal;

    public MainViewModel(Settings s, AppState state, MoveService mover, ITrash trash, IRecognizer? recognizer,
        string settingsPath, string statePath, DateTime nowMsk, ScheduleStore? schedule = null)
    {
        _s = s; _state = state; _mover = mover; _trash = trash; _recognizer = recognizer; _schedule = schedule;
        _settingsPath = settingsPath; _statePath = statePath; _now = nowMsk;
        _plates = new PlateClassifier(s);
        WireFilter();
        DutyCard = new DutyCardVM(s, schedule);

        RefreshCommand = new RelayCommand(Refresh);
        NewWeekCommand = new RelayCommand(ToggleWeek);
        ExpandAllCommand = new RelayCommand(ExpandAll);
        CollapseAllCommand = new RelayCommand(CollapseAll);
        UndoCommand = new RelayCommand(UndoMove);
        DeleteCommand = new RelayCommand(DeleteSelected);
        OpenTransferCommand = new RelayCommand(OpenTransfer);
        NewBriefingCommand = new RelayCommand(OpenNewBriefing, () => _schedule != null);
        NewDutyCommand = new RelayCommand(OpenNewDuty, () => _schedule != null);
        OpenDutyCommand = new RelayCommand(OpenDutyPanel, () => _schedule != null);
        OpenScheduleCommand = new RelayCommand(OpenSchedule, () => _schedule != null);
        OpenSettingsCommand = new RelayCommand(OpenSettings);
        OpenCameraDiagCommand = new RelayCommand(OpenCameraDiag);
        OpenReviewCommand = new RelayCommand(OpenReview);
        OpenReportCommand = new RelayCommand(OpenReport);
        OpenHadWorkCommand = new RelayCommand(OpenHadWork, () => _schedule != null && IsHad);
        OpenPsedChecksCommand = new RelayCommand(OpenPsedChecks, () => _schedule != null && IsPsed);
        NewFolderCommand = new RelayCommand(NewFolder);
        MoveToFolderCommand = new RelayCommand(MoveToFolder);
        MoveToBriefingCommand = new RelayCommand(MoveToBriefing);
        MoveToDutyCommand = new RelayCommand(MoveToDuty);
        MoveToHadCommand = new RelayCommand(MoveToHad);
        ReturnToReviewCommand = new RelayCommand(ReturnToReview);
        CheckUpdatesCommand = new RelayCommand(async () =>
        {
            try { StatusText = await CheckUpdatesAsync(null); }
            catch (Exception ex) { AppLog.Write("Проверка обновлений (кнопка): " + ex); StatusText = "Не удалось проверить обновления: " + ex.Message; }
        });
        InstallUpdateCommand = new RelayCommand(() => { if (_update != null) UpdateInstallRequested?.Invoke(_update); }, () => _update != null && _updProgress == null);
        OpenFileCommand = new RelayCommand(() => { if (_selectedFile != null) OpenFileRequested?.Invoke(_selectedFile.Path); });
        Tick(nowMsk);
        Refresh();
        UpdateScheduleStatus();
    }

    public ObservableCollection<TreeRowVM> Rows { get; } = new();
    public ObservableCollection<ThumbVM> Files { get; } = new();
    public IReadOnlyList<int> Ranks { get; } = Enumerable.Range(1, 14).ToList();

    public ICommand RefreshCommand { get; }
    public ICommand NewWeekCommand { get; }
    public ICommand NewBriefingCommand { get; }
    public ICommand NewDutyCommand { get; }
    public ICommand OpenDutyCommand { get; }
    public ICommand OpenScheduleCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand OpenCameraDiagCommand { get; }
    public ICommand OpenReviewCommand { get; }
    public ICommand OpenReportCommand { get; }
    public ICommand OpenHadWorkCommand { get; }
    public ICommand OpenPsedChecksCommand { get; }
    /// <summary>Выбран отдел HAD: показывается кнопка «Работа отдела».</summary>
    public bool IsHad => _s.Department == Department.HAD;
    public bool IsPsed => _s.Department == Department.PSED;
    public ICommand NewFolderCommand { get; }
    public ICommand MoveToFolderCommand { get; }
    public ICommand MoveToBriefingCommand { get; }
    public ICommand MoveToDutyCommand { get; }
    public ICommand MoveToHadCommand { get; }
    /// <summary>Выбор дежурства из списка имён; задаётся приложением.</summary>
    public Func<IReadOnlyList<string>, string?>? PickDuty { get; set; }
    /// <summary>Выбор события отдела (свой заголовок; без него — выбор дежурства, как раньше).</summary>
    public Func<IReadOnlyList<string>, string?>? PickHadEvent { get; set; }
    /// <summary>Выбор брифинга из списка имён; задаётся приложением.</summary>
    public Func<IReadOnlyList<string>, string?>? PickBriefing { get; set; }
    public ICommand ReturnToReviewCommand { get; }

    /// <summary>Запрос текста (заголовок, подсказка, начальное значение, проверка) → введённое или null.</summary>
    public Func<string, string, string, Func<string, string?>, string?>? PromptText { get; set; }
    /// <summary>Выбор своей папки: существующие и проверка нового имени → имя или null.</summary>
    public Func<IReadOnlyList<string>, Func<string, string?>, string?>? PickFolder { get; set; }

    void NewFolder()
    {
        if (IsPageOpen) return;   // страница поверх окна: клавиша относится к ней, а не к кадру под ней
        var existing = CustomFolders.List(_s.RootFolder, _s);
        var name = PromptText?.Invoke("Новая папка", "Папка появится в корне, рядом с неделями (например, Документы).", "",
            n => CustomFolders.Validate(n, _s, existing));
        if (name == null) return;
        name = name.Trim();
        try { Directory.CreateDirectory(Path.Combine(_s.RootFolder, name)); }
        catch (Exception ex) { StatusText = "Не удалось создать папку: " + ex.Message; return; }
        Refresh();
        StatusText = $"Создана папка «{name}». Перенос в неё: выберите скриншот и нажмите «В папку…».";
    }

    /// <summary>Кадры для действия: все выделенные (если выделено несколько) или выбранный кадр.</summary>
    IReadOnlyList<string> ActionPaths() =>
        _selectedFiles.Count > 1 ? _selectedFiles.Select(f => f.Path).ToList()
        : _selectedFile != null ? new[] { _selectedFile.Path } : Array.Empty<string>();

    void MoveToFolder()
    {
        if (IsPageOpen) return;   // страница поверх окна: клавиша относится к ней, а не к кадру под ней
        var paths = ActionPaths();
        if (paths.Count == 0) { StatusText = "Сначала выберите скриншот."; return; }
        var existing = CustomFolders.List(_s.RootFolder, _s);
        var name = PickFolder?.Invoke(existing, n => CustomFolders.Validate(n, _s));
        if (name == null) return;
        if (paths.Count > 1) { ApplyMoveGroup(paths, p => _mover.PlanToFolder(p, name), $"в папку «{name.Trim()}»"); return; }
        ApplyMove(_mover.PlanToFolder(paths[0], name), $"Перенесено в папку «{name.Trim()}»");
    }

    void MoveToBriefing()
    {
        var paths = ActionPaths();
        if (paths.Count == 0) { StatusText = "Сначала выберите скриншот."; return; }
        if (paths.Count > 1)
        {
            var group = BriefingChoice.ChooseForGroup(_mover, paths, PickBriefing, out var gmsg);
            if (group == null) { if (gmsg.Length > 0) StatusText = gmsg; return; }
            var outside = BriefingChoice.OutsideCount(_mover, paths, group);
            ApplyMoveGroup(paths, p => _mover.PlanToBriefing(p, group), $"в брифинг «{group}»",
                outside > 0 ? $"Из них снято не во время этого брифинга: {outside}." : null);
            return;
        }
        var name = BriefingChoice.Choose(_mover, paths[0], Confirm, PickBriefing, out var msg);
        if (name == null) { if (msg.Length > 0) StatusText = msg; return; }
        ApplyMove(_mover.PlanToBriefing(paths[0], name), $"Перенесено в брифинг «{name}»");
    }

    void MoveToDuty()
    {
        var paths = ActionPaths();
        if (paths.Count == 0) { StatusText = "Сначала выберите скриншот."; return; }
        if (paths.Count > 1)
        {
            var group = DutyChoice.ChooseForGroup(_mover, paths, PickDuty, out var gmsg);
            if (group == null) { if (gmsg.Length > 0) StatusText = gmsg; return; }
            var outside = DutyChoice.OutsideCount(_mover, paths, group);
            ApplyMoveGroup(paths, p => _mover.PlanToDuty(p, group), $"в дежурство «{group}»",
                outside > 0 ? $"Из них снято не во время этого дежурства: {outside}." : null);
            return;
        }
        var name = DutyChoice.Choose(_mover, paths[0], Confirm, PickDuty, out var msg);
        if (name == null) { if (msg.Length > 0) StatusText = msg; return; }
        ApplyMove(_mover.PlanToDuty(paths[0], name), $"Перенесено в дежурство «{name}»");
    }

    /// <summary>Скриншоты перетащили на папку в дереве: переносятся туда (Ctrl+Z отменяет).</summary>
    public void MoveFilesToRow(IEnumerable<string> paths, TreeRowVM row)
    {
        if (row.Kind != RowKind.Folder || IsPageOpen) return;
        int moved = 0;
        string? lastError = null;
        foreach (var p in paths.Where(File.Exists).ToList())
        {
            var plan = _mover.PlanToPath(p, row.Path);
            if (!plan.CanMove) { lastError = plan.Error; continue; }
            if (!DuplicateGuard.Resolve(_mover, _trash, plan, Confirm, out var dupMsg)) { lastError = dupMsg; continue; }
            try { _mover.Execute(plan); moved++; }
            catch (Exception ex) { AppLog.Write("Перенос перетаскиванием: " + ex); lastError = "Не удалось перенести: " + ex.Message; }
        }
        if (moved > 0) { StatusText = $"Перенесено в «{row.Title}»: {moved}. Ctrl+Z — отменить."; Refresh(); }
        else if (lastError != null) StatusText = lastError;
    }

    /// <summary>Удаляет папку из дерева (в корзину) вместе со всем содержимым после подтверждения.</summary>
    public void DeleteFolderRow(TreeRowVM row)
    {
        if (row.Kind != RowKind.Folder || row.IsReview || IsPageOpen) return;
        var full = Path.GetFullPath(row.Path).TrimEnd('\\', '/');
        if (string.Equals(full, Path.GetFullPath(_s.RootFolder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return;
        if (!Directory.Exists(full)) { StatusText = "Папка уже удалена."; Refresh(); return; }
        int files = 0;
        try { files = Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Count(); } catch { }
        var what = files == 0 ? "Папка пуста." : $"Внутри файлов: {files}.";
        if (Confirm != null && !Confirm($"Переместить папку «{row.Title}» в корзину? {what}")) return;
        try { _trash.Delete(full); }
        catch (Exception ex) { AppLog.Write("Удаление папки: " + ex); StatusText = "Не удалось удалить папку: " + ex.Message; return; }
        StatusText = $"Папка «{row.Title}» перемещена в корзину.";
        Refresh();
    }

    void MoveToHad()
    {
        var paths = ActionPaths();
        if (paths.Count == 0) { StatusText = "Сначала выберите скриншот."; return; }
        var label = HadChoice.Choose(_mover, PickHadEvent ?? PickDuty, out var msg);
        if (label == null) { if (msg.Length > 0) StatusText = msg; return; }
        if (paths.Count > 1) { ApplyMoveGroup(paths, p => _mover.PlanToHad(p, label), $"в «{label}»"); return; }
        ApplyMove(_mover.PlanToHad(paths[0], label), $"Перенесено в «{label}»");
    }

    void ReturnToReview()
    {
        if (IsPageOpen) return;   // страница поверх окна: клавиша относится к ней, а не к кадру под ней
        var paths = ActionPaths();
        if (paths.Count == 0) { StatusText = "Сначала выберите скриншот."; return; }
        if (paths.Count > 1) { ApplyMoveGroup(paths, p => _mover.PlanReturnToReview(p), "в «На проверку»"); return; }
        ApplyMove(_mover.PlanReturnToReview(paths[0]), "Возвращено в «На проверку»");
    }

    /// <summary>
    /// Групповой перенос: один вопрос на всю группу, потом каждый кадр по своему плану (дубли спрашиваются отдельно).
    /// Все кадры получают общую метку, и «Отменить перенос» возвращает их сразу.
    /// </summary>
    void ApplyMoveGroup(IReadOnlyList<string> paths, Func<string, MovePlan> planFor, string where, string? warn = null)
    {
        var question = $"Перенести {Plural(paths.Count, "кадр", "кадра", "кадров")} {where}?" + (warn != null ? " " + warn : "");
        if (Confirm != null && !Confirm(question)) { StatusText = "Перенос отменён."; return; }
        var batch = Guid.NewGuid().ToString("N");
        int moved = 0; string? lastError = null;
        foreach (var p in paths)
        {
            try
            {
                var plan = planFor(p);
                if (!plan.CanMove) { lastError = plan.Error; continue; }
                if (!DuplicateGuard.Resolve(_mover, _trash, plan, Confirm, out var dupMsg)) { lastError = dupMsg; continue; }
                _mover.Execute(plan, batch);
                moved++;
            }
            catch (Exception ex)
            {
                AppLog.Write("Групповой перенос: " + ex);
                lastError = "Не удалось перенести: " + ex.Message;
            }
        }
        StatusText = GroupResultText(moved, paths.Count, where, lastError);
        if (moved > 0) Refresh();
    }

    static string GroupResultText(int moved, int total, string where, string? lastError) =>
        moved == total ? $"Перенесено {where}: {Plural(moved, "кадр", "кадра", "кадров")}. Ctrl+Z — вернуть все."
        : moved == 0 ? lastError ?? "Перенос невозможен."
        : $"Перенесено {moved} из {total} {where}. Остальные не перенесены: {lastError} Ctrl+Z — вернуть перенесённые.";

    void ApplyMove(MovePlan plan, string okText)
    {
        if (!plan.CanMove) { StatusText = plan.Error ?? "Перенос невозможен."; return; }
        if (!DuplicateGuard.Resolve(_mover, _trash, plan, Confirm, out var dupMsg)) { StatusText = dupMsg; return; }
        try { _mover.Execute(plan); }
        catch (Exception ex) { AppLog.Write("Перенос: " + ex); StatusText = "Не удалось перенести: " + ex.Message; return; }
        StatusText = okText + ". Ctrl+Z — отменить.";
        Refresh();
    }
    /// <summary>Причины отправки кадров «На проверку»; задаётся приложением.</summary>
    public ReviewLog ReviewLog { get; set; } = new();
    public event Action<ReviewVM>? ReviewRequested;
    public string ReviewButtonText => ReviewTotal > 0 ? $"На проверку: {ReviewTotal}" : "На проверку: нет";
    public string ReviewStatus => ReviewTotal > 0 ? $"На проверку: {ReviewTotal}" : "На проверку: нет";

    /// <summary>Отчёт открыт страницей: приложение подключает копирование и сохранение.</summary>
    public event Action<ReportVM>? ReportRequested;
    void OpenReport()
    {
        if (_page is ReportVM) return;
        var vm = new ReportVM(_s, _state, _statePath, _schedule, () => _now) { PersistDelayMs = 500 };
        vm.Closed += () => { vm.FlushPending(); PageClosed(vm); };
        vm.OpenReviewRequested += () => OpenReview();     // из отчёта: разбор заменяет страницу отчёта
        ReportRequested?.Invoke(vm);
        ShowPage(vm);
    }

    object? _page;
    /// <summary>Страница поверх главного окна: разбор «На проверку» или отчёт (null — страниц нет).</summary>
    public object? CurrentPage
    {
        get => _page;
        private set
        {
            var old = _page;
            if (!Set(ref _page, value)) return;
            Raise(nameof(IsPageOpen)); Raise(nameof(CurrentReview)); Raise(nameof(IsReviewOpen)); RaiseSection();
            if (old is SettingsVM || value is SettingsVM) ThemePreviewChanged?.Invoke();   // ушли из настроек — вернуть сохранённую тему
        }
    }
    /// <summary>Тема, выбранная на открытой странице настроек (null — настройки закрыты, действует сохранённая).</summary>
    public (ThemeMode Mode, ThemeScheme Scheme)? ThemePreview
        => (_page as SettingsVM ?? _returnTo as SettingsVM) is { } v ? (v.ThemeMode, v.ThemeScheme) : null;
    public event Action? ThemePreviewChanged;
    public bool IsPageOpen => _page != null;
    /// <summary>Разбор «На проверку», открытый страницей (null — открыта другая страница или никакой).</summary>
    public ReviewVM? CurrentReview => _page as ReviewVM;
    public bool IsReviewOpen => _page is ReviewVM;
    bool _pageFull, _pageCompact, _pageKeepOnScrim;
    double _pageMaxWidth = 1180;
    /// <summary>Наибольшая ширина карточки страницы.</summary>
    public double PageMaxWidth { get => _pageMaxWidth; private set => Set(ref _pageMaxWidth, value); }
    /// <summary>Страница открыта на всё окно (настройка «На проверку» на всё окно); иначе карточка по центру.</summary>
    public bool PageFull { get => _pageFull; private set => Set(ref _pageFull, value); }
    /// <summary>Небольшая форма (новый брифинг, дежурство): карточка по размеру содержимого, а не на всё окно.</summary>
    public bool PageCompact { get => _pageCompact; private set => Set(ref _pageCompact, value); }

    // анимации страниц (берутся из настроек в момент показа)
    public bool AnimationsEnabled => _s.AnimationsEnabled;
    /// <summary>Множитель длительности: быстро 0,55, обычно 1, медленно 1,7.</summary>
    public double AnimationScale => _s.AnimationSpeed switch { 0 => 0.55, 2 => 1.7, _ => 1.0 };
    /// <summary>Непрозрачность затемнения фона (0–255).</summary>
    public byte DimAlpha => _s.PageDim switch { 0 => (byte)0, 1 => (byte)0x55, 3 => (byte)0xCC, _ => (byte)0x99 };

    object? _returnTo;
    bool _returnKeep;
    /// <summary>Уход с открытой страницы потеряет введённое: форма с данными или настройки, где что-то изменили
    /// (настройки без изменений закрываются без вопроса).</summary>
    bool PageHasUnsaved => _pageKeepOnScrim && !(_page is SettingsVM { HasChanges: false });
    /// <summary>Показать страницу. Вложенная (изменение брифинга из расписания) после закрытия возвращает прежнюю страницу.</summary>
    bool ShowPage(object page, bool full = false, bool compact = false, bool nested = false, bool closeOnScrim = true, double maxWidth = 0)
    {
        // новый стиль: форма, открытая поверх раздела-страницы, вкладывается в него — раздел не закрывается и после формы возвращается
        if (!nested && IsNewStyle && _page != null && !ReferenceEquals(_page, page)
            && SectionOf(_page) != SectionFrames && SectionOf(page) == SectionFrames)
            nested = true;
        // Открытая форма с введёнными данными (настройки, новый брифинг или дежурство) не заменяется молча:
        // команда из трея или сочетание клавиш сначала спрашивает.
        if (!nested && _page != null && !ReferenceEquals(_page, page) && PageHasUnsaved
            && Confirm != null && !Confirm("Отбросить несохранённые изменения? Открытая форма будет закрыта без сохранения."))
        {
            StatusText = "Сначала сохраните или закройте открытую форму.";
            return false;
        }
        if (nested) _returnKeep = _pageKeepOnScrim;           // после вложенной формы у страницы под ней та же защита от потери данных
        _returnTo = nested ? _page : null;
        PageFull = full;
        PageCompact = compact;
        PageMaxWidth = maxWidth > 0 ? maxWidth : compact ? 560 : 1180;
        _pageKeepOnScrim = !closeOnScrim;
        CurrentPage = page;
        return true;
    }

    /// <summary>Страница закрылась: показываем ту, из которой её открыли, или убираем окно.</summary>
    void PageClosed(object page)
    {
        if (!ReferenceEquals(_page, page)) return;
        RecomputePoints();                                  // отчёт, расписание, настройки и работа отдела могли поменять баллы
        var back = _returnTo; _returnTo = null;
        if (back != null) { PageFull = false; PageCompact = false; PageMaxWidth = 1180; _pageKeepOnScrim = _returnKeep; }
        if (back is ScheduleVM sched) sched.Refresh();            // в форме поверх расписания могли создать брифинг или дежурство
        CurrentPage = back;
    }

    /// <summary>Закрыть открытую страницу щелчком по затемнённому фону (формы с введёнными данными так не закрываются).</summary>
    public void ClosePage()
    {
        if (_pageKeepOnScrim) return;
        switch (_page)
        {
            case ReviewVM r: r.CloseCommand.Execute(null); break;
            case ReportVM p: p.CloseCommand.Execute(null); break;
            case ScheduleVM s: s.CloseCommand.Execute(null); break;
            case DutyPanelVM d: d.CloseCommand.Execute(null); break;
            case HadWorkVM h: h.CloseCommand.Execute(null); break;
            case PsedChecksVM pc: pc.CloseCommand.Execute(null); break;
            case CameraDiagVM c: c.CloseCommand.Execute(null); break;
            case CloudVM cl: cl.CloseCommand.Execute(null); break;
            case CloudUploadVM cu: cu.CancelCommand.Execute(null); break;
        }
    }

    void OpenReview()
    {
        if (_page is ReviewVM) return;
        var vm = new ReviewVM(_s, _mover, _trash, ReviewLog);
        vm.Changed += Refresh;
        vm.OpenFileRequested += p => OpenFileRequested?.Invoke(p);
        vm.PickFolder = PickFolder;
        vm.PickBriefing = PickBriefing;
        vm.PickDuty = PickDuty;
        vm.PickHadEvent = PickHadEvent;
        vm.Confirm = Confirm;
        vm.CanPopOut = true;
        vm.Closed += () => PageClosed(vm);
        vm.PopOutRequested += () =>
        {
            _returnTo = null;
            CurrentPage = null;
            vm.CanPopOut = false;
            ReviewRequested?.Invoke(vm);   // тот же разбор, но в отдельном окне
        };
        ShowPage(vm, full: _s.ReviewFullscreen);
    }
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }
    public ICommand UndoCommand { get; }
    /// <summary>Подпись пункта «Отменить перенос»: что именно вернётся.</summary>
    public string UndoText => _mover.PeekUndoName() is { } n ? "Отменить перенос: " + (_mover.PeekUndoCount() > 1 ? Plural(_mover.PeekUndoCount(), "кадр", "кадра", "кадров") : UndoShort(n)) : "Отменить перенос";
    /// <summary>Короткая подпись кадра: «02.12 17:09» по времени из имени файла, иначе обрезанное имя.</summary>
    static string UndoShort(string name) =>
        DateTime.TryParseExact(name.Length >= 19 ? name[..19] : "", "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture)
            : name.Length > 24 ? name[..23] + "…" : name;
    public string UndoTip => _mover.PeekUndoName() is { } n ? (_mover.PeekUndoCount() > 1 ? $"Вернуть на прежнее место весь групповой перенос: {Plural(_mover.PeekUndoCount(), "кадр", "кадра", "кадров")} (Ctrl+Z)" : $"Вернуть на прежнее место: {n} (Ctrl+Z)") : "Переносов для отмены нет (Ctrl+Z)";
    public ICommand DeleteCommand { get; }
    public ICommand OpenTransferCommand { get; }
    public ICommand OpenFileCommand { get; }

    /// <summary>Версия установленной программы («1.3.1»): задаёт приложение при запуске.</summary>
    public string AppVersion { get; set; } = "";
    /// <summary>Облако (Яндекс Диск); задаёт приложение при запуске.</summary>
    public CloudController? Cloud { get; set; }
    /// <summary>Стиль интерфейса, с которым программа запущена (задаёт App при старте).</summary>
    public string ActiveUiStyle { get; set; } = UiStyles.Classic;
    /// <summary>Новый стиль: слева панель разделов, кнопки разделов из шапки убраны.</summary>
    public bool IsNewStyle => ActiveUiStyle == UiStyles.New;
    public bool IsClassicStyle => !IsNewStyle;
    bool _notesShown;
    /// <summary>Окно заметок сейчас на экране (задаёт App). Пункт «Заметки» — переключатель окна, а не раздел.</summary>
    public bool NotesShown { get => _notesShown; set { if (Set(ref _notesShown, value)) Raise(nameof(NotesTip)); } }
    public string NotesTip => _notesShown
        ? "Спрятать заметки. Правый щелчок — вернуть окно заметок к главному окну."
        : "Показать заметки (отдельное окно рядом с главным). Правый щелчок — вернуть окно к главному окну.";

    // ---- раздел, открытый сейчас (для подсветки на боковой панели) ----
    public const string SectionFrames = "frames", SectionSchedule = "schedule", SectionHad = "had", SectionPsed = "psed",
        SectionReport = "report", SectionCloud = "cloud", SectionSettings = "settings";
    /// <summary>Какому разделу панели соответствует открытая страница. Формы и разбор относятся к «Кадрам».</summary>
    public static string SectionOf(object? page) => page switch
    {
        ScheduleVM => SectionSchedule,
        HadWorkVM => SectionHad,
        PsedChecksVM => SectionPsed,
        ReportVM => SectionReport,
        CloudVM => SectionCloud,
        SettingsVM => SectionSettings,
        _ => SectionFrames,
    };
    /// <summary>Раздел на рейке: открытая страница, а пока поверх раздела открыта форма — сам раздел под ней.</summary>
    public string Section => SectionOf(FormOverSection ? _returnTo : _page);
    public bool InFrames => Section == SectionFrames;
    public bool InSchedule => Section == SectionSchedule;
    public bool InHad => Section == SectionHad;
    public bool InPsed => Section == SectionPsed;
    public bool InReport => Section == SectionReport;
    public bool InCloud => Section == SectionCloud;
    public bool InSettings => Section == SectionSettings;
    /// <summary>Новый стиль: раздел с рейки открыт страницей прямо в окне (справа от рейки, без затемнения и карточки);
    /// формы — брифинг, дежурство, выгрузка и т. п. — остаются карточками поверх.</summary>
    public bool PageDocked => IsNewStyle && SectionOf(_page) != SectionFrames;
    /// <summary>Новый стиль: поверх раздела-страницы открыта форма (брифинг, дежурство…): раздел остаётся под ней,
    /// форма — карточкой сверху, после закрытия формы возвращаемся в раздел.</summary>
    public bool FormOverSection => IsNewStyle && _returnTo != null && SectionOf(_page) == SectionFrames && SectionOf(_returnTo) != SectionFrames;
    /// <summary>Раздел, лежащий под формой (для представления: он остаётся на месте).</summary>
    public object? UnderPage => FormOverSection ? _returnTo : null;
    /// <summary>Место страниц занято разделом нового стиля — им самим или разделом под формой.</summary>
    public bool HostDocked => PageDocked || FormOverSection;
    void RaiseSection()
    {
        foreach (var n in new[] { nameof(Section), nameof(PageDocked), nameof(FormOverSection), nameof(UnderPage), nameof(HostDocked), nameof(InFrames), nameof(InSchedule), nameof(InHad), nameof(InPsed), nameof(InReport), nameof(InCloud), nameof(InSettings) })
            Raise(n);
    }

    ICommand? _navigate;
    /// <summary>Переход по пункту боковой панели. «Кадры» закрывают открытую страницу (форму с данными — после вопроса).</summary>
    public ICommand NavigateCommand => _navigate ??= new RelayCommand<string>(Navigate);
    void Navigate(string? section)
    {
        switch (section)
        {
            case SectionFrames: GoToFrames(); break;
            case SectionSchedule: Run(OpenScheduleCommand); break;
            case SectionHad: Run(OpenHadWorkCommand); break;
            case SectionPsed: Run(OpenPsedChecksCommand); break;
            case SectionReport: Run(OpenReportCommand); break;
            case SectionCloud: Run(OpenCloudCommand); break;
            case SectionSettings: Run(OpenSettingsCommand); break;
        }
        static void Run(ICommand c) { if (c.CanExecute(null)) c.Execute(null); }
    }
    void GoToFrames()
    {
        if (_page == null) return;
        if (_pageKeepOnScrim)
        {
            if (PageHasUnsaved && Confirm != null && !Confirm("Отбросить несохранённые изменения? Открытая форма будет закрыта без сохранения.")) return;
            _returnTo = null; _pageKeepOnScrim = false; CurrentPage = null;
            return;
        }
        ClosePage();
        if (_page != null) { _returnTo = null; CurrentPage = null; }   // страница без своей команды закрытия
    }
    public Action<string>? OpenUrl { get; set; }
    public string VersionText => AppVersion.Length > 0 ? "v" + AppVersion : "";


    /// <summary>Подтверждение действия (окно с вопросом задаёт представление).</summary>
    public Func<string, bool>? Confirm { get; set; }
    /// <summary>Сообщение об ошибке действия на странице (приложение показывает карточку; без неё — строка состояния).</summary>
    public Action<string>? ErrorReporter { get; set; }
    void ReportError(string text) { if (ErrorReporter != null) ErrorReporter(text); else StatusText = text; }
    /// <summary>Просьба открыть файл во внешнем просмотрщике (двойной клик).</summary>
    public event Action<string>? OpenFileRequested;

    /// <summary>Сохранение настроек или состояния при щелчке в интерфейсе: сбой записи не должен ломать окно.</summary>
    bool TrySave(Action save, string what)
    {
        try { save(); return true; }
        catch (Exception ex)
        {
            AppLog.Write($"Не удалось сохранить {what}: {ex}");
            StatusText = $"Не удалось сохранить {what}: {ex.Message}";
            return false;
        }
    }

    public int Rank
    {
        get => _s.Rank;
        set
        {
            if (value is < 1 or > 14 || _s.Rank == value) return;
            _s.Rank = value;
            Raise();
            if (TrySave(() => _s.Save(_settingsPath), "ранг")) StatusText = $"Ранг {value:00}: новые скриншоты пойдут в Ранг_{value:00}.";
        }
    }

    public string WeekText { get => _weekText; private set => Set(ref _weekText, value); }

    bool _newWeekActive;
    /// <summary>Неделя начата кнопкой раньше срока.</summary>
    public bool NewWeekActive { get => _newWeekActive; private set { if (Set(ref _newWeekActive, value)) { Raise(nameof(NewWeekButtonText)); Raise(nameof(WeekNote)); } } }
    public string NewWeekButtonText => _newWeekActive ? "Вернуть текущую неделю" : "Новая неделя";
    public string WeekNote => _newWeekActive ? "досрочно" : "";
    public string ClockText { get => _clockText; private set => Set(ref _clockText, value); }
    public string StatusText
    {
        get => _status;
        private set { if (Set(ref _status, value)) ScheduleStatusReset(value); }
    }

    // Сообщение в строке состояния гаснет само («Готово»), чтобы старое не висело часами и не выдавалось за свежее.
    // Включается в программе (App) из потока интерфейса; по умолчанию выключено, поэтому в тестах сообщение остаётся, как было.
    System.Threading.SynchronizationContext? _uiContext;
    bool _autoClearStatus;
    public bool AutoClearStatus
    {
        get => _autoClearStatus;
        set { _autoClearStatus = value; _uiContext = value ? System.Threading.SynchronizationContext.Current : null; }
    }
    int _statusGen;
    /// <summary>Через сколько секунд сообщение сменяется на «Готово»; 0 — не гасить.</summary>
    public int StatusLifetimeSec { get; set; } = 12;
    /// <summary>Ошибки висят дольше обычных сообщений.</summary>
    const int ErrorLifetimeSec = 40;
    const string ReadyText = "Готово";

    void ScheduleStatusReset(string text)
    {
        var gen = ++_statusGen;
        if (!_autoClearStatus || _uiContext == null || StatusLifetimeSec <= 0 || text == ReadyText) return;
        var sec = text.StartsWith("Не удалось", StringComparison.Ordinal) ? Math.Max(ErrorLifetimeSec, StatusLifetimeSec) : StatusLifetimeSec;
        _ = Task.Delay(TimeSpan.FromSeconds(sec)).ContinueWith(_ =>
            _uiContext.Post(__ => { if (gen == _statusGen) StatusText = ReadyText; }, null), TaskScheduler.Default);
    }
    /// <summary>Сообщение в строке состояния от окна (например, о копировании в буфер).</summary>
    public void ShowStatus(string text) => StatusText = text;
    public string FolderTitle { get => _folderTitle; private set => Set(ref _folderTitle, value); }
    public string CountText { get => _countText; private set => Set(ref _countText, value); }
    public int ReviewTotal { get => _reviewTotal; private set { if (Set(ref _reviewTotal, value)) { Raise(nameof(ReviewStatus)); Raise(nameof(ReviewButtonText)); Raise(nameof(HasReview)); } } }
    public bool HasReview => _reviewTotal > 0;
    string _actionName = "";
    int _actionHue = ActionPalette.None;
    /// <summary>Название действия выбранного кадра и номер оттенка для цветной плашки.</summary>
    public string ActionName { get => _actionName; private set => Set(ref _actionName, value); }
    public int ActionHue { get => _actionHue; private set => Set(ref _actionHue, value); }
    /// <summary>Карточка дежурства с циферблатом.</summary>
    public DutyCardVM DutyCard { get; }
    bool _isNight;
    /// <summary>Сейчас ночная смена по МСК (значок луны у часов).</summary>
    public bool IsNight { get => _isNight; private set { if (Set(ref _isNight, value)) Raise(nameof(IsDay)); } }
    public bool IsDay => !_isNight;
    public bool HasNoFiles => Files.Count == 0 && !_filesBusy;
    /// <summary>Подпись пустой сетки: пока папка не выбрана, пусто (подсказка уже в заголовке), иначе «нет скриншотов».</summary>
    public string EmptyText => _selectedRow == null ? "" : HasFilter ? "В выбранном периоде скриншотов нет" : "Здесь пока нет скриншотов";
    /// <summary>Подсказка под EmptyText: что сделать, чтобы кадры появились.</summary>
    public string EmptyHint => _selectedRow == null ? "" : HasFilter ? "Сбросьте фильтр или выберите другой период." : "Кадры появятся здесь после скриншота в игре или переноса в эту папку.";


}
