using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShotDesk.Core;

public sealed class PlateRule
{
    public string Text { get; set; } = "";
    public ActionKind Action { get; set; }
}

/// <summary>
/// Описание вида действия: как называется файл, куда он раскладывается.
/// Путь: Неделя/Ранг/Папка[/Смена][/Место]/файл.
/// </summary>
public sealed class ActionDef
{
    public string Id { get; set; } = "";
    /// <summary>Имя папки действия.</summary>
    public string Folder { get; set; } = "";
    /// <summary>Слово в имени файла.</summary>
    public string Label { get; set; } = "";
    /// <summary>Делить на «День» / «Ночь».</summary>
    public bool SplitByShift { get; set; }
    /// <summary>Делить по месту. Если выключено, место в путь не входит.</summary>
    public bool SplitByPlace { get; set; } = true;
    /// <summary>Своё имя папки для места (пусто — обычное имя места). Одинаковые имена сливают места в одну папку.</summary>
    public Dictionary<Place, string> PlaceFolders { get; set; } = new();

    [JsonIgnore] public ActionKind Kind => new(Id);

    public ActionDef Copy() => new()
    {
        Id = Id, Folder = Folder, Label = Label, SplitByShift = SplitByShift, SplitByPlace = SplitByPlace,
        PlaceFolders = new Dictionary<Place, string>(PlaceFolders),
    };

    public static List<ActionDef> Defaults() => new()
    {
        new() { Id = "Pill", Folder = "Таблетки", Label = "Таблетка" },
        new() { Id = "Vaccine", Folder = "Вакцины", Label = "Вакцина" },
        new()
        {
            Id = "Pmp", Folder = "ПМП", Label = "ПМП", SplitByShift = true,
            PlaceFolders = new() { [Place.SandyShores] = "Загород", [Place.Paleto] = "Загород" },
        },
        CertDefault(),
    };

    /// <summary>Выдача медицинских справок: по смене и месту (в баллах день и ночь отличаются).</summary>
    /// <summary>Гос. волна PSED: одна папка «Гос. волны» без деления по месту и смене.</summary>
    public static ActionDef GovWaveDefault() => new() { Id = "GovWave", Folder = "Гос. волны", Label = "Гос. волна", SplitByPlace = false };

    public static ActionDef CertDefault() => new() { Id = "Cert", Folder = "Справки", Label = "Справка", SplitByShift = true };
}

/// <summary>Зона кадра в долях ширины и высоты.</summary>
public sealed class Zone
{
    public double X0 { get; set; }
    public double Y0 { get; set; }
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public Zone() { }

    /// <summary>Зона внутри кадра и не пустая (иначе расчёт границ при распознавании даёт мусор).</summary>
    public bool IsValid =>
        X0 >= 0 && Y0 >= 0 && X1 <= 1 && Y1 <= 1 && X1 > X0 && Y1 > Y0 &&
        !double.IsNaN(X0 + Y0 + X1 + Y1);

    /// <summary>Эта зона в долях другой (внешней) зоны, обрезанная по её границам. Нужна, когда снят уже вырезанный кусок кадра.</summary>
    public Zone RelativeTo(Zone outer)
    {
        double w = outer.X1 - outer.X0, h = outer.Y1 - outer.Y0;
        static double C(double v) => Math.Clamp(v, 0, 1);
        return new Zone(C((X0 - outer.X0) / w), C((Y0 - outer.Y0) / h), C((X1 - outer.X0) / w), C((Y1 - outer.Y0) / h));
    }
    public Zone(double x0, double y0, double x1, double y1) { X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; }
}

/// <summary>Порядок миниатюр в списке.</summary>
/// <summary>Порядок кадров в сетке. ActionRecent — сначала новые, а заголовок ставится там, где меняется действие (группы — подряд идущие кадры).</summary>
public enum ThumbSort { Time, Action, Place, ActionRecent }

public sealed class Settings
{
    public string RootFolder { get; set; } = DefaultRoot();

