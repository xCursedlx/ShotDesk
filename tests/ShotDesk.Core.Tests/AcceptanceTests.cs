using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class AcceptanceTests
{
    static readonly Settings S = new();
    static readonly PlacementPlanner P = new(S);
    const string Pill = "Вы вылечили #100005";

    static PlacementResult Run(string time, Place place, FrameAnalysis f, string? duty = null, DateTime? forced = null,
        IReadOnlyList<FolderRef>? briefings = null) =>
        P.Plan(new PlacementRequest(f, place, DateTime.Parse(time), 7,
            duty == null ? null : new FolderRef("05.10_11.10", duty), forced, briefings));

    static FrameAnalysis Frame(params string[] plates) => new(plates, true, false);
    static string Dir(params string[] p) => Path.Combine(p);

    [Fact]
    public void Certificate_notice_wrapped_onto_two_lines_is_still_a_certificate()
    {
        var c = new PlateClassifier(S);
        // длинное имя переносит уведомление: «…мед. справку о псих.» / «здоровье. Заработано $2500»
        Assert.Equal(ActionKind.Cert, c.PickBottom(new[] { "Вы выдали Petr Petrov мед. справку о псих.", "здоровье. Заработано $2500" }));
        Assert.Equal(ActionKind.Cert, c.PickBottom(new[] { "Вы выдали Petr Petrov мед. справку о физ.", "здоровье. Заработано $1250" }));
        Assert.Equal(ActionKind.Cert, c.PickBottom(new[] { "Вы выдали Ivan Ivanov мед. справку о физ. здоровье. Заработано $1250" }));   // без переноса, как раньше
        Assert.Null(c.PickBottom(new[] { "Заработано $2500", "здоровье." }));
        // снизу засчитывается более позднее действие
        Assert.Equal(ActionKind.Cert, c.PickBottom(new[] { Pill, "Вы выдали Petr Petrov мед. справку о псих.", "здоровье. Заработано $2500" }));
    }

    [Fact] // 1
    public void Pill_City_Sunday_Night_Belongs_To_Old_Week() =>
        Assert.Equal(Dir("28.09_04.10", "Ранг_07", "Таблетки", "Город"),
            Run("2026-10-04 02:48:00", Place.City, Frame(Pill)).Directories[0]);

    [Fact] // 2
    public void Pill_Paleto() =>
        Assert.Equal(Dir("05.10_11.10", "Ранг_07", "Таблетки", "Палето-Бэй"),
            Run("2026-10-10 18:14:00", Place.Paleto, Frame(Pill)).Directories[0]);

    [Fact] // 3
    public void Two_Pill_Plates_Bottom_Wins()
    {
        var r = Run("2026-10-14 18:49:00", Place.City, Frame("Вы вылечили #1001", "Вы вылечили #100005"));
        Assert.Equal(Dir("12.10_18.10", "Ранг_07", "Таблетки", "Город"), r.Directories[0]);
    }

    [Fact] // 4
    public void Vaccine_Ignores_Transfer_Plate() =>
        Assert.Equal(Dir("28.09_04.10", "Ранг_07", "Вакцины", "Город"),
            Run("2026-10-01 20:56:00", Place.City,
                Frame("#1002 передал вам $2500", "Вы вакцинировали #1003")).Directories[0]);

    [Fact] // 5
    public void Pmp_Three_Plates_Needed_Is_Top() =>
        Assert.Equal(Dir("12.10_18.10", "Ранг_07", "ПМП", "День", "Загород"),
            Run("2026-10-14 17:04:00", Place.SandyShores,
                Frame("Вы реанимировали #881", "Вы получили $750 за спасение игрока",
                      "Оплата за реанимацию игрока будет доступна через несколько секунд")).Directories[0]);

    [Fact] // 6
    public void Pmp_Night_City() =>
        Assert.Equal(Dir("12.10_18.10", "Ранг_07", "ПМП", "Ночь", "Город"),
            Run("2026-10-15 22:22:00", Place.City, Frame("Вы реанимировали #881")).Directories[0]);

    [Fact] // 7
    public void Phone_During_Duty()
    {
        var r = Run("2026-10-10 16:51:00", Place.City, new FrameAnalysis(new string[0], true, true),
            duty: "Дежурство_10.10_16-50");
        Assert.Equal(Dir("05.10_11.10", "Дежурства", "Дежурство_10.10_16-50"), r.Directories[0]);
    }

    [Fact] // 7б
    public void Phone_Without_Duty_Goes_To_Review() =>
        Assert.True(Run("2026-10-10 16:51:00", Place.City, new FrameAnalysis(new string[0], true, true)).IsReview);

    [Fact] // 8
    public void No_Action_Plate_Goes_To_Review() =>
        Assert.True(Run("2026-10-14 18:49:00", Place.City, Frame()).IsReview);

    [Fact]
    public void Missing_Bodycam_Goes_To_Review() =>
        Assert.True(Run("2026-10-14 18:49:00", Place.City, new FrameAnalysis(new[] { Pill }, false, false)).IsReview);

    [Fact]
    public void Review_Folder_Is_Inside_Week() =>
        Assert.Equal(Dir("12.10_18.10", "На проверку"),
            Run("2026-10-14 18:49:00", Place.City, Frame()).Directories[0]);

    [Fact] // кнопка «Новая неделя»
    public void Forced_Week_Moves_Sunday_Shots_To_Next_Week() =>
        Assert.Equal(Dir("05.10_11.10", "Ранг_07", "Таблетки", "Город"),
            Run("2026-10-04 15:00:00", Place.City, Frame(Pill), forced: new DateTime(2026, 10, 5)).Directories[0]);

    [Fact]
    public void Forced_Week_Is_Ignored_Once_Calendar_Catches_Up() =>
        Assert.Equal("05.10_11.10", TimeRules.WeekFolder(DateTime.Parse("2026-10-07 10:00:00"), new DateTime(2026, 10, 5)));

    [Fact]
    public void AppState_StartNewWeek_Points_To_Next_Monday()
    {
        var st = new AppState();
        st.StartNewWeek(DateTime.Parse("2026-10-04 15:00:00"));   // воскресенье
        Assert.Equal(new DateTime(2026, 10, 5), st.ForcedMonday);
    }

    [Fact] // 9
    public void Counter_Stuck_At_Zero_Means_Off() =>
        Assert.Equal(CameraState.Off, BodycamCounter.Evaluate(TimeSpan.Zero, TimeSpan.Zero));

    [Fact]
    public void Counter_Growing_Or_Reset_Means_On()
    {
        Assert.Equal(CameraState.On, BodycamCounter.Evaluate(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(14)));
        Assert.Equal(CameraState.On, BodycamCounter.Evaluate(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(2)));
        Assert.Equal(CameraState.Unknown, BodycamCounter.Evaluate(null, TimeSpan.Zero));
    }

    [Fact]
    public void Ocr_Typos_Are_Tolerated()
    {
        var c = new PlateClassifier(S);
        Assert.Equal(ActionKind.Pmp, c.Classify("Вы реанимнровали #881"));
        Assert.Equal(ActionKind.Pill, c.Classify("Вывылечили #100004"));      // пропал пробел
        Assert.Equal(ActionKind.Vaccine, c.Classify("вы вакцинировали #100006"));
        Assert.Null(c.Classify("Вы получили $750 за спасение игрока"));
    }

    [Fact]
    public void Shift_Boundaries()
    {
        // среда: день 12:00–22:00
        Assert.Equal(Shift.Night, TimeRules.ShiftOf(DateTime.Parse("2026-10-14 11:59:59"), S));
        Assert.Equal(Shift.Night, TimeRules.ShiftOf(DateTime.Parse("2026-10-14 08:00:00"), S));
        Assert.Equal(Shift.Day, TimeRules.ShiftOf(DateTime.Parse("2026-10-14 12:00:00"), S));
        Assert.Equal(Shift.Day, TimeRules.ShiftOf(DateTime.Parse("2026-10-14 21:59:59"), S));
        Assert.Equal(Shift.Night, TimeRules.ShiftOf(DateTime.Parse("2026-10-14 22:00:00"), S));
    }

    [Fact]
    public void Night_starts_earlier_on_saturday_and_sunday()
    {
        // суббота 17.10: ночь с 21:00; воскресенье 18.10: с 20:00; утро воскресенья и понедельника — ночь до 12:00
        Assert.Equal(Shift.Day, TimeRules.ShiftOf(DateTime.Parse("2026-10-17 20:59:59"), S));
        Assert.Equal(Shift.Night, TimeRules.ShiftOf(DateTime.Parse("2026-10-17 21:00:00"), S));
        Assert.Equal(Shift.Night, TimeRules.ShiftOf(DateTime.Parse("2026-10-18 11:59:59"), S));
        Assert.Equal(Shift.Day, TimeRules.ShiftOf(DateTime.Parse("2026-10-18 12:00:00"), S));
        Assert.Equal(Shift.Day, TimeRules.ShiftOf(DateTime.Parse("2026-10-18 19:59:59"), S));
        Assert.Equal(Shift.Night, TimeRules.ShiftOf(DateTime.Parse("2026-10-18 20:00:00"), S));
        Assert.Equal(Shift.Night, TimeRules.ShiftOf(DateTime.Parse("2026-10-19 11:59:59"), S));
        Assert.Equal(Shift.Day, TimeRules.ShiftOf(DateTime.Parse("2026-10-19 21:00:00"), S));   // понедельник: обычный график
    }
}

