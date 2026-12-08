using System.Collections.ObjectModel;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Включение и выключение автозапуска (в Windows — ключ реестра текущего пользователя).</summary>
public interface IAutoStart
{
    bool IsEnabled { get; }
    void Set(bool enabled);
}

public sealed record SettingsSaveResult(bool RestartRequired, bool HotkeysChanged, string Warning = "", bool CloudProviderChanged = false, bool UiStyleChanged = false);

public sealed class RuleRowVM : ObservableObject
{
    string _text;
    ActionKind _action;
    public RuleRowVM(string text, ActionKind action, Func<ActionKind, int>? hueOf = null) { _text = text; _action = action; _hueOf = hueOf; }
    readonly Func<ActionKind, int>? _hueOf;
    public string Text { get => _text; set => Set(ref _text, value); }
    public ActionKind Action { get => _action; set { if (Set(ref _action, value)) Raise(nameof(HueIndex)); } }
    /// <summary>Цвет действия, к которому относится плашка (−1: без цвета).</summary>
    public int HueIndex => _hueOf?.Invoke(_action) ?? -1;
    public void RefreshHue() => Raise(nameof(HueIndex));
}

/// <summary>Строка списка видов действий в настройках.</summary>
/// <summary>Один флажок состава недельного отчёта в настройках облака.</summary>
public sealed class ReportToggleVM : ObservableObject
{
    bool _on;
    public ReportToggleVM(string key, string title, bool on) { Key = key; Title = title; _on = on; }
    public string Key { get; }
    public string Title { get; }
    public bool IsOn { get => _on; set => Set(ref _on, value); }
}

public sealed class ActionRowVM : ObservableObject
{
    string _label, _folder, _city, _sandy, _paleto;
    bool _shift, _place;
    public ActionRowVM(ActionDef d)
    {
        Plates.CollectionChanged += (_, _) => Raise(nameof(Summary));
        Id = d.Id; _label = d.Label; _folder = d.Folder; _shift = d.SplitByShift; _place = d.SplitByPlace;
        _city = d.PlaceFolders.GetValueOrDefault(Place.City, "");
        _sandy = d.PlaceFolders.GetValueOrDefault(Place.SandyShores, "");
        _paleto = d.PlaceFolders.GetValueOrDefault(Place.Paleto, "");
    }
    public string Id { get; }
    int _hue = -1;
    /// <summary>Номер оттенка действия: цветная полоска карточки и точка у плашек.</summary>
    public int HueIndex { get => _hue; set => Set(ref _hue, value); }
    public override string ToString() => _label;
    /// <summary>Значение для выпадающих списков (SelectedValuePath="Kind").</summary>
    public ActionKind Kind => new(Id);
    public string Label { get => _label; set => Set(ref _label, value); }
    public string Folder { get => _folder; set { if (Set(ref _folder, value)) Raise(nameof(Summary)); } }
    /// <summary>Плашки, по которым узнаётся это действие.</summary>
    public System.Collections.ObjectModel.ObservableCollection<RuleRowVM> Plates { get; } = new();
    bool _expanded;
    /// <summary>Карточка раскрыта (только вид, в настройки не пишется).</summary>
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }
    /// <summary>Коротко о действии в свёрнутой карточке.</summary>
    public string Summary => $"папка «{_folder}» · " + (Plates.Count == 0 ? "плашек нет" : $"плашек: {Plates.Count}");
    public bool SplitByShift { get => _shift; set => Set(ref _shift, value); }
    public bool SplitByPlace { get => _place; set { if (Set(ref _place, value)) Raise(nameof(PlaceFoldersEnabled)); } }
    public bool PlaceFoldersEnabled => _place;
    public string FolderCity { get => _city; set => Set(ref _city, value); }
    public string FolderSandy { get => _sandy; set => Set(ref _sandy, value); }
    public string FolderPaleto { get => _paleto; set => Set(ref _paleto, value); }

    public ActionDef ToDef()
    {
        var d = new ActionDef
        {
            Id = Id, Label = _label.Trim(), Folder = _folder.Trim(),
            SplitByShift = _shift, SplitByPlace = _place,
        };
        if (_city.Trim().Length > 0) d.PlaceFolders[Place.City] = _city.Trim();
        if (_sandy.Trim().Length > 0) d.PlaceFolders[Place.SandyShores] = _sandy.Trim();
        if (_paleto.Trim().Length > 0) d.PlaceFolders[Place.Paleto] = _paleto.Trim();
        return d;
    }
}

public sealed class SoundRowVM : ObservableObject
{
    Choice<SoundId?> _selected;
    bool _showCard;
    string _seconds;
    public SoundRowVM(SoundEvent e, Choice<SoundId?> selected, bool showCard, string seconds = "")
    { Event = e; _selected = selected; _showCard = showCard; _seconds = seconds; Title = SoundEvents.Title(e); }
    /// <summary>Сколько секунд висит карточка: пусто — по умолчанию, 0 — пока не закроют.</summary>
    public string Seconds { get => _seconds; set => Set(ref _seconds, value ?? ""); }
    public bool ShowCard { get => _showCard; set => Set(ref _showCard, value); }
    public SoundEvent Event { get; }
    public string Title { get; }
    public Choice<SoundId?> Selected { get => _selected; set => Set(ref _selected, value); }
}

public sealed class IgnoredRowVM : ObservableObject
{
    string _text;
    public IgnoredRowVM(string text) { _text = text; }
    public string Text { get => _text; set => Set(ref _text, value); }
}

/// <summary>Вариант выбора крупной карточкой: название, короткое пояснение и (не всегда) подсказка при наведении.</summary>
public sealed record CardChoice<T>(string Label, string Note, T Value, string? Tip = null);

/// <summary>Окно настроек: правит копию, а в рабочие настройки переносит только после проверки.</summary>
public sealed class SettingsVM : ObservableObject
{
    readonly Settings _live;
    readonly Settings _draft;
    readonly string _path;
    readonly IAutoStart? _autoStart;

    string _root, _process, _hkCity, _hkSandy, _hkPaleto, _stepPrev, _stepNext, _notesKey, _error = "", _info = "";
    int _dayStart, _nightStart, _satNight, _sunNight, _keepWeeks;
    int _notice, _rank, _camCheck, _camRetry, _repeat, _toast, _volume, _dutyInterval, _dutyTolerance, _dutyDuration;
    bool _onlyFocused, _fullScreen, _sound, _autoOn, _backupOn, _diskOn;
    readonly bool _autoStartWas;
    int _backupKeep, _diskGb, _goal;
    bool _verifyCam, _recheck, _recDot, _updOnStart, _reviewFull, _animOn; int _animSpeed, _pageDim;
    string _updSource = "";
    string _cloudId = "", _cloudRoot = "/EMS", _gId = "", _gSecret = "", _cloudProv = "yandex"; bool _cloudIdle = true;
    CloseBehavior _closeBehavior;
    ThemeMode _themeMode;
    Department _department;
    ThemeScheme _themeScheme;
    string _uiStyle = UiStyles.Classic;