    /// <summary>Папка по умолчанию — в корне системного диска (C:\ShotDesk\Screenshots), чтобы не попасть под синхронизацию OneDrive.</summary>
    public static string DefaultRoot()
    {
        try
        {
            var sys = Environment.GetEnvironmentVariable("SystemDrive");
            if (!string.IsNullOrEmpty(sys) && Directory.Exists(sys + Path.DirectorySeparatorChar))
                return Path.Combine(sys + Path.DirectorySeparatorChar, "ShotDesk", "Screenshots");
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ShotDesk");
    }
    public int Rank { get; set; } = 1;

    // Захват и клавиши
    public string GameProcessName { get; set; } = "GTA5";
    public bool OnlyWhenGameFocused { get; set; } = true;
    /// <summary>Снимать весь экран, а не только окно игры.</summary>
    public bool CaptureFullScreen { get; set; }
    /// <summary>Клавиши шага событий HAD (предыдущий и следующий). Занимаются только в отделе HAD и пока игра в фокусе.</summary>
    public string HadStepPrevKey { get; set; } = "Num4";
    public string HadStepNextKey { get; set; } = "Num6";
    /// <summary>Глобальная клавиша «показать/скрыть заметки» (пусто — не назначена). Только с Ctrl/Alt/Shift/Win.</summary>
    public string NotesHotkey { get; set; } = "";

    public Dictionary<Place, string> Hotkeys { get; set; } = new()
    {
        [Place.City] = "Ctrl+Num7", [Place.SandyShores] = "Ctrl+Num8", [Place.Paleto] = "Ctrl+Num9",
    };

    // Зоны поиска (доли кадра)
    public Zone PlateZone { get; set; } = new(0.38, 0.78, 0.62, 1.00);
    public Zone BodycamZone { get; set; } = new(0.00, 0.40, 0.36, 0.86);
    /// <summary>Только плашка бодикамеры (заголовок, «Rec from», счётчик). Читается отдельно, если в широкой зоне счётчик не найден:
    /// карточки вызовов и чат над плашкой сбивают распознавание.</summary>
    public Zone BodycamTightZone { get; set; } = new(0.00, 0.715, 0.22, 0.815);
    public Zone PhoneZone { get; set; } = new(0.78, 0.30, 1.00, 1.00);
    /// <summary>Чат игры (левый верхний угол, без вкладок «Все / Фракция»). Читается только при проверке рации.</summary>
    public Zone ChatZone { get; set; } = new(0.00, 0.07, 0.33, 0.46);

    // Плашки: текст -> действие; игнорируемые — по вхождению
    public List<PlateRule> PlateRules { get; set; } = new()
    {
        new() { Text = "Вы вылечили",       Action = ActionKind.Pill },
        new() { Text = "Вы вакцинировали",  Action = ActionKind.Vaccine },
        new() { Text = "Вы реанимировали",  Action = ActionKind.Pmp },
        new() { Text = "справку о физ здоровье", Action = ActionKind.Cert },
        new() { Text = "справку о псих здоровье", Action = ActionKind.Cert },
    };
    public List<string> IgnoredPlates { get; set; } = new()
    {
        "за спасение игрока", "недостаточно средств", "макрос", "передал вам",
        "дефибриллятор сломался", "был отменён", "оплата за реанимацию",
    };
    public int FuzzyMaxDistance { get; set; } = 2;

    // Смены
    // Напоминания и монитор бодикамеры
    public int CameraCheckMinutes { get; set; } = 5;
    public int CameraRetryMinutes { get; set; } = 1;
    public int ReminderRepeatMinutes { get; set; } = 2;
    public int ToastSeconds { get; set; } = 2;
    /// <summary>Сколько секунд висят напоминания без своего срока (бодикамера выключена, напоминания дежурства). 0 — пока не исчезнут сами: камера включена, снимок сделан.</summary>
    public int NoticeSeconds { get; set; }
    public bool SoundEnabled { get; set; } = true;
    public int SoundVolume { get; set; } = 40;                 // 0..100
    /// <summary>Сигнал для каждого события; null — без звука.</summary>
    public Dictionary<SoundEvent, SoundId?> Sounds { get; set; } = SoundEvents.Defaults();
    public SoundId? SoundFor(SoundEvent e) =>
        Sounds.TryGetValue(e, out var id) ? id
        : e == SoundEvent.BriefingSoon ? SoundFor(SoundEvent.Soon)     // старые настройки: брифинг звучит как раньше
        : SoundEvents.Defaults()[e];
    /// <summary>Не играть звук, пока окно игры в фокусе (карточка при этом показывается).</summary>
    public bool MuteSoundInGame { get; set; }

    // Дополнительные уведомления
    /// <summary>Показывать ли карточку для события (звук задаётся отдельно: можно оставить только звук или только карточку).</summary>
    public Dictionary<SoundEvent, bool> Cards { get; set; } = SoundEvents.DefaultCards();
    public bool CardFor(SoundEvent e) =>
        Cards.TryGetValue(e, out var on) ? on
        : e != SoundEvent.BriefingSoon || CardFor(SoundEvent.Soon);
    /// <summary>Сколько секунд висит карточка события; нет записи: срок по умолчанию (у каждой карточки свой), 0: пока не закроют.</summary>
    public Dictionary<SoundEvent, int> CardSeconds { get; set; } = new();
    public int? CardSecondsFor(SoundEvent e) => CardSeconds != null && CardSeconds.TryGetValue(e, out var s) && s >= 0 ? s : null;
    public int SoonMinutes { get; set; } = 5;             // за сколько минут предупреждать о начале
    /// <summary>За сколько минут до брифинга HAD напомнить о подготовке (объявить сбор, собрать всё нужное).</summary>
    public int HadBriefingLeadMin { get; set; } = 25;
    public bool ShowSavedPath { get; set; } = true;       // в карточке «сохранено» путь к файлу
    /// <summary>Блок «Баллы» под карточкой дежурства в главном окне.</summary>
    public bool ShowPointsBlock { get; set; } = true;
    /// <summary>Блок «Баллы» свёрнут до одной строки (запоминается).</summary>
    public bool PointsBlockCollapsed { get; set; }
    /// <summary>Плашка поверх игры с текущим событием. null — по умолчанию: включена у HAD, выключена у остальных отделов.</summary>
    public bool? HudEnabled { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool HudOn => HudEnabled ?? Department == Department.HAD;
    public HudCorner HudCorner { get; set; } = HudCorner.TopRight;
    /// <summary>Сдвиг плашки от угла в единицах WPF (по умолчанию небольшой отступ от края).</summary>
    public double HudOffsetX { get; set; } = 8;
    public double HudOffsetY { get; set; } = 8;
    /// <summary>Свободное положение (HudCorner = Custom): доля свободного места по ширине и высоте экрана игры, 0 — слева/сверху, 1 — справа/снизу.</summary>
    public double HudFreeX { get; set; } = 1;
    public double HudFreeY { get; set; }
    public int HudOpacityPct { get; set; } = 80;
    public HudSize HudSize { get; set; } = HudSize.Normal;
    /// <summary>Клавиша «показать/спрятать плашку»; пусто — не задана.</summary>
    public string HudHotkey { get; set; } = "";
    /// <summary>Таблицы баллов («Средний состав», «Старший состав») и выбранная.</summary>
    public List<PointProfile> PointProfiles { get; set; } = PointTable.Defaults();
    public string ActivePointProfile { get; set; } = PointTable.Medium;
    public int DefaultDutyDurationMin { get; set; } = 60;
    public int DefaultDutyIntervalMin { get; set; } = 10;
    public int DefaultDutyToleranceMin { get; set; } = 4;
    /// <summary>Версия правил дежурства по отделу и рангу: при смене правил сохранённые по старому правилу значения переносятся один раз.</summary>
    public int DutyRuleVersion { get; set; }
    /// <summary>Сколько первых скриншотов дежурства могут быть просто больницей (холл, стойка): с бодикамерой, без плашки действия и без телефона. Они ложатся в папку дежурства.</summary>
    public int DutyHospitalShots { get; set; } = 3;

    // Работа программы
    public CloseBehavior CloseBehavior { get; set; } = CloseBehavior.Ask;
    public ThemeMode ThemeMode { get; set; } = ThemeMode.Auto;
    public ThemeScheme ThemeScheme { get; set; } = ThemeScheme.Dark;
    /// <summary>Стиль интерфейса: "classic" или "new" (см. UiStyles). Применяется при запуске.</summary>
    public string UiStyle { get; set; } = UiStyles.Classic;
    public ThumbSort ThumbSort { get; set; } = ThumbSort.Time;
    /// <summary>Цель по баллам на неделю (0 — не показывать).</summary>
    public int WeeklyPointsGoal { get; set; } = 500;
    /// <summary>Отдел: определяет норму на неделю и пункты проверки в отчёте.</summary>
    public Department Department { get; set; } = Department.PM;
    /// <summary>При скриншоте сверять счётчик плашки бодикамеры с прошлым показанием: не идёт или отстаёт от часов — камера выключена, кадр на проверку.</summary>
    public bool VerifyBodycamRunning { get; set; } = true;
    /// <summary>Если счётчик сверить не с чем (первый снимок после запуска), перечитать его через 3 секунды. Снимок при этом сохраняется на 3–6 секунд дольше.</summary>
    public bool RecheckUnsureCameraShots { get; set; }
    /// <summary>Выключенная бодикамера не показывает красный индикатор записи у плашки: нет индикатора — кадр на проверку.</summary>
    public bool VerifyRecordingDot { get; set; } = true;
    /// <summary>«На проверку» открывается на всё окно; по умолчанию — карточкой по центру с затемнённым фоном.</summary>
    public bool ReviewFullscreen { get; set; }
    /// <summary>Окно заметок открывается вместе с главным окном.</summary>
    public bool NotesWithMain { get; set; } = true;
    /// <summary>Плавное появление и исчезновение страниц поверх главного окна.</summary>
    public bool AnimationsEnabled { get; set; } = true;
    /// <summary>Скорость анимаций: 0 — быстро, 1 — обычно, 2 — медленно.</summary>
    public int AnimationSpeed { get; set; } = 1;
    /// <summary>Затемнение фона за страницей: 0 — нет, 1 — слабое, 2 — обычное, 3 — сильное.</summary>
    public int PageDim { get; set; } = 2;
    /// <summary>Не используется с 1.4.1: индикатор ищется по строке заголовка плашки (она зависит от размера миникарты). Оставлено для совместимости настроек.</summary>
    public Zone BodycamDotZone { get; set; } = new(0.180, 0.735, 0.205, 0.760);
    /// <summary>Где искать новые версии: репозиторий GitHub, ссылка на папку Яндекс Диска, папка на диске или ссылка на version.json.</summary>
    public string UpdateSource { get; set; } = "";
    public bool CheckUpdatesOnStart { get; set; } = true;
    /// <summary>Идентификатор приложения Яндекса (oauth.yandex.ru) для входа в облако. Пусто — берётся из файла cloud-client.txt рядом с программой.</summary>
    public string CloudClientId { get; set; } = "";
    /// <summary>Какое облако работает: "yandex" или "google". Смена применяется после перезапуска.</summary>
    public string CloudProvider { get; set; } = "yandex";
    /// <summary>Идентификатор приложения Google (Cloud Console) и его секрет. Пусто — берётся из файла cloud-google.txt рядом с программой.</summary>
    public string CloudGoogleClientId { get; set; } = "";
    public string CloudGoogleClientSecret { get; set; } = "";
    /// <summary>Корневая папка программы в облаке.</summary>
    public string CloudRootFolder { get; set; } = "/EMS";
    /// <summary>Выкладывать в облако, только когда окно игры не в фокусе (чтобы не отнимать канал и диск у игры).</summary>
    public bool CloudOnlyWhenGameIdle { get; set; } = true;
    /// <summary>Состав недельного отчёта: ключ пункта → включён ли. Чего здесь нет, то по умолчанию: обычные действия включены, остальное выключено.</summary>
    public Dictionary<string, bool> CloudReport { get; set; } = new();
    /// <summary>Версия, от которой пользователь отказался при запуске: о ней больше не спрашиваем (кнопка в окне остаётся).</summary>
    public string SkippedUpdateVersion { get; set; } = "";
    public bool BackupEnabled { get; set; } = true;
    public int BackupKeepDays { get; set; } = 7;
    public bool DiskWarnEnabled { get; set; } = true;
    public int DiskMinFreeGb { get; set; } = 5;
    public bool FirstRunCompleted { get; set; }

    /// <summary>Смены (МСК): день с 8:00; ночь с 22:00, в субботу с 21:00, в воскресенье с 20:00.</summary>
    public int DayShiftStartHour { get; set; } = 12;
    public int NightShiftStartHour { get; set; } = 22;
    public int SaturdayNightStartHour { get; set; } = 21;
    public int SundayNightStartHour { get; set; } = 20;

    /// <summary>Устарело: срок хранения теперь задаётся в неделях (KeepWeeks). Поле оставлено для совместимости со старыми настройками.</summary>
    public int ScheduleKeepDays { get; set; } = 60;

    /// <summary>
    /// Сколько недель хранятся скриншоты. Папка недели, последний день которой старше этого срока, удаляется с диска насовсем,
    /// а завершённые дежурства и брифинги старше срока убираются из расписания. 0 — ничего не удалять.
    /// </summary>
    public int KeepWeeks { get; set; } = 8;

    /// <summary>Человек сам указал срок хранения и прочитал предупреждение об удалении насовсем. Пока false, кадры не удаляются.</summary>
    public bool RetentionConfirmed { get; set; }

    /// <summary>Версия тарифа баллов и границ смен. Если в файле её нет, старые стандартные цены заменяются новыми.</summary>
    public int PointsVersion { get; set; } = 2;

    /// <summary>Версия ручных строк. Если в файле её нет, в сохранённые профили добавляются новые строки проверок.</summary>
    public int CountersVersion { get; set; } = 3;

    /// <summary>Версия правил смен. Если в файле её нет, прежняя граница дня 8:00 заменяется на 12:00.</summary>
    public int ShiftsVersion { get; set; } = 1;

    /// <summary>Ранг, с которого ПМП считается дневным уже с SeniorPmpDayStartHour (остальные действия у старшего состава с общей границы).</summary>
    public int SeniorRank { get; set; } = 10;
    public int SeniorPmpDayStartHour { get; set; } = 8;

    /// <summary>Настройки только что обновлены под новую версию (нужно сохранить файл).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool JustMigrated { get; set; }

    // Имена папок и файлов
    /// <summary>Виды действий: плашка → папка и имя файла.</summary>
    public List<ActionDef> Actions { get; set; } = ActionDef.Defaults();
    public Dictionary<Place, string> PlaceNames { get; set; } = new()
    {
        [Place.City] = "Город", [Place.SandyShores] = "Сэнди-Шорс", [Place.Paleto] = "Палето-Бэй",
    };
    public string DayName { get; set; } = "День";
    public string NightName { get; set; } = "Ночь";
    public string DutyFolder { get; set; } = "Дежурства";
    public string BriefingFolder { get; set; } = "Брифинги";
    /// <summary>Прежнее имя папки брифингов (с опечаткой): в старых неделях она остаётся на диске.</summary>
    public const string LegacyBriefingFolder = "Бриффинги";
    public string RadioFolder { get; set; } = "Рация";
    public string AbsenceFolder { get; set; } = "Прогулы";
    public string ItemsFolder { get; set; } = "Предметы";
    public string ReviewFolder { get; set; } = "На проверку";
    public string IncomingFolder { get; set; } = "В обработке";
    public string DutyLabel { get; set; } = "Дежурство";
    public string BriefingLabel { get; set; } = "Брифинг";

    public string HadFolderOf(HadKind k) => k switch { HadKind.Radio => RadioFolder, HadKind.Absence => AbsenceFolder, _ => ItemsFolder };
    public string HadLabelOf(HadKind k) => k switch { HadKind.Radio => "Рация", HadKind.Absence => "Прогулы", _ => "Предметы" };
    public bool IsBriefingFolder(string name) =>
        name == BriefingFolder || (BriefingFolder == "Брифинги" && name == LegacyBriefingFolder);
    /// <summary>Папка брифингов в этой неделе: уже существующая (новая или прежняя), иначе — по настройкам.</summary>
    public string BriefingFolderIn(string week)
    {
        try
        {
            if (Directory.Exists(Path.Combine(RootFolder, week, BriefingFolder))) return BriefingFolder;
            if (BriefingFolder == "Брифинги" && Directory.Exists(Path.Combine(RootFolder, week, LegacyBriefingFolder))) return LegacyBriefingFolder;
        }
        catch { }
        return BriefingFolder;
    }
    public bool IsHadFolder(string name) => name == RadioFolder || name == AbsenceFolder || name == ItemsFolder;

    public ActionDef? DefOf(ActionKind k) => Actions.FirstOrDefault(a => a.Id == k.Id);
    public string LabelOf(ActionKind k) => DefOf(k)?.Label is { Length: > 0 } l ? l : k.Id;
    public string FolderOf(ActionKind k) => DefOf(k)?.Folder is { Length: > 0 } f ? f : k.Id;
    public bool SplitsByShift(ActionKind k) => DefOf(k)?.SplitByShift ?? false;
    public bool SplitsByPlace(ActionKind k) => DefOf(k)?.SplitByPlace ?? true;
    /// <summary>Имя папки места для этого действия.</summary>
    public string PlaceFolderOf(ActionKind k, Place p) =>
        DefOf(k)?.PlaceFolders.GetValueOrDefault(p) is { Length: > 0 } custom ? custom : PlaceNames[p];

    /// <summary>Версия набора действий: если в файле её нет, к старому набору добавляются «Справки».</summary>
    public int ActionsVersion { get; set; } = 1;

    public static Settings Load(string path)
    {
        return ParseText(File.ReadAllText(path));
    }

    static Settings ParseText(string text)
    {
        Settings s;
        try { s = JsonSerializer.Deserialize<Settings>(text, JsonDefaults.Options) ?? new Settings(); }
        catch (JsonException) { s = ParseLenient(text); }   // не повреждён, а непонятен (например, записан более новой версией)
        s.EnsurePlaceNames();
        s.EnsureZones();
        s.EnsureLimits();
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind == JsonValueKind.Object && !doc.RootElement.TryGetProperty("PointsVersion", out _))
            s.MigratePointsV2();
        if (doc.RootElement.ValueKind == JsonValueKind.Object && !doc.RootElement.TryGetProperty("ShiftsVersion", out _))
        {
            if (s.DayShiftStartHour == 8 && s.NightShiftStartHour == 22) s.DayShiftStartHour = 12;
            s.ShiftsVersion = 1; s.JustMigrated = true;
        }
        if (doc.RootElement.ValueKind == JsonValueKind.Object && !doc.RootElement.TryGetProperty("ActionsVersion", out _))
            s.AddCertificatesIfMissing();
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            var counters = doc.RootElement.TryGetProperty("CountersVersion", out var cv) && cv.TryGetInt32(out var n) ? n : 0;
            if (counters < 1) s.AddReportCheckCounters();
            if (counters < 2) s.AddBriefingRoles();
            if (counters < 3) s.AddPointSystemRows();
        }
        s.EnsureDepartmentProfiles();
        // строка «участие» у HAD была только в пробной сборке: участия в брифинге у HAD нет
        foreach (var profile in s.PointProfiles ?? new())
            if (profile.Counters.RemoveAll(c => c.Id == "had-brief-part") > 0) s.JustMigrated = true;
        if (s.BriefingFolder == LegacyBriefingFolder) s.BriefingFolder = "Брифинги";
        if (s.BriefingLabel == "Бриффинг") s.BriefingLabel = "Брифинг";
        return s;
    }