public class HotkeyParserTests
{
    [Fact]
    public void Bare_keys_and_extra_named_keys_are_supported()
    {
        Assert.True(HotkeyParser.IsBare("Num7"));
        Assert.True(HotkeyParser.IsBare("F9"));
        Assert.False(HotkeyParser.IsBare("Ctrl+Num7"));
        Assert.Equal(0x67u, HotkeyParser.Parse("Num7").Vk);
        Assert.Equal(0x2Du, HotkeyParser.Parse("Insert").Vk);
        Assert.Equal(0x6Bu, HotkeyParser.Parse("Shift+NumAdd").Vk);
        Assert.Equal(0xDCu, HotkeyParser.Parse("\\").Vk);
        Assert.Equal(0xBCu, HotkeyParser.Parse("Alt+,").Vk);
        Assert.Throws<FormatException>(() => HotkeyParser.Parse("Ctrl+Банан"));
        Assert.Throws<FormatException>(() => HotkeyParser.Parse("Ctrl"));
    }

    [Fact]
    public void Ctrl_Num7_Maps_To_Windows_Codes()
    {
        var (mods, vk) = HotkeyParser.Parse("Ctrl+Num7");
        Assert.Equal(HotkeyParser.ModControl | HotkeyParser.ModNoRepeat, mods);
        Assert.Equal(0x67u, vk);
    }

    [Fact]
    public void Other_Keys_Parse()
    {
        Assert.Equal(0x7Bu, HotkeyParser.Parse("F12").Vk);
        Assert.Equal((uint)'Q', HotkeyParser.Parse("Ctrl+Shift+Q").Vk);
        Assert.Equal(HotkeyParser.ModControl | HotkeyParser.ModShift | HotkeyParser.ModNoRepeat, HotkeyParser.Parse("Ctrl+Shift+Q").Mods);
    }
}