    public SettingsVM(Settings live, string path, IAutoStart? autoStart)
    {
        _live = live; _path = path; _autoStart = autoStart;
        _draft = live.Clone();
        _root = _draft.RootFolder; _rank = _draft.Rank; _process = _draft.GameProcessName;
        _onlyFocused = _draft.OnlyWhenGameFocused; _fullScreen = _draft.CaptureFullScreen;
        _hkCity = _draft.Hotkeys.GetValueOrDefault(Place.City, "");
        _hkSandy = _draft.Hotkeys.GetValueOrDefault(Place.SandyShores, "");
        _hkPaleto = _draft.Hotkeys.GetValueOrDefault(Place.Paleto, "");
        _stepPrev = _draft.HadStepPrevKey; _stepNext = _draft.HadStepNextKey;
        _notesKey = _draft.NotesHotkey ?? "";
        _hudOn = _draft.HudOn; _hudCorner = _draft.HudCorner; _hudOpacity = _draft.HudOpacityPct; _hudSize = _draft.HudSize;
        _hudX = _draft.HudOffsetX; _hudY = _draft.HudOffsetY; _hudFx = _draft.HudFreeX; _hudFy = _draft.HudFreeY; _hudKey = _draft.HudHotkey ?? "";
        _camCheck = _draft.CameraCheckMinutes; _camRetry = _draft.CameraRetryMinutes;
        _repeat = _draft.ReminderRepeatMinutes; _toast = _draft.ToastSeconds; _notice = _draft.NoticeSeconds;
        _sound = _draft.SoundEnabled; _volume = _draft.SoundVolume; _muteInGame = _draft.MuteSoundInGame;
        _dutyInterval = _draft.DefaultDutyIntervalMin; _dutyTolerance = _draft.DefaultDutyToleranceMin;
        _dayStart = _draft.DayShiftStartHour; _nightStart = _draft.NightShiftStartHour; _satNight = _draft.SaturdayNightStartHour; _sunNight = _draft.SundayNightStartHour; _keepWeeks = _draft.KeepWeeks;
        _dutyDuration = _draft.DefaultDutyDurationMin;         _closeBehavior = _draft.CloseBehavior; _department = _draft.Department; _themeMode = _draft.ThemeMode; _themeScheme = _draft.ThemeScheme; _uiStyle = UiStyles.Normalize(_draft.UiStyle);
        _backupOn = _draft.BackupEnabled; _backupKeep = _draft.BackupKeepDays; _goal = _draft.WeeklyPointsGoal; _verifyCam = _draft.VerifyBodycamRunning; _recheck = _draft.RecheckUnsureCameraShots; _recDot = _draft.VerifyRecordingDot; _reviewFull = _draft.ReviewFullscreen; _notesWithMain = _draft.NotesWithMain; _animOn = _draft.AnimationsEnabled; _animSpeed = _draft.AnimationSpeed; _pageDim = _draft.PageDim; _updSource = _draft.UpdateSource; _updOnStart = _draft.CheckUpdatesOnStart;
        _cloudId = _draft.CloudClientId ?? ""; _gId = _draft.CloudGoogleClientId ?? ""; _gSecret = _draft.CloudGoogleClientSecret ?? ""; _cloudProv = _draft.CloudProvider ?? "yandex"; _cloudRoot = _draft.CloudRootFolder ?? "/EMS"; _cloudIdle = _draft.CloudOnlyWhenGameIdle;
        _diskOn = _draft.DiskWarnEnabled; _diskGb = _draft.DiskMinFreeGb;
        LoadNotices(_draft);
        _autoOn = autoStart?.IsEnabled ?? false;
        _autoStartWas = _autoOn;

        Actions.CollectionChanged += (_, _) => { Recolor(); SyncShownActions(); SyncPlates(); };
        Rules.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null)
                foreach (RuleRowVM r in e.NewItems) r.PropertyChanged += RuleChanged;
            SyncPlates();
        };
        foreach (var a in _draft.Actions) Actions.Add(new ActionRowVM(a));
        LoadReportToggles(_draft);
        if (CloudSignedIn) _ = LoadLoginAsync();
        Points = new PointsEditVM(_draft);
        Points.ConfirmReset = () => ConfirmFunc?.Invoke("Вернуть стандартные цены для обоих профилей? Ваши цены и ручные строки заменятся (после «Сохранить»).") != false;
        foreach (var r in _draft.PlateRules) Rules.Add(new RuleRowVM(r.Text, r.Action, HueOf));
        foreach (var t in _draft.IgnoredPlates) Ignored.Add(new IgnoredRowVM(t));

        AddActionCommand = new RelayCommand(AddAction);
        RemoveActionCommand = new RelayCommand<ActionRowVM>(RemoveAction);
        AddRuleCommand = new RelayCommand(() =>
        {
            var first = Actions.FirstOrDefault();
            Rules.Add(new RuleRowVM("", first?.Kind ?? ActionKind.Pill, HueOf));
        });
        RemoveRuleCommand = new RelayCommand<RuleRowVM>(r => { if (r != null) Rules.Remove(r); });
        AddPlateCommand = new RelayCommand<ActionRowVM>(a => { if (a != null) Rules.Add(new RuleRowVM("", a.Kind, HueOf)); });
        AddIgnoredCommand = new RelayCommand(() => Ignored.Add(new IgnoredRowVM("")));
        RemoveIgnoredCommand = new RelayCommand<IgnoredRowVM>(r => { if (r != null) Ignored.Remove(r); });
        SaveCommand = new RelayCommand(() => TrySave());
        CancelCommand = new RelayCommand(() => Closed?.Invoke(false));
        RevertCommand = new RelayCommand(() => RevertAction?.Invoke());
        CloseCommand = new RelayCommand(Close);
        _opened = _live.Clone();
        _cleanSnapshot = PageSnapshot();   // то, что страница сохранила бы сразу после открытия
    }

    public PointsEditVM Points { get; }
    public IReadOnlyList<int> Ranks { get; } = Enumerable.Range(1, 14).ToList();
    /// <summary>Виды действий; из этого же списка выбирается действие для каждой плашки.</summary>
    public ObservableCollection<ActionRowVM> Actions { get; } = new();
    /// <summary>Что из этого списка видно выбранному отделу (гос. волна только у DI и PSED); сохраняется весь список.</summary>
    public ObservableCollection<ActionRowVM> ShownActions { get; } = new();

    void SyncShownActions()
    {
        bool gov = _department is Department.DI or Department.PSED;
        Match(ShownActions, Actions.Where(a => gov || a.Kind != ActionKind.GovWave).ToList());
    }

    /// <summary>Состав недельного отчёта в облаке: обычные действия, работа отдела, брифинги и дежурства.</summary>
    public ObservableCollection<ReportToggleVM> ReportActions { get; } = new();
    public ObservableCollection<ReportToggleVM> ReportDept { get; } = new();
    public ObservableCollection<ReportToggleVM> ReportOther { get; } = new();

    void LoadReportToggles(Settings s)
    {
        ReportActions.Clear(); ReportDept.Clear(); ReportOther.Clear();
        foreach (var it in CloudReportPlan.Items(s))
        {
            var row = new ReportToggleVM(it.Key, it.Title, CloudReportPlan.IsOn(s, it));
            (it.Group == CloudReportPlan.GroupActions ? ReportActions : it.Group == CloudReportPlan.GroupDept ? ReportDept : ReportOther).Add(row);
        }
    }
    Dictionary<string, bool> ReportSelection() => ReportActions.Concat(ReportDept).Concat(ReportOther).ToDictionary(r => r.Key, r => r.IsOn);

    /// <summary>Оттенки по тем же правилам, что и в списках: встроенные постоянные, свои по очереди 4 и 5.</summary>
    void Recolor()
    {
        int custom = 0;
        foreach (var a in Actions)
        {
            a.HueIndex = a.Id switch { "Pill" => 0, "Vaccine" => 1, "Pmp" => 2, "Cert" => 3, _ => 4 + custom++ % 2 };
        }
        foreach (var r in Rules) r.RefreshHue();
    }

    int HueOf(ActionKind kind) => Actions.FirstOrDefault(a => a.Id == kind.Id)?.HueIndex ?? -1;
    /// <summary>Добавить плашку прямо в карточке действия.</summary>
    public ICommand AddPlateCommand { get; }

    /// <summary>Плашки, действия которых нет в списке: показываются отдельно, чтобы их можно было переназначить или убрать.</summary>
    public ObservableCollection<RuleRowVM> OrphanRules { get; } = new();
    public bool HasOrphanRules => OrphanRules.Count > 0;

    void RuleChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(RuleRowVM.Action) || sender is not RuleRowVM rule) return;
        SyncPlates();
        // плашку перенесли: раскрываем карточку, куда она ушла
        if (Actions.FirstOrDefault(a => a.Id == rule.Action.Id) is { } to) to.IsExpanded = true;
    }

    /// <summary>Раскладывает плашки по карточкам действий. Порядок тот же, что в общем списке; уже стоящие строки не пересоздаются.</summary>
    void SyncPlates()
    {
        foreach (var a in Actions) Match(a.Plates, Rules.Where(r => r.Action.Id == a.Id).ToList());
        Match(OrphanRules, Rules.Where(r => Actions.All(a => a.Id != r.Action.Id)).ToList());
        Raise(nameof(HasOrphanRules));
    }

    static void Match<T>(ObservableCollection<T> shown, List<T> wanted) where T : class
    {
        for (int i = shown.Count - 1; i >= 0; i--)
            if (!wanted.Contains(shown[i])) shown.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
            if (i >= shown.Count || shown[i] != wanted[i]) shown.Insert(i, wanted[i]);
    }

    public ICommand AddActionCommand { get; }
    public ICommand RemoveActionCommand { get; }

    void AddAction()
    {
        var d = new ActionDef
        {
            Id = "a" + Guid.NewGuid().ToString("N")[..6],
            Label = UniqueName("Новое действие", Actions.Select(a => a.Label)),
            Folder = UniqueName("Новое действие", Actions.Select(a => a.Folder)),
        };
        Actions.Add(new ActionRowVM(d) { IsExpanded = true });
        Error = ""; Info = "Добавлено действие. Задайте в его карточке название, папку и плашку.";
    }

    static string UniqueName(string baseName, IEnumerable<string> taken)
    {
        var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        var name = baseName;
        for (int i = 2; set.Contains(name); i++) name = $"{baseName} {i}";
        return name;
    }

    void RemoveAction(ActionRowVM? a)
    {
        if (a == null) return;
        if (Rules.Any(r => r.Action.Id == a.Id))
        { Error = $"Действие «{a.Label}» используется в плашках. Сначала уберите или переназначьте эти плашки."; return; }
        if (Actions.Count <= 1) { Error = "Нужно хотя бы одно действие."; return; }
        Actions.Remove(a);
        Error = ""; Info = "Действие убрано из списка. Уже сохранённые файлы останутся на месте.";
    }

    public ObservableCollection<RuleRowVM> Rules { get; } = new();
    public ObservableCollection<IgnoredRowVM> Ignored { get; } = new();

    public string RootFolder { get => _root; set => Set(ref _root, value); }
    public int Rank
    {
        get => _rank;
        set { var old = _rank; if (Set(ref _rank, value)) ApplyDutyRule(_department, old, _department); }
    }

    /// <summary>
    /// Интервал и допуск дежурства подставляются по отделу и рангу (у HAD: 15 минут у среднего состава и 10 у старшего, допуск ±5, первый скриншот в момент начала).
    /// Значения, которые вы меняли сами, не трогаются.
    /// </summary>
    void ApplyDutyRule(Department oldDept, int oldRank, Department newDept)
    {
        var sr = _draft.SeniorRank;
        var oldRule = DepartmentProfiles.DutyFor(oldDept, oldRank, sr);
        var (oi, ot) = oldRule is { } o ? (o.IntervalMin, o.ToleranceMin) : (new Settings().DefaultDutyIntervalMin, new Settings().DefaultDutyToleranceMin);
        if (_dutyInterval != oi || _dutyTolerance != ot) return;
        var newRule = DepartmentProfiles.DutyFor(newDept, _rank, sr);
        var (ni, nt) = newRule is { } n ? (n.IntervalMin, n.ToleranceMin) : (new Settings().DefaultDutyIntervalMin, new Settings().DefaultDutyToleranceMin);
        DefaultDutyIntervalMin = ni; DefaultDutyToleranceMin = nt;
    }
    public string GameProcessName { get => _process; set => Set(ref _process, value); }
    public bool OnlyWhenGameFocused { get => _onlyFocused; set => Set(ref _onlyFocused, value); }
    public static IReadOnlyList<Choice<bool>> CaptureChoices { get; } = new List<Choice<bool>> { new("Окно игры", false), new("Весь экран", true) };
    public bool CaptureFullScreen { get => _fullScreen; set => Set(ref _fullScreen, value); }
    public string HotkeyCity { get => _hkCity; set => Set(ref _hkCity, value); }
    public string HotkeySandy { get => _hkSandy; set => Set(ref _hkSandy, value); }
    public string HotkeyPaleto { get => _hkPaleto; set => Set(ref _hkPaleto, value); }
    /// <summary>Клавиши смены шага события HAD (вызов в рацию и др.): назад и вперёд.</summary>
    public string HadStepPrevKey { get => _stepPrev; set => Set(ref _stepPrev, value); }
    public string HadStepNextKey { get => _stepNext; set => Set(ref _stepNext, value); }
    /// <summary>Клавиша «показать/скрыть заметки» (пусто — не назначена).</summary>
    public string NotesHotkey { get => _notesKey; set { if (Set(ref _notesKey, value ?? "")) Raise(nameof(HasNotesHotkey)); } }
    public bool HasNotesHotkey => !string.IsNullOrWhiteSpace(_notesKey);

    // ---- плашка поверх игры ------------------------------------------------
    bool _hudOn; HudCorner _hudCorner; int _hudOpacity; HudSize _hudSize; double _hudX, _hudY, _hudFx = 1, _hudFy; string _hudKey = "";
    public bool HudEnabled { get => _hudOn; set => Set(ref _hudOn, value); }
    /// <summary>Выбор угла на схеме ставит плашку именно в этот угол (прежний сдвиг и свободное место сбрасываются).</summary>
    public HudCorner HudCorner
    {
        get => _hudCorner;
        set
        {
            var old = _hudCorner;
            if (!Set(ref _hudCorner, value)) return;
            if (value != HudCorner.Custom && old != value) { _hudX = 8; _hudY = 8; Raise(nameof(HudOffsetX)); Raise(nameof(HudOffsetY)); }
            Raise(nameof(HudAtTopLeft)); Raise(nameof(HudAtTopRight)); Raise(nameof(HudAtBottomLeft)); Raise(nameof(HudAtBottomRight)); Raise(nameof(HudIsFree));
        }
    }
    // углы на схеме экрана (RadioButton): отмеченный задаёт угол, снятие отметки соседним само ничего не меняет
    public bool HudAtTopLeft { get => _hudCorner == HudCorner.TopLeft; set { if (value) HudCorner = HudCorner.TopLeft; } }
    public bool HudAtTopRight { get => _hudCorner == HudCorner.TopRight; set { if (value) HudCorner = HudCorner.TopRight; } }
    public bool HudAtBottomLeft { get => _hudCorner == HudCorner.BottomLeft; set { if (value) HudCorner = HudCorner.BottomLeft; } }
    public bool HudAtBottomRight { get => _hudCorner == HudCorner.BottomRight; set { if (value) HudCorner = HudCorner.BottomRight; } }
    /// <summary>Плашка поставлена мышью, а не в угол.</summary>
    public bool HudIsFree => _hudCorner == HudCorner.Custom;
    public int HudOpacityPct { get => _hudOpacity; set => Set(ref _hudOpacity, Math.Clamp(value, 40, 100)); }
    public HudSize HudSize { get => _hudSize; set => Set(ref _hudSize, value); }
    public double HudOffsetX => _hudX;
    public double HudOffsetY => _hudY;
    public string HudHotkey { get => _hudKey; set { if (Set(ref _hudKey, value ?? "")) Raise(nameof(HasHudHotkey)); } }
    public bool HasHudHotkey => !string.IsNullOrWhiteSpace(_hudKey);
    public static IReadOnlyList<Choice<HudSize>> HudSizeChoices { get; } = new List<Choice<HudSize>>
    {
        new("Компактный", HudSize.Compact), new("Обычный", HudSize.Normal),
    };
    /// <summary>Режим «Расставить плашку»: приложение показывает плашку на экране игры и вернёт новое положение (применится после «Сохранить»).</summary>
    public Action<SettingsVM>? HudPlaceAction { get; set; }
    public ICommand PlaceHudCommand => _placeHud ??= new RelayCommand(() => HudPlaceAction?.Invoke(this));
    ICommand? _placeHud;
    /// <summary>Положение, выбранное перетаскиванием.</summary>
    public double HudFreeX => _hudFx;
    public double HudFreeY => _hudFy;
    public void SetHudPlacement(HudCorner corner, double x, double y, double freeX = 1, double freeY = 0)
    {
        _hudFx = Math.Clamp(freeX, 0, 1); _hudFy = Math.Clamp(freeY, 0, 1);
        HudCorner = corner; _hudX = x; _hudY = y;
        Raise(nameof(HudOffsetX)); Raise(nameof(HudOffsetY)); Raise(nameof(HudFreeX)); Raise(nameof(HudFreeY));
    }
    public bool IsHad => _department == Department.HAD;
    public int CameraCheckMinutes { get => _camCheck; set => Set(ref _camCheck, value); }
    public int CameraRetryMinutes { get => _camRetry; set => Set(ref _camRetry, value); }
    public int ReminderRepeatMinutes { get => _repeat; set => Set(ref _repeat, value); }
    public int ToastSeconds { get => _toast; set => Set(ref _toast, value); }
    public int NoticeSeconds { get => _notice; set => Set(ref _notice, Math.Max(0, value)); }
    bool _muteInGame;
    public bool SoundEnabled { get => _sound; set => Set(ref _sound, value); }
    /// <summary>Тихий режим в игре: карточки показываются, звук не играет, пока игра в фокусе.</summary>
    public bool MuteSoundInGame { get => _muteInGame; set => Set(ref _muteInGame, value); }
    public int SoundVolume { get => _volume; set => Set(ref _volume, value); }
    public int DefaultDutyIntervalMin { get => _dutyInterval; set => Set(ref _dutyInterval, value); }
    public int DefaultDutyToleranceMin { get => _dutyTolerance; set => Set(ref _dutyTolerance, value); }
    /// <summary>Смены по московскому времени: день с этого часа, ночь с 22:00 (в субботу и воскресенье раньше).</summary>
    public int DayShiftStartHour { get => _dayStart; set => Set(ref _dayStart, value); }
    public int NightShiftStartHour { get => _nightStart; set => Set(ref _nightStart, value); }
    public int SaturdayNightStartHour { get => _satNight; set => Set(ref _satNight, value); }
    public int SundayNightStartHour { get => _sunNight; set => Set(ref _sunNight, value); }
    public int KeepWeeks { get => _keepWeeks; set => Set(ref _keepWeeks, value); }
    public int DefaultDutyDurationMin { get => _dutyDuration; set => Set(ref _dutyDuration, value); }
    public static IReadOnlyList<Choice<SoundId?>> SoundChoices { get; } =
        new[] { new Choice<SoundId?>("Без звука", null) }
            .Concat(Enum.GetValues<SoundId>().Select(s => new Choice<SoundId?>(SoundCatalog.Title(s), s))).ToList();
    public ObservableCollection<SoundRowVM> SoundRows { get; } = new();

    bool _toastPath;
    int _soonMin, _hadBriefLead;
    public int SoonMinutes { get => _soonMin; set => Set(ref _soonMin, value); }
    /// <summary>За сколько минут до брифинга HAD напомнить о подготовке.</summary>
    public int HadBriefingLeadMin { get => _hadBriefLead; set => Set(ref _hadBriefLead, value); }
    public bool ShowSavedPath { get => _toastPath; set => Set(ref _toastPath, value); }
    bool _showPoints = true;
    /// <summary>Показывать блок баллов в главном окне.</summary>
    public bool ShowPointsBlock { get => _showPoints; set => Set(ref _showPoints, value); }

    void LoadNotices(Settings s)
    {
        SoonMinutes = s.SoonMinutes; HadBriefingLeadMin = s.HadBriefingLeadMin; ShowSavedPath = s.ShowSavedPath; ShowPointsBlock = s.ShowPointsBlock;
        SoundRows.Clear();
        foreach (var e in Enum.GetValues<SoundEvent>())
            SoundRows.Add(new SoundRowVM(e, SoundChoices.First(c => c.Value == s.SoundFor(e)), s.CardFor(e),
                s.CardSecondsFor(e)?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""));
    }
    public static IReadOnlyList<CardChoice<CloseBehavior>> CloseChoices { get; } = new List<CardChoice<CloseBehavior>>
    {
        new("Спрашивать", "каждый раз", CloseBehavior.Ask),
        new("В трей", "клавиши и напоминания работают", CloseBehavior.Tray),
        new("Закрывать", "ничего не работает", CloseBehavior.Exit),
    };
    public CloseBehavior CloseBehavior { get => _closeBehavior; set => Set(ref _closeBehavior, value); }
    public static IReadOnlyList<CardChoice<Department>> DepartmentChoices { get; } =
        DepartmentProfiles.All.Select(p => new CardChoice<Department>(p.Code, p.WeeklyGoal > 0 ? $"цель {p.WeeklyGoal}" : "без нормы", p.Dept, p.Title)).ToList();
    /// <summary>Отдел. При смене цель на неделю ставится по умолчанию для нового отдела.</summary>
    public Department Department
    {
        get => _department;
        set
        {
            var old = _department;
            if (!Set(ref _department, value)) return;
            ApplyDutyRule(old, _rank, value);
            if (_goal == DepartmentProfiles.Get(old).WeeklyGoal) WeeklyPointsGoal = DepartmentProfiles.Get(value).WeeklyGoal;
            Raise(nameof(DepartmentNote)); Raise(nameof(IsHad));
            SyncShownActions();
        }
    }
    public string DepartmentNote => DepartmentProfiles.Get(_department).Note;
    public static IReadOnlyList<Choice<ThemeMode>> ThemeChoices { get; } = new List<Choice<ThemeMode>>
    {
        new("Авто", ThemeMode.Auto),
        new("Всегда день", ThemeMode.Day),
        new("Всегда ночь", ThemeMode.Night),
    };
    public ThemeMode ThemeMode { get => _themeMode; set => Set(ref _themeMode, value); }
    public static IReadOnlyList<CardChoice<ThemeScheme>> SchemeChoices { get; } = new List<CardChoice<ThemeScheme>>
    {
        new("Тёмная", "для вечера", ThemeScheme.Dark),
        new("Светлая", "для яркой комнаты", ThemeScheme.Light),
    };
    public ThemeScheme ThemeScheme { get => _themeScheme; set => Set(ref _themeScheme, value); }
    public static IReadOnlyList<Choice<string>> UiStyleChoices { get; } = new List<Choice<string>>
    {
        new("Классический", UiStyles.Classic),
        new("Новый (в разработке)", UiStyles.New),
    };
    /// <summary>Стиль, с которым программа запущена сейчас (задаёт главная модель). Выбранный в окне применится после перезапуска.</summary>
    public string ActiveUiStyle { get; set; } = UiStyles.Classic;
    public string UiStyle
    {
        get => _uiStyle;
        set { if (Set(ref _uiStyle, UiStyles.Normalize(value))) { Raise(nameof(UiStyleChanged)); Raise(nameof(UiStyleNote)); Raise(nameof(UiStyleIsClassic)); Raise(nameof(UiStyleIsNew)); } }
    }
    /// <summary>Для карточек выбора (RadioButton): отмеченная карточка задаёт стиль.</summary>
    public bool UiStyleIsClassic { get => _uiStyle == UiStyles.Classic; set { if (value) UiStyle = UiStyles.Classic; } }
    public bool UiStyleIsNew { get => _uiStyle == UiStyles.New; set { if (value) UiStyle = UiStyles.New; } }
    public bool UiStyleChanged => _uiStyle != UiStyles.Normalize(ActiveUiStyle);
    public string UiStyleNote => UiStyleChanged
        ? "Стиль сменится после сохранения и перезапуска программы."
        : _uiStyle == UiStyles.New
            ? "Новый стиль собирается по частям: пока он выглядит почти как классический, новые разделы появятся в следующих версиях."
            : "Новый стиль в разработке. Его можно включить и в любой момент вернуть классический: данные и настройки от стиля не зависят.";
    public bool BackupEnabled { get => _backupOn; set => Set(ref _backupOn, value); }
    public int BackupKeepDays { get => _backupKeep; set => Set(ref _backupKeep, value); }
    public int WeeklyPointsGoal { get => _goal; set => Set(ref _goal, value); }
    public bool VerifyBodycamRunning { get => _verifyCam; set => Set(ref _verifyCam, value); }
    public bool RecheckUnsureCameraShots { get => _recheck; set => Set(ref _recheck, value); }
    public bool VerifyRecordingDot { get => _recDot; set => Set(ref _recDot, value); }
    public bool ReviewFullscreen { get => _reviewFull; set => Set(ref _reviewFull, value); }
    bool _notesWithMain = true;
    public bool NotesWithMain { get => _notesWithMain; set => Set(ref _notesWithMain, value); }
    public bool AnimationsEnabled { get => _animOn; set { if (Set(ref _animOn, value)) Raise(nameof(AnimationMode)); } }
    /// <summary>Один переключатель вместо «включить» и «скорость»: 0 — без анимаций, 1–3 — быстро, обычно, медленно.</summary>
    public static IReadOnlyList<Choice<int>> AnimationChoices { get; } = new List<Choice<int>> { new("Выкл", 0), new("Быстро", 1), new("Обычно", 2), new("Медленно", 3) };
    public int AnimationMode
    {
        get => _animOn ? _animSpeed + 1 : 0;
        set
        {
            if (value <= 0) { AnimationsEnabled = false; return; }
            AnimationSpeed = value - 1; AnimationsEnabled = true;
        }
    }
    public static IReadOnlyList<Choice<int>> DimChoices { get; } = new List<Choice<int>> { new("Нет", 0), new("Слабое", 1), new("Обычное", 2), new("Сильное", 3) };
    public int AnimationSpeed { get => _animSpeed; set { if (Set(ref _animSpeed, Math.Clamp(value, 0, 2))) Raise(nameof(AnimationMode)); } }
    public int PageDim { get => _pageDim; set => Set(ref _pageDim, Math.Clamp(value, 0, 3)); }
    /// <summary>Версия установленной программы: задаёт главная модель при открытии окна.</summary>
    public string AppVersion { get; set; } = "";
    public string InstalledText => AppVersion.Length > 0 ? "Установленная версия: " + AppVersion : "";
    public string UpdateSource { get => _updSource; set => Set(ref _updSource, value ?? ""); }
    public bool CheckUpdatesOnStart { get => _updOnStart; set => Set(ref _updOnStart, value); }
    // ---- облако ----
    public string CloudClientId { get => _cloudId; set { if (Set(ref _cloudId, value ?? "")) Raise(nameof(CloudReady)); } }
    public string CloudGoogleClientId { get => _gId; set { if (Set(ref _gId, value ?? "")) Raise(nameof(CloudReady)); } }
    public string CloudGoogleClientSecret { get => _gSecret; set => Set(ref _gSecret, value ?? ""); }
    public static IReadOnlyList<Choice<string>> CloudProviderChoices { get; } = new List<Choice<string>> { new("Яндекс Диск", "yandex"), new("Google Drive", "google") };
    /// <summary>Выбранное облако ("yandex" или "google"); работающее сейчас — то, что было при запуске, смена применяется после перезапуска.</summary>
    public string CloudProviderKey { get => _cloudProv; set { if (Set(ref _cloudProv, CloudController.KindOf(value) == CloudKind.Google ? "google" : "yandex")) { Raise(nameof(CloudRestartNote)); Raise(nameof(HasCloudRestartNote)); } } }
    bool IsGoogle => Cloud?.Kind == CloudKind.Google;
    public bool CloudIsGoogle => IsGoogle;
    public bool CloudProviderChanged => Cloud != null && CloudController.KindOf(_cloudProv) != Cloud.Kind;
    /// <summary>Сколько файлов ждёт выкладки в очереди текущего (ещё не сменённого) облака; задаёт главная модель.</summary>
    public Func<int>? CloudPendingCount { get; set; }
    public string CloudRestartNote
    {
        get
        {
            if (!CloudProviderChanged) return "";
            var text = "Облако сменится после сохранения и перезапуска программы. У каждого облака своя очередь выкладки, свои ссылки и свой вход.";
            var left = CloudPendingCount?.Invoke() ?? 0;
            if (left > 0 && Cloud != null)
                text += $" В очереди {Cloud.Provider.Name} осталось файлов: {left}. Они выложатся, когда вы вернётесь на {Cloud.Provider.Name}.";
            return text;
        }
    }
    public bool HasCloudRestartNote => CloudProviderChanged;
    public bool CloudShowYandexId => CloudNeedsClientId && !IsGoogle;
    public bool CloudShowGoogleId => CloudNeedsClientId && IsGoogle;
    public string CloudName => IsGoogle ? "Google Drive" : "Яндекс Диск";
    public string CloudWho => IsGoogle ? "Google" : "Яндекс";
    public string CloudSignInText => IsGoogle ? "Войти через Google" : "Войти через Яндекс";
    public string CloudIntroText => CloudName + ": сюда программа будет выкладывать скриншоты и недельные отчёты. Облако нужно только для этого, остальная работа программы от него не зависит."
        + (IsGoogle ? " У Google программа видит только папки и файлы, которые создала сама: папку, созданную вручную, она не увидит и заведёт рядом свою." : "");
    public string CloudSecurityText => "Вход хранится в зашифрованном виде и привязан к вашей учётной записи Windows. Пароль от " + (IsGoogle ? "Google" : "Яндекса") + " программа не видит. Проверка создаёт и сразу удаляет маленький тестовый файл в вашей папке.";
    public bool CloudOnlyWhenGameIdle { get => _cloudIdle; set => Set(ref _cloudIdle, value); }
    public string CloudRootFolder { get => _cloudRoot; set => Set(ref _cloudRoot, value ?? ""); }
    /// <summary>Задаёт главная модель; null — облако в этой сборке недоступно.</summary>
    public CloudController? Cloud { get; set; }
    public Action<string>? OpenUrlAction { get; set; }
    string _cloudCode = "", _cloudStatus = "";
    bool _cloudBusy, _cloudWaitingCode;
    public string CloudCode { get => _cloudCode; set { if (Set(ref _cloudCode, value ?? "")) Raise(nameof(CanCompleteCloud)); } }
    public string CloudStatus { get => _cloudStatus; private set { if (Set(ref _cloudStatus, value)) Raise(nameof(HasCloudStatus)); } }
    public bool HasCloudStatus => _cloudStatus.Length > 0;
    public bool CloudBusy { get => _cloudBusy; private set { if (Set(ref _cloudBusy, value)) { Raise(nameof(CanSignIn)); Raise(nameof(CanCompleteCloud)); Raise(nameof(CanCheckCloud)); } } }
    public bool CloudAvailable => Cloud != null;
    public bool CloudSignedIn => Cloud?.Session.SignedIn == true;
    /// <summary>Поле client_id нужно, только если идентификатор не зашит в установщик (cloud-client.txt рядом с программой): у друзей оно скрыто.</summary>
    public bool CloudNeedsClientId => (Cloud?.DefaultClientId.Length ?? 0) == 0;
    public bool CloudReady => (IsGoogle ? _gId : _cloudId).Trim().Length > 0 || (Cloud?.DefaultClientId.Length ?? 0) > 0;
    public bool CanSignIn => !_cloudBusy && CloudReady && !CloudSignedIn;
    public bool CloudWaitingCode { get => _cloudWaitingCode; private set { if (Set(ref _cloudWaitingCode, value)) Raise(nameof(CanCompleteCloud)); } }
    public bool CanCompleteCloud => !_cloudBusy && _cloudWaitingCode && _cloudCode.Trim().Length > 0;
    public bool CanCheckCloud => !_cloudBusy && CloudSignedIn;
    string _cloudLogin = "";
    public string CloudAccountText => CloudSignedIn ? (_cloudLogin.Length > 0 ? "Подключено: " + _cloudLogin : "Подключено.") : "Вход не выполнен.";

    /// <summary>Узнаёт логин аккаунта для надписи «Подключено: …». Не удалось — остаётся «Подключено.».</summary>
    async Task LoadLoginAsync()
    {
        var cloud = Cloud;
        if (cloud == null || !cloud.Session.SignedIn) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var acc = await cloud.Provider.GetAccountAsync(cts.Token).ConfigureAwait(true);
            _cloudLogin = acc.Login ?? "";
        }
        catch (Exception ex) { AppLog.Write("Облако: логин аккаунта не получен: " + ex.Message); }
        Raise(nameof(CloudAccountText));
    }
    void RaiseCloud() { Raise(nameof(CloudSignedIn)); Raise(nameof(CloudAccountText)); Raise(nameof(CanCheckCloud)); Raise(nameof(CloudReady)); Raise(nameof(CanSignIn)); Raise(nameof(CloudAvailable)); }
    /// <summary>Применяет введённые (ещё не сохранённые) значения к рабочему облаку, чтобы проверка шла по ним.</summary>
    void PushCloudInputs() { if (Cloud == null) return; Cloud.ClientId = (IsGoogle ? _gId : _cloudId).Trim(); Cloud.ClientSecret = _gSecret.Trim(); Cloud.RootFolder = string.IsNullOrWhiteSpace(_cloudRoot) ? "/EMS" : _cloudRoot.Trim(); }
    ICommand? _cloudSignIn, _cloudComplete, _cloudOut, _cloudCheck;
    public ICommand CloudSignInCommand => _cloudSignIn ??= new RelayCommand(() =>
    {
        if (Cloud == null) return;
        Error = "";
        try
        {
            PushCloudInputs();
            var url = Cloud.Session.BeginSignIn();
            if (Cloud.Session.LoopbackActive)
            {
                // вход завершится сам, когда браузер вернётся на локальный адрес
                CloudWaitingCode = false;
                CloudStatus = "Открыл страницу " + CloudWho + ". Выберите аккаунт и нажмите «Разрешить», вход завершится сам.";
                _ = WaitLoopbackAsync();
            }
            else
            {
                CloudWaitingCode = true;
                CloudStatus = "Открыл страницу " + CloudWho + ". Разрешите доступ, скопируйте показанный код и вставьте его ниже.";
            }
            OpenUrlAction?.Invoke(url);
        }
        catch (Exception ex) { CloudStatus = "✗ " + ex.Message; }
    });
    /// <summary>После входа создаёт корневую папку облака (если её нет) и возвращает текст статуса.
    /// У Google с доступом drive.file приложение не видит чужие папки, поэтому предупреждает о возможном дубле.</summary>
    async Task<string> AfterSignInAsync(CloudController cloud)
    {
        var root = string.IsNullOrWhiteSpace(cloud.RootFolder) ? "/EMS" : cloud.RootFolder;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await cloud.Provider.EnsureFolderAsync(root, cts.Token);
        }
        catch (Exception ex)
        {
            return "✓ Вход выполнен, но папку " + root + " создать не удалось: " + ex.Message + " Нажмите «Проверить подключение».";
        }
        var text = "✓ Вход выполнен. Папка " + root + " готова.";
        if (IsGoogle)
            text += " Если на вашем Google Диске уже была своя папка с таким именем, программа её не видит (доступ только к созданному ею), поэтому на Диске будет две одноимённые папки. Выкладка идёт в ту, что создала программа.";
        return text;
    }
    async Task WaitLoopbackAsync()
    {
        var cloud = Cloud;
        if (cloud == null) return;
        try
        {
            await cloud.Session.CompleteViaLoopbackAsync(CancellationToken.None);
            CloudStatus = await AfterSignInAsync(cloud);
        }
        catch (OperationCanceledException) { return; }   // начат новый вход или выход
        catch (Exception ex) { CloudStatus = "✗ " + ex.Message; }
        finally { RaiseCloud(); _ = LoadLoginAsync(); }
    }
    public ICommand CloudCompleteCommand => _cloudComplete ??= new RelayCommand(async () =>
    {
        if (Cloud == null) return;
        CloudBusy = true;
        try
        {
            PushCloudInputs();
            await Cloud.Session.CompleteSignInAsync(_cloudCode, CancellationToken.None);
            CloudWaitingCode = false; CloudCode = "";
            CloudStatus = await AfterSignInAsync(Cloud);
        }
        catch (CloudException ex) { CloudStatus = "✗ " + ex.Message; }
        catch (Exception ex) { CloudStatus = "✗ " + ex.Message; }
        finally { CloudBusy = false; RaiseCloud(); _ = LoadLoginAsync(); }
    });
    public ICommand CloudSignOutCommand => _cloudOut ??= new RelayCommand(() =>
    {
        Cloud?.Session.SignOut(); CloudWaitingCode = false; CloudCode = ""; _cloudLogin = "";
        CloudStatus = "Вы вышли из облака. Файлы в облаке не тронуты."; RaiseCloud();
    });
    public ICommand CloudCheckCommand => _cloudCheck ??= new RelayCommand(async () =>
    {
        if (Cloud == null) return;
        CloudBusy = true; CloudStatus = "Проверяю: вход, место, папка, тестовый файл…";
        try
        {
            PushCloudInputs();
            var r = await CloudCheck.RunAsync(Cloud.Provider, Cloud.RootFolder);
            CloudStatus = r.Text;
        }
        catch (Exception ex) { CloudStatus = "✗ " + ex.Message; }
        finally { CloudBusy = false; RaiseCloud(); }
    });
    /// <summary>Проверка по введённому (ещё не сохранённому) источнику; возвращает текст результата.</summary>
    public Func<string, Task<string>>? CheckUpdatesFunc { get; set; }
    ICommand? _cmdCheckUpdatesNowCommand;
    public ICommand CheckUpdatesNowCommand => _cmdCheckUpdatesNowCommand ??= new RelayCommand(async () =>
    {
        if (CheckUpdatesFunc == null) return;
        Error = ""; Info = "Проверяю…";
        try { Info = await CheckUpdatesFunc(_updSource); }
        catch (Exception ex) { Info = ""; Error = "Не удалось проверить: " + ex.Message; }
    });
    // ---- проверка папок: дубли и кадры, которых нет в папках действий ----
    /// <summary>Задаёт главная модель: проверка библиотеки по текущим настройкам.</summary>
    public Func<LibraryAudit>? AuditFactory { get; set; }
    AuditReport? _audit;
    string _auditText = "";
    public string AuditText { get => _auditText; private set { if (Set(ref _auditText, value)) Raise(nameof(HasAuditText)); } }
    public bool HasAuditText => _auditText.Length > 0;
    public bool CanFixAudit => _audit is { IsClean: false };
    public bool CanReturnAudit => _audit is { Returnable.Count: > 0 };
    ICommand? _cmdAuditScanCommand;
    public ICommand AuditScanCommand => _cmdAuditScanCommand ??= new RelayCommand(() =>
    {
        if (AuditFactory == null) return;
        try { _audit = AuditFactory().Scan(); AuditText = _audit.Summary(); }
        catch (Exception ex) { _audit = null; AuditText = "Не удалось проверить: " + ex.Message; }
        Raise(nameof(CanFixAudit)); Raise(nameof(CanReturnAudit));
    });
    ICommand? _cmdAuditReturnCommand;
    public ICommand AuditReturnCommand => _cmdAuditReturnCommand ??= new RelayCommand(() =>
    {
        if (AuditFactory == null || _audit == null || _audit.Returnable.Count == 0) return;
        var ask = $"Вернуть в папки действий? Кадров, которые вы убирали на проверку и которые остались только в брифингах, будет скопировано: {_audit.Returnable.Count}. В брифингах они останутся.";
        if (ConfirmFunc != null && !ConfirmFunc(ask)) return;
        try
        {
            var (_, copied) = AuditFactory().Fix(_audit, restoreReviewed: true);
            _audit = AuditFactory().Scan();
            AuditText = $"Готово: возвращено в папки действий {copied}.\n" + _audit.Summary();
        }
        catch (Exception ex) { AuditText = "Не удалось вернуть: " + ex.Message; }
        Raise(nameof(CanFixAudit)); Raise(nameof(CanReturnAudit));
    });
    ICommand? _cmdAuditFixCommand;
    public ICommand AuditFixCommand => _cmdAuditFixCommand ??= new RelayCommand(() =>
    {
        if (AuditFactory == null || _audit == null) return;
        var r = _audit;
        var ask = $"Исправить папки? Дублей уйдёт в корзину: {r.ExtraCount}. Кадров скопируется в папки действий: {r.Missing.Count}.";
        if (ConfirmFunc != null && !ConfirmFunc(ask)) return;
        try
        {
            var (trashed, copied) = AuditFactory().Fix(r);
            _audit = AuditFactory().Scan();
            AuditText = $"Готово: убрано дублей {trashed}, скопировано в папки действий {copied}.\n" + _audit.Summary();
        }
        catch (Exception ex) { AuditText = "Не удалось исправить: " + ex.Message; }
        Raise(nameof(CanFixAudit)); Raise(nameof(CanReturnAudit));
    });
    public bool DiskWarnEnabled { get => _diskOn; set => Set(ref _diskOn, value); }
    public int DiskMinFreeGb { get => _diskGb; set => Set(ref _diskGb, value); }

    /// <summary>Подключается окном: сделать копию сейчас (возвращает текст результата) и скопировать отчёт.</summary>
    public Func<string>? BackupNowAction { get; set; }
    public Action? CopyReportAction { get; set; }
    /// <summary>Подключаются окном: список копий, вопрос «уверены?» и само восстановление (с перезапуском).</summary>
    public Func<IReadOnlyList<BackupInfo>>? ListBackupsFunc { get; set; }
    public Func<string, bool>? ConfirmFunc { get; set; }
    public Action<string>? RestoreBackupAction { get; set; }

    IReadOnlyList<Choice<string>>? _backups;
    /// <summary>Список копий читается один раз и обновляется по RefreshBackups (привязка обращается к нему много раз).</summary>
    public IReadOnlyList<Choice<string>> Backups =>
        _backups ??= (ListBackupsFunc?.Invoke() ?? Array.Empty<BackupInfo>()).Select(i => new Choice<string>(i.Title, i.Name)).ToList();
    public bool HasBackups => Backups.Count > 0;
    string? _selectedBackup;
    public string? SelectedBackup { get => _selectedBackup; set { if (Set(ref _selectedBackup, value)) Raise(nameof(CanRestore)); } }
    public bool CanRestore => !string.IsNullOrEmpty(_selectedBackup);
    public void RefreshBackups() { _backups = null; Raise(nameof(Backups)); Raise(nameof(HasBackups)); }

    ICommand? _cmdRestoreBackupCommand;
    public ICommand RestoreBackupCommand => _cmdRestoreBackupCommand ??= new RelayCommand(() =>
    {
        if (string.IsNullOrEmpty(_selectedBackup)) { Error = "Выберите копию в списке."; return; }
        var title = Backups.FirstOrDefault(c => c.Value == _selectedBackup)?.Label ?? _selectedBackup;
        if (ConfirmFunc?.Invoke($"Восстановить копию от {title}?\nНастройки, расписание и баллы будут заменены, программа перезапустится. Текущие данные перед этим тоже сохранятся в копию.") != true) return;
        try { Error = ""; RestoreBackupAction?.Invoke(_selectedBackup!); }
        catch (Exception ex) { Error = "Не удалось восстановить: " + ex.Message; }
    });

    ICommand? _cmdBackupNowCommand;
    public ICommand BackupNowCommand => _cmdBackupNowCommand ??= new RelayCommand(() =>
    {
        try { Info = BackupNowAction?.Invoke() ?? ""; Error = ""; RefreshBackups(); }
        catch (Exception ex) { Error = "Не удалось сделать копию: " + ex.Message; }
    });
    ICommand? _cmdCopyReportCommand;
    public ICommand CopyReportCommand => _cmdCopyReportCommand ??= new RelayCommand(() => { CopyReportAction?.Invoke(); Info = "Отчёт скопирован в буфер обмена. Вставьте его в сообщение."; Error = ""; });
    public bool AutoStartEnabled { get => _autoOn; set => Set(ref _autoOn, value); }
    public bool AutoStartAvailable => _autoStart != null;

    public string Error { get => _error; private set { if (Set(ref _error, value)) { Raise(nameof(HasError)); Raise(nameof(HasBar)); } } }
    public bool HasError => _error.Length > 0;
    public string Info { get => _info; private set { if (Set(ref _info, value)) { Raise(nameof(HasInfo)); Raise(nameof(HasBar)); } } }
    public bool HasInfo => _info.Length > 0;

    public ICommand AddRuleCommand { get; }
    public ICommand RemoveRuleCommand { get; }
    public ICommand AddIgnoredCommand { get; }
    public ICommand RemoveIgnoredCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }

    /// <summary>true — настройки сохранены, false — отмена.</summary>
    public event Action<bool>? Closed;
    /// <summary>После сохранения: что должно перезапуститься.</summary>
    public event Action<SettingsSaveResult>? Saved;

    /// <summary>Проверка введённого. Возвращает текст первой ошибки или пустую строку.</summary>
    public string Validate()
    {
        if (string.IsNullOrWhiteSpace(_root)) return "Укажите папку для скриншотов.";
        try { _ = Path.GetFullPath(_root); } catch { return "Папка для скриншотов указана неверно."; }
        if (!Path.IsPathRooted(_root.Trim())) return "Укажите полный путь к папке для скриншотов, например D:\\Скриншоты.";
        if (_rank is < 1 or > 14) return "Ранг должен быть от 1 до 14.";
        if (string.IsNullOrWhiteSpace(_process)) return "Укажите имя процесса игры (по умолчанию GTA5).";

        var keys = new[] { ("Город", _hkCity), ("Сэнди-Шорс", _hkSandy), ("Палето-Бэй", _hkPaleto) };
        foreach (var (name, combo) in keys)
        {
            try { HotkeyParser.Parse(combo); }
            catch (FormatException ex) { return $"Клавиша для места «{name}»: {ex.Message}"; }
        }
        var norm = keys.Select(k => Normalize(k.Item2)).ToList();
        if (norm.Distinct().Count() != norm.Count) return "Для разных мест нужны разные сочетания клавиш.";
        if (_department == Department.HAD)
        {
            var stepNorms = new List<string>();
            foreach (var (stepName, stepCombo) in new[] { ("шаг назад", _stepPrev), ("шаг вперёд", _stepNext) })
            {
                if (string.IsNullOrWhiteSpace(stepCombo)) continue;       // пусто: клавиша не назначена, шаги меняются кнопками
                string stepNorm;
                try { HotkeyParser.Parse(stepCombo); stepNorm = Normalize(stepCombo); }
                catch (FormatException ex) { return $"Клавиша «{stepName}»: {ex.Message}"; }
                if (norm.Contains(stepNorm)) return $"Клавиша места совпадает с клавишей событий HAD ({stepName}: {stepCombo}). Выберите другую.";
                stepNorms.Add(stepNorm);
            }
            if (stepNorms.Count == 2 && stepNorms[0] == stepNorms[1]) return "Для «шаг назад» и «шаг вперёд» нужны разные клавиши.";
        }
        if (!string.IsNullOrWhiteSpace(_notesKey))
        {
            string notesNorm;
            try
            {
                if (HotkeyParser.IsBare(_notesKey)) return "Клавиша заметок работает во всех программах, поэтому нужна с Ctrl, Alt, Shift или Win (например, Ctrl+Alt+N).";
                notesNorm = Normalize(_notesKey);
            }
            catch (FormatException ex) { return "Клавиша заметок: " + ex.Message; }
            if (norm.Contains(notesNorm)) return "Клавиша заметок совпадает с клавишей места. Выберите другую.";
            if (_department == Department.HAD && new[] { _stepPrev, _stepNext }.Any(k => !string.IsNullOrWhiteSpace(k) && SafeNorm(k) == notesNorm))
                return "Клавиша заметок совпадает с клавишей шага HAD. Выберите другую.";
        }
        if (_hudOn && !string.IsNullOrWhiteSpace(_hudKey))
        {
            string hudNorm;
            try { HotkeyParser.Parse(_hudKey); hudNorm = Normalize(_hudKey); }
            catch (FormatException ex) { return "Клавиша плашки: " + ex.Message; }
            if (norm.Contains(hudNorm)) return "Клавиша плашки совпадает с клавишей места. Выберите другую.";
            if (!string.IsNullOrWhiteSpace(_notesKey) && SafeNorm(_notesKey) == hudNorm) return "Клавиша плашки совпадает с клавишей заметок. Выберите другую.";
            if (_department == Department.HAD && new[] { _stepPrev, _stepNext }.Any(k => !string.IsNullOrWhiteSpace(k) && SafeNorm(k) == hudNorm))
                return "Клавиша плашки совпадает с клавишей шага HAD. Выберите другую.";
        }

        foreach (var row in SoundRows)
            if (row.Seconds.Trim().Length > 0 && !(int.TryParse(row.Seconds.Trim(), out var secs) && secs is >= 0 and <= 3600))
                return $"Время показа карточки «{row.Title}»: число секунд от 0 до 3600 (пусто: по умолчанию, 0: пока не закроете).";
        if (_camCheck < 1) return "Проверка бодикамеры — не реже чем раз в минуту (минимум 1).";
        if (_camRetry < 1) return "Повтор проверки камеры — минимум 1 минута.";
        if (_repeat < 1) return "Повтор напоминания — минимум 1 минута.";
        if (_toast < 1) return "Показ плашки сохранения — минимум 1 секунда.";
        if (_volume is < 0 or > 100) return "Громкость от 0 до 100.";
        if (_dutyInterval < 1) return "Интервал дежурства по умолчанию — минимум 1 минута.";
        if (_soonMin is < 1 or > 60) return "«Скоро начнётся» — от 1 до 60 минут.";
        if (_hadBriefLead is < 1 or > 180) return "Напоминание о подготовке к брифингу — от 1 до 180 минут.";
        if (_dutyDuration is < 1 or > 720) return "Длительность дежурства по умолчанию — от 1 до 720 минут.";
        if (_dutyTolerance < 0 || _dutyTolerance >= _dutyInterval) return "Допуск должен быть меньше интервала дежурства.";
        if (_dayStart is < 0 or > 22) return "Начало дня — час от 0 до 22.";
        if (_nightStart <= _dayStart || _nightStart > 23) return "Ночь должна начинаться позже начала дня (час до 23).";
        if (_satNight <= _dayStart || _satNight > 23) return "Начало ночи в субботу — позже начала дня (час до 23).";
        if (_sunNight <= _dayStart || _sunNight > 23) return "Начало ночи в воскресенье — позже начала дня (час до 23).";
        if (_keepWeeks != 0 && _keepWeeks is < 2 or > 260) return "Хранить скриншоты — от 2 до 260 недель, или 0, чтобы ничего не удалять.";

        if (_goal is < 0 or > 100000) return "Цель по баллам — от 0 до 100000 (0 — не показывать).";
        if (_backupKeep is < 1 or > 60) return "Сколько копий хранить — от 1 до 60.";
        if (_diskGb is < 1 or > 500) return "Порог свободного места — от 1 до 500 ГБ.";
        var actionErr = ValidateActions();
        if (actionErr.Length > 0) return actionErr;
        var pointsErr = Points.Validate();
        if (pointsErr != null) return pointsErr;
        if (Rules.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.Text)) is { } blank)
            return Actions.FirstOrDefault(a => a.Id == blank.Action.Id) is { } owner
                ? $"У действия «{owner.Label}» есть пустая плашка: впишите текст или уберите её."
                : "В списке плашек есть пустая строка.";
        if (Rules.Any(r => Actions.All(a => a.Id != r.Action.Id))) return "У одной из плашек не выбрано действие.";
        if (Rules.Count == 0) return "Нужна хотя бы одна плашка действия.";
        return "";
    }

    string ValidateActions()
    {
        if (Actions.Count == 0) return "Нужно хотя бы одно действие.";
        var reserved = new[] { _draft.DutyFolder, _draft.BriefingFolder, _draft.RadioFolder, _draft.AbsenceFolder, _draft.ItemsFolder, _draft.ReviewFolder, _draft.IncomingFolder };
        var bad = Path.GetInvalidFileNameChars();
        foreach (var a in Actions)
        {
            var label = a.Label.Trim(); var folder = a.Folder.Trim();
            if (label.Length == 0) return "У одного из действий пусто название (слово в имени файла).";
            if (folder.Length == 0) return $"У действия «{label}» не указана папка.";
            if (label.Contains('_')) return $"В названии «{label}» нельзя использовать «_»: оно разделяет части имени файла.";
            if (label.IndexOfAny(bad) >= 0) return $"В названии «{label}» есть символы, недопустимые в имени файла.";
            if (folder.IndexOfAny(bad) >= 0) return $"В имени папки «{folder}» есть недопустимые символы.";
            if (reserved.Contains(folder, StringComparer.OrdinalIgnoreCase) || folder.StartsWith("Ранг_", StringComparison.OrdinalIgnoreCase))
                return $"Имя папки «{folder}» занято служебной папкой.";
            foreach (var pf in new[] { a.FolderCity, a.FolderSandy, a.FolderPaleto })
                if (pf.Trim().IndexOfAny(bad) >= 0) return $"В названии папки места «{pf.Trim()}» есть недопустимые символы.";
        }
        if (Actions.Select(a => a.Label.Trim().ToLowerInvariant()).Distinct().Count() != Actions.Count)
            return "У двух действий одинаковое название.";
        if (Actions.Select(a => a.Folder.Trim().ToLowerInvariant()).Distinct().Count() != Actions.Count)
            return "У двух действий одна и та же папка.";
        return "";
    }

    static string SafeNorm(string combo) { try { return Normalize(combo); } catch (FormatException) { return ""; } }

    static string Normalize(string combo)
    {
        var (mods, vk) = HotkeyParser.Parse(combo);
        return $"{mods & ~HotkeyParser.ModNoRepeat}:{vk}";
    }

    /// <summary>Переносит значения со страницы в настройки d (при сохранении — в черновик; для проверки изменений — в копию).</summary>
    void FillDraft(Settings d)
    {
        d.RootFolder = _root.Trim(); d.Rank = _rank; d.GameProcessName = _process.Trim();
        d.OnlyWhenGameFocused = _onlyFocused; d.CaptureFullScreen = _fullScreen;
        d.Hotkeys = new Dictionary<Place, string>
        {
            [Place.City] = _hkCity.Trim(), [Place.SandyShores] = _hkSandy.Trim(), [Place.Paleto] = _hkPaleto.Trim(),
        };
        d.HadStepPrevKey = _stepPrev.Trim(); d.HadStepNextKey = _stepNext.Trim();
        d.NotesHotkey = _notesKey.Trim();
        d.HudEnabled = _hudOn; d.HudCorner = _hudCorner; d.HudOpacityPct = _hudOpacity; d.HudSize = _hudSize;
        d.HudOffsetX = _hudX; d.HudOffsetY = _hudY; d.HudFreeX = _hudFx; d.HudFreeY = _hudFy; d.HudHotkey = _hudKey.Trim();
        d.CameraCheckMinutes = _camCheck; d.CameraRetryMinutes = _camRetry;
        d.ReminderRepeatMinutes = _repeat; d.ToastSeconds = _toast; d.NoticeSeconds = _notice;
        d.SoundEnabled = _sound; d.SoundVolume = _volume; d.MuteSoundInGame = _muteInGame;
        d.DefaultDutyIntervalMin = _dutyInterval; d.DefaultDutyToleranceMin = _dutyTolerance;
        // Человек сам изменил срок хранения на этой странице (рядом предупреждение об удалении насовсем): срок считается подтверждённым.
        if (_keepWeeks != _live.KeepWeeks) d.RetentionConfirmed = true;
        d.DayShiftStartHour = _dayStart; d.NightShiftStartHour = _nightStart; d.SaturdayNightStartHour = _satNight; d.SundayNightStartHour = _sunNight; d.KeepWeeks = _keepWeeks;
        d.DefaultDutyDurationMin = _dutyDuration; d.Sounds = SoundRows.ToDictionary(r => r.Event, r => r.Selected.Value);
        d.Cards = SoundRows.ToDictionary(r => r.Event, r => r.ShowCard);
        d.CardSeconds = SoundRows.Where(r => int.TryParse(r.Seconds.Trim(), out var n) && n >= 0)
            .ToDictionary(r => r.Event, r => int.Parse(r.Seconds.Trim(), System.Globalization.CultureInfo.InvariantCulture));
        d.SoonMinutes = _soonMin; d.HadBriefingLeadMin = _hadBriefLead; d.ShowSavedPath = _toastPath; d.ShowPointsBlock = _showPoints;
        d.CloseBehavior = _closeBehavior; d.Department = _department;
        d.ThemeMode = _themeMode; d.ThemeScheme = _themeScheme; d.UiStyle = _uiStyle;
        d.BackupEnabled = _backupOn; d.BackupKeepDays = _backupKeep; d.WeeklyPointsGoal = _goal; d.VerifyBodycamRunning = _verifyCam; d.RecheckUnsureCameraShots = _recheck; d.VerifyRecordingDot = _recDot; d.ReviewFullscreen = _reviewFull; d.NotesWithMain = _notesWithMain; d.AnimationsEnabled = _animOn; d.AnimationSpeed = _animSpeed; d.PageDim = _pageDim; d.UpdateSource = _updSource.Trim(); d.CheckUpdatesOnStart = _updOnStart; d.CloudClientId = _cloudId.Trim(); d.CloudGoogleClientId = _gId.Trim(); d.CloudGoogleClientSecret = _gSecret.Trim(); d.CloudProvider = _cloudProv; d.CloudRootFolder = _cloudRoot.Trim(); d.CloudOnlyWhenGameIdle = _cloudIdle; d.CloudReport = ReportSelection();
        d.DiskWarnEnabled = _diskOn; d.DiskMinFreeGb = _diskGb;
        d.Actions = Actions.Select(a => a.ToDef()).ToList();
        Points.Apply(d);
        d.PlateRules = Rules.Select(r => new PlateRule { Text = r.Text.Trim(), Action = r.Action }).ToList();
        d.IgnoredPlates = Ignored.Select(r => r.Text.Trim()).Where(t => t.Length > 0).ToList();
        d.EnsureDepartmentProfiles();   // после плашек: PSED добавляет свою плашку гос. волны
    }

    /// <summary>На странице есть несохранённые изменения: значения со страницы отличаются от действующих настроек.
    /// Только тогда уход со страницы спрашивает «Отбросить изменения?».</summary>
    /// <remarks>Сравнивается со снимком страницы в момент открытия, а не с файлом настроек: страница при открытии
    /// дополняет пустые значения умолчаниями (отчёт для облака, плашка поверх игры), и это не изменение.</remarks>
    public bool HasChanges
    {
        get
        {
            try { return PageSnapshot() != _cleanSnapshot || (_autoStart != null && _autoOn != _autoStartWas); }
            catch (Exception ex)
            {
                if (!_snapshotFailed) AppLog.Write("Настройки: проверка изменений: " + ex.Message);   // сверка идёт часто: в журнал один раз
                _snapshotFailed = true;
                return true;
            }
        }
    }

    string? _cleanSnapshot;
    bool _snapshotFailed, _dirty;

    /// <summary>Показывать «Отменить / Сохранить». Обновляется страницей через <see cref="RefreshDirty"/>.</summary>
    public bool IsDirty { get => _dirty; private set { if (Set(ref _dirty, value)) Raise(nameof(HasBar)); } }
    /// <summary>Нижняя полоса нужна: есть что сохранять или есть сообщение.</summary>
    public bool HasBar => IsDirty || HasError || HasInfo;
    /// <param name="typing">В поле набрано то, что ещё не попало в настройки.</param>
    public void RefreshDirty(bool typing = false) => IsDirty = typing || HasChanges;

    /// <summary>Открытый раздел меню (0 — «Основное»).</summary>
    public int Section { get; set; }
    /// <summary>Подключается главным окном: открыть страницу заново с действующими настройками.</summary>
    public Action? RevertAction { get; set; }
    public ICommand RevertCommand { get; }
    /// <summary>«×» и Esc: закрыть страницу; если есть изменения, сначала спросить.</summary>
    public ICommand CloseCommand { get; }
    void Close()
    {
        if (HasChanges && ConfirmFunc != null && !ConfirmFunc("Отбросить несохранённые изменения в настройках?")) return;
        Closed?.Invoke(false);
    }
    // снимок настроек на момент открытия: то, что программа меняет сама, пока страница открыта, изменением на странице не считается
    Settings? _opened;
    string PageSnapshot()
    {
        var page = (_opened ?? _live).Clone();
        FillDraft(page);
        return System.Text.Json.JsonSerializer.Serialize(page);
    }

    public bool TrySave()
    {
        var err = Validate();
        Error = err;
        if (err.Length > 0) return false;

        // срок хранения стал короче: удаление необратимо, поэтому спрашиваем
        if (_keepWeeks > 0 && (_live.KeepWeeks == 0 || _keepWeeks < _live.KeepWeeks) && ConfirmFunc != null
            && !ConfirmFunc($"Скриншоты старше {_keepWeeks} нед. будут удалены с диска насовсем, без корзины. Сохранить такой срок?"))
            return false;

        var d = _draft;
        var rootChanged = !string.Equals(Path.GetFullPath(_live.RootFolder), Path.GetFullPath(_root.Trim()), StringComparison.OrdinalIgnoreCase);
        if (rootChanged)
        {
            var (writable, why) = WizardVM.CheckWritable(_root.Trim());
            if (!writable) { Error = why; return false; }
        }
        var oldKeys = string.Join("|", _live.Hotkeys.OrderBy(k => k.Key).Select(k => k.Value)) + _live.Department + _live.HadStepPrevKey + _live.HadStepNextKey + "|" + _live.NotesHotkey + "|" + _live.HudHotkey + _live.HudOn;
        FillDraft(d);

        try
        {
            d.Save(_path);
            _live.CopyFrom(d);
        }
        catch (Exception ex)
        {
            Error = "Не удалось сохранить настройки: " + ex.Message;
            return false;
        }
        // Настройки уже записаны. Сбой автозапуска не отменяет сохранение: остальное применяется, а человек получает предупреждение.
        var warning = "";
        try { _autoStart?.Set(_autoOn); }
        catch (Exception ex)
        {
            AppLog.Write("Автозапуск: " + ex);
            warning = "Автозапуск изменить не удалось: " + ex.Message;
        }
        var newKeys = string.Join("|", _live.Hotkeys.OrderBy(k => k.Key).Select(k => k.Value)) + _live.Department + _live.HadStepPrevKey + _live.HadStepNextKey + "|" + _live.NotesHotkey + "|" + _live.HudHotkey + _live.HudOn;
        var providerChanged = CloudProviderChanged;
        var styleChanged = UiStyleChanged;
        Saved?.Invoke(new SettingsSaveResult(rootChanged || providerChanged || styleChanged, oldKeys != newKeys, warning, providerChanged, styleChanged));
        Closed?.Invoke(true);
        return true;
    }

    // ---- экспорт и импорт настроек в файл --------------------------------

    public void ExportTo(string file)
    {
        try { _live.Save(file); Info = "Настройки сохранены в файл: " + file; Error = ""; }
        catch (Exception ex) { Error = "Не удалось сохранить файл: " + ex.Message; }
    }

    /// <summary>Читает файл настроек в окно (применится после «Сохранить»).</summary>
    public bool ImportFrom(string file)
    {
        Settings s;
        try { s = Settings.Load(file); }
        catch (Exception ex) { Error = "Файл не похож на настройки ShotDesk: " + ex.Message; return false; }

        RootFolder = s.RootFolder; Rank = s.Rank; GameProcessName = s.GameProcessName;
        OnlyWhenGameFocused = s.OnlyWhenGameFocused; CaptureFullScreen = s.CaptureFullScreen;
        HotkeyCity = s.Hotkeys.GetValueOrDefault(Place.City, HotkeyCity);
        HotkeySandy = s.Hotkeys.GetValueOrDefault(Place.SandyShores, HotkeySandy);
        HotkeyPaleto = s.Hotkeys.GetValueOrDefault(Place.Paleto, HotkeyPaleto);
        HadStepPrevKey = s.HadStepPrevKey; HadStepNextKey = s.HadStepNextKey;
        NotesHotkey = s.NotesHotkey ?? "";
        HudEnabled = s.HudOn; HudCorner = s.HudCorner; HudOpacityPct = s.HudOpacityPct; HudSize = s.HudSize; HudHotkey = s.HudHotkey ?? "";
        SetHudPlacement(s.HudCorner, s.HudOffsetX, s.HudOffsetY, s.HudFreeX, s.HudFreeY);
        CameraCheckMinutes = s.CameraCheckMinutes; CameraRetryMinutes = s.CameraRetryMinutes;
        ReminderRepeatMinutes = s.ReminderRepeatMinutes; ToastSeconds = s.ToastSeconds; NoticeSeconds = s.NoticeSeconds;
        SoundEnabled = s.SoundEnabled; SoundVolume = s.SoundVolume; MuteSoundInGame = s.MuteSoundInGame;
        DefaultDutyIntervalMin = s.DefaultDutyIntervalMin; DefaultDutyToleranceMin = s.DefaultDutyToleranceMin;
        DefaultDutyDurationMin = s.DefaultDutyDurationMin; LoadNotices(s);
        DayShiftStartHour = s.DayShiftStartHour; NightShiftStartHour = s.NightShiftStartHour; SaturdayNightStartHour = s.SaturdayNightStartHour; SundayNightStartHour = s.SundayNightStartHour; KeepWeeks = s.KeepWeeks;
        CloseBehavior = s.CloseBehavior; Department = s.Department; ThemeMode = s.ThemeMode; ThemeScheme = s.ThemeScheme; UiStyle = s.UiStyle;
        BackupEnabled = s.BackupEnabled; BackupKeepDays = s.BackupKeepDays; WeeklyPointsGoal = s.WeeklyPointsGoal; VerifyBodycamRunning = s.VerifyBodycamRunning; RecheckUnsureCameraShots = s.RecheckUnsureCameraShots; VerifyRecordingDot = s.VerifyRecordingDot; ReviewFullscreen = s.ReviewFullscreen; NotesWithMain = s.NotesWithMain; AnimationsEnabled = s.AnimationsEnabled; AnimationSpeed = s.AnimationSpeed; PageDim = s.PageDim; UpdateSource = s.UpdateSource; CheckUpdatesOnStart = s.CheckUpdatesOnStart; CloudClientId = s.CloudClientId; CloudGoogleClientId = s.CloudGoogleClientId; CloudGoogleClientSecret = s.CloudGoogleClientSecret; CloudProviderKey = s.CloudProvider; CloudRootFolder = s.CloudRootFolder; CloudOnlyWhenGameIdle = s.CloudOnlyWhenGameIdle; LoadReportToggles(s);
        DiskWarnEnabled = s.DiskWarnEnabled; DiskMinFreeGb = s.DiskMinFreeGb;
        Actions.Clear(); foreach (var a in s.Actions) Actions.Add(new ActionRowVM(a));
        Points.Load(s);
        Rules.Clear(); foreach (var r in s.PlateRules) Rules.Add(new RuleRowVM(r.Text, r.Action, HueOf));
        Ignored.Clear(); foreach (var t in s.IgnoredPlates) Ignored.Add(new IgnoredRowVM(t));
        Error = ""; Info = "Настройки загружены из файла. Нажмите «Сохранить», чтобы применить.";
        return true;
    }

    /// <summary>Записывает клавишу смены шага HAD (назад: delta &lt; 0, вперёд: delta &gt; 0); пустая строка очищает.</summary>
    public void SetStepKey(int delta, string combo)
    {
        if (delta < 0) HadStepPrevKey = combo; else HadStepNextKey = combo;
    }

    /// <summary>Сочетание, записанное окном при нажатии клавиш (из представления).</summary>
    public void SetHotkey(Place place, string combo)
    {
        switch (place)
        {
            case Place.City: HotkeyCity = combo; break;
            case Place.SandyShores: HotkeySandy = combo; break;
            default: HotkeyPaleto = combo; break;
        }
    }
}