    /// <summary>
    /// Файл читается целиком, но одно поле не разобрать: чаще всего его записала более новая версия ShotDesk
    /// (новый звук или вид карточки, которого эта версия не знает). Раньше из-за этого сбрасывались ВСЕ настройки;
    /// теперь берётся всё, что понятно, а непонятные поля остаются по умолчанию. Действительно битый JSON — ошибка, как раньше.
    /// </summary>
    static Settings ParseLenient(string text)
    {
        using var doc = JsonDocument.Parse(text);   // испорченный файл бросит здесь — тогда сработает восстановление из копии
        var s = new Settings();
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return s;
        var props = typeof(Settings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                        && !Attribute.IsDefined(p, typeof(System.Text.Json.Serialization.JsonIgnoreAttribute)))
            .ToDictionary(p => p.Name, StringComparer.Ordinal);
        var skipped = new List<string>();
        foreach (var el in doc.RootElement.EnumerateObject())
        {
            if (!props.TryGetValue(el.Name, out var p)) continue;
            try { p.SetValue(s, el.Value.Deserialize(p.PropertyType, JsonDefaults.Options)); }
            catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
            {
                // словарь (звуки, карточки): берём понятные записи, а незнакомые ключи пропускаем
                if (p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(Dictionary<,>) && el.Value.ValueKind == JsonValueKind.Object)
                {
                    var args = p.PropertyType.GetGenericArguments();
                    // поверх значений по умолчанию: то, чего в файле нет или что не понять, остаётся как у новой установки
                    var dict = p.GetValue(s) as System.Collections.IDictionary ?? (System.Collections.IDictionary)Activator.CreateInstance(p.PropertyType)!;
                    foreach (var kv in el.Value.EnumerateObject())
                    {
                        try
                        {
                            var key = JsonSerializer.Deserialize(JsonSerializer.Serialize(kv.Name), args[0], JsonDefaults.Options);
                            if (key != null) dict[key] = kv.Value.Deserialize(args[1], JsonDefaults.Options);
                        }
                        catch (Exception e2) when (e2 is JsonException or NotSupportedException or ArgumentException) { skipped.Add(el.Name + "." + kv.Name); }
                    }
                    p.SetValue(s, dict);
                }
                else skipped.Add(el.Name);
            }
        }
        if (skipped.Count > 0) AppLog.Write("Настройки: не разобраны поля (оставлены по умолчанию): " + string.Join(", ", skipped));
        return s;
    }

