using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class PointsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_pt_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    const string Week = "12.10_18.10";
    public PointsTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    void Put(params string[] parts)
    {
        var p = Path.Combine(new[] { _s.RootFolder, Week }.Concat(parts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[] { 1 });
    }

    static readonly DateTime Now = DateTime.Parse("2026-10-18 23:00:00");

    WeekReport Build(PointProfile? profile = null, ScheduleData? sch = null, AppState? st = null) =>
        WeekReportBuilder.Build(_s, profile ?? PointTable.Active(_s)!, Week, sch ?? new ScheduleData(), st ?? new AppState(), Now);

    [Fact]
    public void Default_profiles_match_the_points_sheet()
    {
        var m = _s.PointProfiles.First(p => p.Name == PointTable.Medium);
        Assert.Equal(1, m.ValueOf(PointKeys.Action(ActionKind.Pill, Place.City, null)));
        Assert.Equal(3, m.ValueOf(PointKeys.Action(ActionKind.Pill, Place.Paleto, null)));
        Assert.Equal(6, m.ValueOf(PointKeys.Action(ActionKind.Vaccine, Place.SandyShores, null)));
        Assert.Equal(12, m.ValueOf(PointKeys.Action(ActionKind.Pmp, Place.Paleto, Shift.Night)));
        Assert.Equal(11, m.ValueOf(PointKeys.Action(ActionKind.Cert, Place.SandyShores, Shift.Night)));
        foreach (var pl in Enum.GetValues<Place>())
            foreach (var sh in new[] { Shift.Day, Shift.Night })
                Assert.Equal(40, m.ValueOf(PointKeys.Duty(pl, sh)));   // дежурство у среднего состава не зависит от места и смены
        Assert.Equal(0, m.ValueOf(PointKeys.Briefing));                 // в новых таблицах брифинг баллов не даёт
        Assert.Contains(m.Counters, c => c.Id == "psych" && c.Points == 10);
        var senior = _s.PointProfiles.First(p => p.Name == PointTable.Senior);
        Assert.Equal(50, senior.ValueOf(PointKeys.Duty(Place.City, Shift.Day)));
        Assert.Equal(50, senior.ValueOf(PointKeys.Duty(Place.Paleto, Shift.Night)));
        Assert.Contains(senior.Counters, c => c.Title.Contains("кадрового аудита") && c.Points == 10);
        Assert.Contains(senior.Counters, c => c.Title.Contains("повышение") && c.Points == 15);
        Assert.Contains(senior.Counters, c => c.Title.Contains("еженедельного") && c.Points == 20);
        Assert.Contains(senior.Counters, c => c.Title.Contains("о дежурстве") && c.Points == 15);
        Assert.Contains(senior.Counters, c => c.Id == "psych" && c.Points == 10);
        Assert.Equal(9, senior.Counters.Count);
    }

    [Fact]
    public void Screenshots_are_counted_by_action_place_and_shift()
    {
        Put("Ранг_07", "Таблетки", "Город", "2026-10-14_17-04-00_Таблетка_Город.png");
        Put("Ранг_07", "Таблетки", "Город", "2026-10-14_17-05-00_Таблетка_Город.png");
        Put("Ранг_07", "Таблетки", "Палето-Бэй", "2026-10-14_17-06-00_Таблетка_Палето-Бэй.png");
        Put("Ранг_07", "ПМП", "Ночь", "Загород", "2026-10-14_23-30-00_ПМП_Сэнди-Шорс.png");
        Put("Ранг_08", "Справки", "День", "Город", "2026-10-14_14-00-00_Справка_Город.png");
        Put("Ранг_07", "Вакцины", "Город", "2026-10-14_17-07-00_Вакцина_Город.png");
        var r = Build();
        // 2×1 + 1×3 + 12 + 4 + 3
        Assert.Equal(2 + 3 + 12 + 4 + 3, r.Total);
        Assert.Contains(r.Lines, l => l.Title == "ПМП · Ночь · Сэнди-Шорс" && l.Sum == 12);
        Assert.Contains(r.Lines, l => l.Title == "Справка · День · Город" && l.Sum == 4);
    }

    [Fact]
    public void Copies_in_duty_and_briefing_folders_and_review_are_not_counted()
    {
        Put("Ранг_07", "Таблетки", "Город", "2026-10-14_17-04-00_Таблетка_Город.png");
        Put("Дежурства", "Д1", "2026-10-14_17-04-00_Таблетка_Город.png");
        Put("Брифинги", "Б1", "2026-10-14_17-04-00_Таблетка_Город.png");
        Put("На проверку", "2026-10-14_17-09-00_Проверка_Город.png");
        var r = Build();
        Assert.Equal(1, r.Total);
        Assert.Equal(1, r.ReviewCount);
        Assert.Contains("Не учтено", r.ToText());
    }

    [Fact]
    public void Duty_hours_use_place_shift_and_skip_pauses()
    {
        var d1 = new Duty { Week = Week, Name = "a", StartMsk = DateTime.Parse("2026-10-14 13:00:00"), EndMsk = DateTime.Parse("2026-10-14 14:00:00"), Place = Place.Paleto };
        var d2 = new Duty { Week = Week, Name = "b", StartMsk = DateTime.Parse("2026-10-14 22:30:00"), EndMsk = DateTime.Parse("2026-10-14 23:30:00"), Place = Place.City,
            Pauses = { new PauseSpan { From = DateTime.Parse("2026-10-14 23:00:00"), To = DateTime.Parse("2026-10-14 23:30:00") } } };
        var other = new Duty { Week = "05.10_11.10", Name = "c", StartMsk = DateTime.Parse("2026-10-07 13:00:00"), EndMsk = DateTime.Parse("2026-10-07 14:00:00") };
        var sch = new ScheduleData { Duties = { d1, d2, other } };
        var r = Build(sch: sch);
        Assert.Contains(r.Lines, l => l.Title.Contains("День · Палето-Бэй") && l.Sum == 40 && l.CountText == "1 ч");
        Assert.Contains(r.Lines, l => l.Title.Contains("Ночь · Город") && l.Sum == 40 && l.CountText == "1 ч");   // дежурство = 1 час, пауза не влияет
        Assert.Equal(80, r.Total);
    }

    [Fact]
    public void Briefings_counters_and_manual_sum_are_added()
    {
        var senior = _s.PointProfiles.First(p => p.Name == PointTable.Senior);
        var sch = new ScheduleData { Briefings = { new Briefing { Week = Week, Name = "x", StartMsk = DateTime.Parse("2026-10-15 20:00:00"), EndMsk = DateTime.Parse("2026-10-15 21:00:00") } } };
        var st = new AppState();
        st.SetManual(Week, "promo", 2);
        st.SetManual(Week, PointKeys.Manual, 30);
        var r = Build(senior, sch, st);
        Assert.Equal(20 + 2 * 15 + 30, r.Total);   // брифинг старшего состава — 20
        var text = r.ToText();
        Assert.Contains("Старший состав", text);
        Assert.Contains("ИТОГО: 80 баллов", text);
        Assert.Contains("Проверка одного отчёта на повышение: 2 × 15 = 30", text);
    }

    [Fact]
    public void Briefing_is_counted_when_profile_gives_points_for_it()
    {
        var custom = PointTable.Defaults().First(p => p.Name == PointTable.Senior);
        custom.Values[PointKeys.Briefing] = 15;
        var sch = new ScheduleData { Briefings = { new Briefing { Week = Week, Name = "x", StartMsk = DateTime.Parse("2026-10-15 20:00:00"), EndMsk = DateTime.Parse("2026-10-15 21:00:00") } } };
        Assert.Equal(15, Build(custom, sch).Total);
    }

    [Fact]
    public void Old_default_points_are_replaced_on_load_but_customised_ones_are_kept()
    {
        var dir = Path.Combine(Path.GetTempPath(), "shotdesk_pm_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // файл прежней версии: прежние стандартные профили, граница дня 12:00, без PointsVersion
            var old = new Settings { PointProfiles = PointTable.DefaultsV1(), DayShiftStartHour = 12 };
            var json = System.Text.Json.JsonSerializer.Serialize(old, JsonDefaults.Options).Replace("\"PointsVersion\": 2,", "");
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, json);
            var s = Settings.LoadOrCreate(path);
            Assert.Equal(8, s.DayShiftStartHour);
            Assert.Equal(40, s.PointProfiles.First(p => p.Name == PointTable.Medium).ValueOf(PointKeys.Duty(Place.City, Shift.Day)));
            Assert.Equal(20, s.PointProfiles.First(p => p.Name == PointTable.Senior).ValueOf(PointKeys.Briefing));
            Assert.Contains("PointsVersion", File.ReadAllText(path));   // сохранено, повторно не мигрирует
            Assert.False(Settings.LoadOrCreate(path).JustMigrated);   // второй запуск уже не переносит

            // изменённый профиль не затирается
            var custom = new Settings { PointProfiles = PointTable.DefaultsV1(), DayShiftStartHour = 10 };
            custom.PointProfiles[0].Values[PointKeys.Duty(Place.City, Shift.Day)] = 99;
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(custom, JsonDefaults.Options).Replace("\"PointsVersion\": 2,", ""));
            var kept = Settings.LoadOrCreate(path);
            Assert.Equal(99, kept.PointProfiles[0].ValueOf(PointKeys.Duty(Place.City, Shift.Day)));
            Assert.Equal(10, kept.DayShiftStartHour);   // своя граница дня остаётся
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Future_duty_and_empty_week_give_zero_and_plural_works()
    {
        var future = new Duty { Week = Week, Name = "f", StartMsk = Now.AddHours(2), EndMsk = Now.AddHours(3) };
        Assert.Equal(0, Build(sch: new ScheduleData { Duties = { future } }).Total);
        var st = new AppState(); st.SetManual(Week, PointKeys.Manual, 1);
        Assert.Contains("ИТОГО: 1 балл", Build(st: st).ToText());
        st.SetManual(Week, PointKeys.Manual, 2);
        Assert.Contains("ИТОГО: 2 балла", Build(st: st).ToText());
        st.SetManual(Week, PointKeys.Manual, 5);
        Assert.Contains("ИТОГО: 5 баллов", Build(st: st).ToText());
    }

    [Fact]
    public void Table_rows_follow_custom_actions()
    {
        _s.Actions.Add(new ActionDef { Id = "Quiz", Folder = "Допросы", Label = "Допрос", SplitByShift = false });
        var rows = PointTable.Rows(_s);
        Assert.Contains(rows, r => r.Key == "act:Quiz:Paleto" && r.Title == "Допрос · Палето-Бэй");
        Assert.Contains(rows, r => r.Key == "duty:SandyShores:Night");
        Assert.Contains(rows, r => r.Key == "briefing");
    }

    [Fact]
    public void Settings_with_points_and_duty_place_survive_save()
    {
        var path = Path.Combine(_dir, "s.json");
        _s.PointProfiles[0].Values[PointKeys.Briefing] = 77;
        _s.ActivePointProfile = PointTable.Senior;
        _s.Save(path);
        var back = Settings.Load(path);
        Assert.Equal(77, back.PointProfiles[0].ValueOf(PointKeys.Briefing));
        Assert.Equal(PointTable.Senior, back.ActivePointProfile);
        Assert.Equal(2, back.PointProfiles.Count);
    }

    [Fact]
    public void Old_settings_get_certificate_action_and_plates_once()
    {
        var path = Path.Combine(_dir, "old.json");
        File.WriteAllText(path, "{ \"Actions\": [ { \"Id\": \"Pill\", \"Folder\": \"Таблетки\", \"Label\": \"Таблетка\", \"SplitByShift\": false, \"SplitByPlace\": true, \"PlaceFolders\": {} } ], \"PlateRules\": [ { \"Text\": \"Вы вылечили\", \"Action\": \"Pill\" } ] }");
        var s = Settings.Load(path);
        Assert.Contains(s.Actions, a => a.Id == "Cert" && a.SplitByShift);
        Assert.Equal(3, s.PlateRules.Count);
        s.Save(path);
        var again = Settings.Load(path);                       // повторная загрузка ничего не добавляет
        Assert.Equal(2, again.Actions.Count);
        Assert.Equal(3, again.PlateRules.Count);
    }

    [Fact]
    public void Certificate_plates_are_recognized_with_ocr_noise()
    {
        var c = new PlateClassifier(_s);
        Assert.Equal(ActionKind.Cert, c.Classify("Вы выдали #100007 мед. справку о физ. здоровье. Заработано $1250"));
        Assert.Equal(ActionKind.Cert, c.Classify("Вы выдали #100007 мед. справку о псих. здоровье. Заработано $2500"));
        Assert.Equal(ActionKind.Cert, c.Classify("Вы выдали #100007 мед. cправку о псих здоровье"));
    }

    [Fact]
    public void Duty_place_is_stored_and_changed()
    {
        var store = new ScheduleStore(Path.Combine(_dir, "schedule.json"), _s);
        var d = store.AddDuty(DateTime.Parse("2026-10-14 13:00:00"), DateTime.Parse("2026-10-14 14:00:00"), place: Place.SandyShores);
        Assert.Equal(Place.SandyShores, d.Place);
        var again = new ScheduleStore(Path.Combine(_dir, "schedule.json"), _s);
        Assert.Equal(Place.SandyShores, again.Data.Duties[0].Place);
        again.UpdateDuty(again.Data.Duties[0], DateTime.Parse("2026-10-14 13:00:00"), DateTime.Parse("2026-10-14 14:00:00"), 10, 4, true, null, Place.Paleto);
        Assert.Equal(Place.Paleto, again.Data.Duties[0].Place);
    }

    [Fact]
    public void Points_are_split_by_day_of_week()
    {
        Put("Ранг_07", "Таблетки", "Город", "2026-10-14_17-04-00_Таблетка_Город.png");
        Put("Ранг_07", "Таблетки", "Город", "2026-10-14_17-05-00_Таблетка_Город.png");
        Put("Ранг_07", "Вакцины", "Город", "2026-10-16_17-07-00_Вакцина_Город.png");
        var r = Build();
        Assert.Equal(new DateTime(2026, 10, 12), r.Monday);
        Assert.Equal(2, r.DayPoints[2]);   // среда
        Assert.Equal(3, r.DayPoints[4]);   // пятница
        Assert.Equal(5, r.DayPoints.Sum());
    }

    [Fact]
    public void Week_monday_is_parsed_from_folder_name()
    {
        Assert.Equal(new DateTime(2026, 10, 12), WeekReportBuilder.MondayOfWeek("12.10_18.10", new DateTime(2026, 10, 18)));
        Assert.Equal(new DateTime(2025, 12, 29), WeekReportBuilder.MondayOfWeek("29.12_04.01", new DateTime(2026, 1, 2)));
        Assert.Null(WeekReportBuilder.MondayOfWeek("мусор", DateTime.Now));
    }

    [Fact]
    public void Goal_shows_remaining_and_reached_states()
    {
        var (f, text, reached) = PointsGoal.Describe(380, 500);
        Assert.Equal(0.76, f, 3); Assert.False(reached); Assert.Equal("Цель 500 · осталось 120", text);
        var done = PointsGoal.Describe(537, 500);
        Assert.True(done.Reached); Assert.Equal(1, done.Fraction); Assert.Equal("Цель 500 выполнена · +37", done.Text);
        Assert.Equal("", PointsGoal.Describe(100, 0).Text);
        Assert.Equal(500, new Settings().WeeklyPointsGoal);
    }
}