    /// <summary>Гос. волны подают только DI и PSED: у остальных отделов это действие не предлагается и по плашке не узнаётся.</summary>
    public bool UsesGovWave() => Department is Department.DI or Department.PSED;

    /// <summary>Действие положено отделу. Из списка Actions лишнее не удаляется: при возврате в DI или PSED всё остаётся как было.</summary>
    public bool IsActionShown(ActionKind kind) => kind != ActionKind.GovWave || UsesGovWave();

    /// <summary>Действия, которые предлагаются в окнах для текущего отдела.</summary>
    public IEnumerable<ActionDef> ShownActions() => Actions.Where(a => IsActionShown(a.Kind));

    /// <summary>Для HAD и PSED в список профилей добавляются профили отдела (если их ещё нет); для DI и PSED ещё и действие «Гос. волна» с её плашкой.</summary>
    public void EnsureDepartmentProfiles()
    {
        if (UsesGovWave()) AddGovWaveIfMissing();
        var defaults = Department switch
        {
            Department.HAD => PointTable.HadDefaults(),
            Department.PSED => PointTable.PsedDefaults(),
            Department.DI => PointTable.DiDefaults(),
            _ => null,
        };
        if (defaults == null) return;
        PointProfiles ??= new();
        foreach (var p in defaults)
        {
            var have = PointProfiles.FirstOrDefault(x => x.Name == p.Name);
            if (have == null) { PointProfiles.Add(p); continue; }
            // профиль уже сохранён: новые строки отдела добавляются в него, ваши цены не трогаются; снятая строка лекций (sd165) убирается
            if (Department == Department.PSED)
            {
                have.Counters.RemoveAll(x => x.Id == "psed-lecture");
                foreach (var c in p.Counters)
                    if (have.Counters.All(x => x.Id != c.Id)) have.Counters.Add(new PointCounter { Id = c.Id, Title = c.Title, Points = c.Points });
            }
        }
    }

    public const string GovWavePlate = "Ваше объявление было одобрено";

    /// <summary>Действие «Гос. волна» и плашка «Ваше объявление было одобрено» (нужны DI и PSED).</summary>
    public void AddGovWaveIfMissing()
    {
        Actions ??= new();
        PlateRules ??= new();
        if (Actions.All(a => a.Id != ActionKind.GovWave.Id)) Actions.Add(ActionDef.GovWaveDefault());
        if (PlateRules.All(r => r.Text != GovWavePlate)) PlateRules.Add(new PlateRule { Text = GovWavePlate, Action = ActionKind.GovWave });
    }

    /// <summary>Значения, с которыми программа не работает (границы смен, повтор напоминаний, срок хранения), заменяются стандартными.</summary>
    public void EnsureLimits()
    {
        var d = new Settings();
        if (DayShiftStartHour is < 0 or > 23) DayShiftStartHour = d.DayShiftStartHour;
        if (NightShiftStartHour <= DayShiftStartHour || NightShiftStartHour > 23) NightShiftStartHour = Math.Max(DayShiftStartHour + 1, d.NightShiftStartHour);
        if (SaturdayNightStartHour <= DayShiftStartHour || SaturdayNightStartHour > 23) SaturdayNightStartHour = NightShiftStartHour;
        if (SundayNightStartHour <= DayShiftStartHour || SundayNightStartHour > 23) SundayNightStartHour = NightShiftStartHour;
        if (ReminderRepeatMinutes < 1) ReminderRepeatMinutes = 1;
        // settings.json правят и руками: нулевые и отрицательные интервалы дали бы непрерывный цикл или исключение
        if (CameraCheckMinutes < 1) CameraCheckMinutes = d.CameraCheckMinutes;
        if (CameraRetryMinutes < 1) CameraRetryMinutes = d.CameraRetryMinutes;
        if (ToastSeconds < 1) ToastSeconds = d.ToastSeconds;
        if (NoticeSeconds < 0) NoticeSeconds = 0;
        SoundVolume = Math.Clamp(SoundVolume, 0, 100);
        HudOpacityPct = Math.Clamp(HudOpacityPct, 40, 100);
        if (!Enum.IsDefined(HudCorner)) HudCorner = HudCorner.TopRight;
        if (!Enum.IsDefined(HudSize)) HudSize = HudSize.Normal;
        if (double.IsNaN(HudOffsetX) || Math.Abs(HudOffsetX) > 5000) HudOffsetX = d.HudOffsetX;
        if (double.IsNaN(HudOffsetY) || Math.Abs(HudOffsetY) > 5000) HudOffsetY = d.HudOffsetY;
        HudHotkey ??= "";
        CloudClientId = (CloudClientId ?? "").Trim();
        CloudGoogleClientId = (CloudGoogleClientId ?? "").Trim();
        CloudGoogleClientSecret = (CloudGoogleClientSecret ?? "").Trim();
        CloudProvider = CloudController.KindOf(CloudProvider) == CloudKind.Google ? "google" : "yandex";
        CloudReport ??= new();
        UiStyle = UiStyles.Normalize(UiStyle);
        if (string.IsNullOrWhiteSpace(CloudRootFolder) || CloudRootFolder.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|' }) >= 0) CloudRootFolder = "/EMS";
        if (double.IsNaN(HudFreeX) || HudFreeX is < 0 or > 1) HudFreeX = d.HudFreeX;
        if (double.IsNaN(HudFreeY) || HudFreeY is < 0 or > 1) HudFreeY = d.HudFreeY;
        if (SoonMinutes is < 1 or > 60) SoonMinutes = d.SoonMinutes;
        if (HadBriefingLeadMin is < 1 or > 180) HadBriefingLeadMin = d.HadBriefingLeadMin;
        if (DefaultDutyDurationMin is < 1 or > 720) DefaultDutyDurationMin = d.DefaultDutyDurationMin;
        if (DefaultDutyIntervalMin < 1) DefaultDutyIntervalMin = d.DefaultDutyIntervalMin;
        if (DefaultDutyToleranceMin < 0 || DefaultDutyToleranceMin >= DefaultDutyIntervalMin) DefaultDutyToleranceMin = Math.Min(d.DefaultDutyToleranceMin, DefaultDutyIntervalMin - 1);
        if (ScheduleKeepDays is < 7 or > 3650) ScheduleKeepDays = d.ScheduleKeepDays;
        if (KeepWeeks != 0 && (KeepWeeks < 2 || KeepWeeks > 260)) KeepWeeks = d.KeepWeeks;
        if (DutyRuleVersion < 2)
        {
            // у HAD интервал дежурства задаётся рангом (средний 15, старший 10): один раз приводим сохранённые значения к правилу
            if (DepartmentProfiles.DutyFor(Department, Rank, SeniorRank) is { } rule)
            { DefaultDutyIntervalMin = rule.IntervalMin; DefaultDutyToleranceMin = rule.ToleranceMin; }
            DutyRuleVersion = 2;
        }
    }

    /// <summary>
    /// Переход на новый тариф: стандартные профили баллов, которые вы не меняли, заменяются новыми;
    /// изменённые остаются. День начинается с 8:00, если стояла прежняя граница 12:00.
    /// </summary>
    public void MigratePointsV2()
    {
        var oldDefaults = PointTable.DefaultsV1();
        var fresh = PointTable.Defaults();
        var replaced = new List<string>();
        var kept = new List<string>();
        PointProfiles ??= new();
        foreach (var np in fresh)
        {
            var idx = PointProfiles.FindIndex(p => p.Name == np.Name);
            if (idx < 0) { PointProfiles.Add(np); replaced.Add(np.Name); continue; }
            var old = oldDefaults.FirstOrDefault(o => o.Name == np.Name);
            if (old != null && PointProfiles[idx].SameAs(old)) { PointProfiles[idx] = np; replaced.Add(np.Name); }
            else kept.Add(np.Name);
        }
        if (DayShiftStartHour == 12 && NightShiftStartHour == 22) DayShiftStartHour = 8;
        PointsVersion = 2;
        JustMigrated = true;
        var text = "Обновлены баллы и смены: день теперь с 8:00 до 22:00 (в субботу до 21:00, в воскресенье до 20:00), дежурство — 40 баллов у среднего и 50 у старшего состава.";
        if (replaced.Count > 0) text += $" Профили заменены на новые: {string.Join(", ", replaced)}.";
        if (kept.Count > 0) text += $" Профили, которые вы меняли, не тронуты: {string.Join(", ", kept)}. Применить стандартные цены можно в «Настройки → Действия и баллы → Сбросить к стандартным ценам».";
        DataRecovery.AddNote(text);
    }

    /// <summary>Один раз добавляет в сохранённые профили строки проверок из еженедельных отчётов. Цена проверки еженедельного
    /// отчёта поднимается, только если стояла прежняя стандартная (10); свои цены и строки не трогаются.</summary>
    public void AddReportCheckCounters()
    {
        CountersVersion = 1;
        if (PointProfiles == null) return;
        var fresh = PointTable.Defaults().Concat(PointTable.HadDefaults()).ToList();
        string[] added = { "dutyrep", PointTable.Had.PenaltyCheck, PointTable.Had.AbsenceCheck };
        var changed = false;
        foreach (var have in PointProfiles)
        {
            var std = fresh.FirstOrDefault(p => p.Name == have.Name);
            if (std == null) continue;
            var weekly = have.Counters.FirstOrDefault(c => c.Id == "weekly");
            if (weekly is { Points: 10 } && std.Counters.FirstOrDefault(c => c.Id == "weekly") is { } w && w.Points != 10) { weekly.Points = w.Points; changed = true; }
            var at = weekly == null ? have.Counters.Count : have.Counters.IndexOf(weekly) + 1;
            foreach (var c in std.Counters.Where(c => added.Contains(c.Id)))
            {
                if (have.Counters.Any(x => x.Id == c.Id || string.Equals(x.Title, c.Title, StringComparison.OrdinalIgnoreCase))) continue;
                have.Counters.Insert(at++, new PointCounter { Id = c.Id, Title = c.Title, Points = c.Points });
                changed = true;
            }
        }
        if (changed) { JustMigrated = true; DataRecovery.AddNote("В отчёт добавлены строки проверок (дежурства, взыскания, прогулы) и обновлена цена проверки еженедельного отчёта. Цены можно изменить в «Настройки → Действия и баллы»."); }
    }

    /// <summary>Один раз ставит старшему составу 20 баллов за участие и соучастие в брифинге.
    /// Меняются только прежние стандартные цены, свои не трогаются.</summary>
    public void AddBriefingRoles()
    {
        CountersVersion = 2;
        if (PointProfiles == null) return;
        var changed = false;
        foreach (var p in PointProfiles)
        {
            var was = p.Name == PointTable.PsedSenior ? 80 : 0;
            if (p.Name is PointTable.Senior or PointTable.PsedSenior && p.ValueOf(PointKeys.Briefing) == was)
            {
                p.Values[PointKeys.Briefing] = 20; changed = true;
            }
            if (p.Name == PointTable.HadSenior && p.Counters.FirstOrDefault(c => c.Id == PointTable.Had.BriefCo) is { Points: 15 } co)
            {
                co.Points = 20; changed = true;
            }
        }
        if (changed) { JustMigrated = true; DataRecovery.AddNote("Брифинг: у старшего состава участие и соучастие дают по 20 баллов. Цены можно изменить в «Настройки → Действия и баллы»."); }
    }

    /// <summary>Один раз дополняет стандартные профили строками из общей системы баллов (поставка, мероприятия, отработки,
    /// заявки, выезд на банк) и ставит HAD цену проверки еженедельного отчёта 20, если стояла прежняя 15. Свои цены не трогаются.</summary>
    public void AddPointSystemRows()
    {
        CountersVersion = 3;
        if (PointProfiles == null) return;
        var fresh = PointTable.Defaults().Concat(PointTable.HadDefaults()).Concat(PointTable.PsedDefaults()).ToList();
        string[] added = { "otr", "apps", "bank", "supply", "event" };
        var changed = false;
        foreach (var have in PointProfiles)
        {
            var std = fresh.FirstOrDefault(p => p.Name == have.Name);
            if (std == null) continue;
            if (have.Name is PointTable.HadMedium or PointTable.HadSenior
                && have.Counters.FirstOrDefault(c => c.Id == "weekly") is { Points: 15 } weekly) { weekly.Points = 20; changed = true; }
            foreach (var c in std.Counters.Where(c => added.Contains(c.Id)))
            {
                if (have.Counters.Any(x => x.Id == c.Id || string.Equals(x.Title, c.Title, StringComparison.OrdinalIgnoreCase))) continue;
                have.Counters.Add(new PointCounter { Id = c.Id, Title = c.Title, Points = c.Points });
                changed = true;
            }
        }
        if (changed) { JustMigrated = true; DataRecovery.AddNote("Баллы сверены с общей системой: добавлены недостающие строки отчёта. Цены можно изменить в «Настройки → Действия и баллы»."); }
    }

    /// <summary>Неверная зона распознавания (за пределами кадра, пустая) заменяется зоной по умолчанию.</summary>
    public void EnsureZones()
    {
        var d = new Settings();
        if (PlateZone is not { IsValid: true }) PlateZone = d.PlateZone;
        if (BodycamZone is not { IsValid: true }) BodycamZone = d.BodycamZone;
        if (BodycamTightZone is not { IsValid: true }) BodycamTightZone = d.BodycamTightZone;
        if (PhoneZone is not { IsValid: true }) PhoneZone = d.PhoneZone;
        if (ChatZone is not { IsValid: true }) ChatZone = d.ChatZone;
        if (BodycamDotZone is not { IsValid: true }) BodycamDotZone = d.BodycamDotZone;
    }

    /// <summary>Имена всех мест должны быть заданы: иначе раскладка кадра падает на первом же обращении.</summary>
    public void EnsurePlaceNames()
    {
        var def = new Settings().PlaceNames;
        PlaceNames ??= new();
        foreach (var p in Enum.GetValues<Place>())
            if (!PlaceNames.TryGetValue(p, out var n) || string.IsNullOrWhiteSpace(n)) PlaceNames[p] = def[p];
    }

    /// <summary>Действие «Справка» и две его плашки (физическое и психическое здоровье), если их ещё нет.</summary>
    public void AddCertificatesIfMissing()
    {
        if (Actions.All(a => a.Id != ActionKind.Cert.Id) &&
            Actions.All(a => !string.Equals(a.Folder, "Справки", StringComparison.OrdinalIgnoreCase) &&
                             !string.Equals(a.Label, "Справка", StringComparison.OrdinalIgnoreCase)))
            Actions.Add(ActionDef.CertDefault());
        if (Actions.Any(a => a.Id == ActionKind.Cert.Id))
            foreach (var text in new[] { "справку о физ здоровье", "справку о псих здоровье" })
                if (PlateRules.All(r => r.Text != text)) PlateRules.Add(new PlateRule { Text = text, Action = ActionKind.Cert });
        ActionsVersion = 1;
    }

    public Settings Clone() =>
        JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this, JsonDefaults.Options), JsonDefaults.Options)!;

    /// <summary>Переносит все значения из другого экземпляра, не заменяя сам объект (на него ссылаются службы).</summary>
    public void CopyFrom(Settings other)
    {
        foreach (var prop in typeof(Settings).GetProperties())
            if (prop.CanRead && prop.CanWrite) prop.SetValue(this, prop.GetValue(other));
    }

    public static Settings LoadOrCreate(string path)
    {
        if (File.Exists(path))
        {
            var loaded = DataRecovery.Load(path, text => ParseText(text), "Настройки (settings.json)");
            if (loaded != null)
            {
                if (loaded.JustMigrated) { loaded.JustMigrated = false; loaded.Save(path); }
                return loaded;
            }
            var fresh = new Settings();
            fresh.Save(path);
            return fresh;
        }
        var s = new Settings();
        s.Save(path);
        return s;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        SafeFile.WriteAllText(path, JsonSerializer.Serialize(this, JsonDefaults.Options));
    }
}

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };
}
