using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class HadEventMovesAndPointsTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sd86_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public HadEventMovesAndPointsTests()
    {
        Directory.CreateDirectory(_root);
        _s = new Settings { RootFolder = _root };
    }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void PlanToPath_moves_into_any_folder_inside_root_only()
    {
        var mover = new MoveService(_s, Path.Combine(_root, "j.json"));
        var src = Path.Combine(_root, "a.png"); File.WriteAllText(src, "x");
        var dir = Path.Combine(_root, "Неделя", "Папка"); Directory.CreateDirectory(dir);
        var plan = mover.PlanToPath(src, dir);
        Assert.True(plan.CanMove);
        Assert.Equal(Path.Combine(dir, "a.png"), plan.DestPath);
        Assert.False(mover.PlanToPath(src, Path.GetTempPath()).CanMove);          // вне корня
        Assert.False(mover.PlanToPath(src, _root).CanMove);                       // уже лежит здесь
    }

    [Fact]
    public void Removing_a_briefing_deletes_its_folder_when_wired()
    {
        var st = new ScheduleStore(Path.Combine(_root, "sch.json"), _s);
        var b = st.AddBriefing(new DateTime(2026, 11, 10, 17, 30, 0), 60);
        var dir = Path.Combine(_root, b.Week, _s.BriefingFolder, b.Name);
        Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "x.png"), "x");
        var deleted = new List<string>();
        var vm = new ScheduleVM(_s, st, new AppState(), () => new DateTime(2026, 11, 10, 18, 0, 0), _ => true, null, null,
            p => { deleted.Add(p); Directory.Delete(p, true); });
        vm.Briefings.Single().DeleteCommand.Execute(null);
        Assert.Equal(new[] { dir }, deleted);
        Assert.Empty(st.Data.Briefings);
    }

    [Fact]
    public void Had_targets_list_events_and_people_and_plan_moves_there()
    {
        _s.Department = Department.HAD;
        var st = new ScheduleStore(Path.Combine(_root, "sch.json"), _s);
        var now = new DateTime(2026, 11, 10, 20, 0, 0);
        var radio = st.StartHad(HadKind.Radio, now);
        st.AddHadPerson(radio, "Аня", now);
        var mover = new MoveService(_s, Path.Combine(_root, "j.json"), st);
        var targets = mover.HadTargets();
        Assert.Single(targets);
        Assert.Contains("Аня", targets[0].Label);
        var src = Path.Combine(_root, "a.png"); File.WriteAllText(src, "x");
        var plan = mover.PlanToHad(src, targets[0].Label);
        Assert.True(plan.CanMove);
        Assert.Equal(Path.Combine(targets[0].Dir, "a.png"), plan.DestPath);
        Assert.False(mover.PlanToHad(src, "нет такого").CanMove);
    }

    [Fact]
    public void Had_events_and_briefings_add_their_points_to_the_day_bars()
    {
        _s.Department = Department.HAD;
        var st = new ScheduleStore(Path.Combine(_root, "sch.json"), _s);
        var tue = new DateTime(2026, 11, 10, 20, 0, 0);
        var ab = st.StartHad(HadKind.Absence, tue);
        st.AddBriefing(new DateTime(2026, 11, 9, 17, 30, 0), 60, null, BriefingRole.Organizer);
        var profile = PointTable.HadDefaults().First();
        var r = WeekReportBuilder.Build(_s, profile, ab.Week, st.Data, new AppState(), new DateTime(2026, 11, 10, 23, 0, 0));
        Assert.Equal(80, r.DayPoints[0]);    // понедельник: брифинг организатора
        Assert.True(r.DayPoints[1] > 0);     // вторник: проверка на прогулы
        Assert.Equal(80, r.DayItems[0].Sum(x => x.Points));
        Assert.Contains(r.DayItems[1], x => x.Points == 50);
    }

    [Fact]
    public void Removed_radio_event_is_recovered_from_its_folder()
    {
        _s.Department = Department.HAD;
        var st = new ScheduleStore(Path.Combine(_root, "sch.json"), _s);
        var now = new DateTime(2026, 11, 10, 20, 0, 0);
        var e = st.StartHad(HadKind.Radio, now);
        st.AddHadPerson(e, "Аня Орлова", now);
        var dir = Path.Combine(HadFinish.EventDir(_s, e), HadNaming.PersonDir(e, e.People[0]));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "2026-11-10_20-01-00_Рация_Ответ.png"), "x");
        st.RemoveHad(e);
        Assert.Empty(st.Data.HadEvents);
        Assert.Equal(1, st.RecoverHadFromFolders());
        var back = st.Data.HadEvents.Single();
        Assert.Equal(e.Name, back.Name);
        Assert.Equal("Аня Орлова", back.People.Single().Name);
        Assert.Equal(1, HadRules.Units(back));
        Assert.Equal(0, st.RecoverHadFromFolders());   // повторный запуск ничего не дублирует
    }

    [Fact]
    public void Shots_dated_outside_the_week_go_to_outside_items_not_to_days()
    {
        var st = new ScheduleStore(Path.Combine(_root, "sch.json"), _s);
        var week = "09.11_15.11";
        var dir = Path.Combine(_root, week, "Ранг_07", "Таблетки", "Город"); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "2026-10-14_17-04-00_Таблетка_Город.png"), "x");
        File.WriteAllText(Path.Combine(dir, "2026-11-10_17-04-00_Таблетка_Город.png"), "x");
        _s.Rank = 7;
        var r = WeekReportBuilder.Build(_s, PointTable.Active(_s) ?? new PointProfile(), week, st.Data, new AppState(), new DateTime(2026, 11, 10, 23, 0, 0));
        Assert.Equal(r.DayPoints.Sum(), r.DayItems.Sum(l => l.Sum(x => x.Points)));
        Assert.Equal(r.Lines.Sum(l => l.Sum), r.DayItems.Sum(l => l.Sum(x => x.Points)) + r.OutsideItems.Sum(x => x.Points));
    }

    [Fact]
    public void Sunday_evening_shots_in_a_week_switched_early_count_on_monday()
    {
        var st = new ScheduleStore(Path.Combine(_root, "sch.json"), _s);
        var week = "09.11_15.11";
        var dir = Path.Combine(_root, week, "Ранг_07", "Таблетки", "Город"); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "2026-11-08_21-10-00_Таблетка_Город.png"), "x");
        _s.Rank = 7;
        var r = WeekReportBuilder.Build(_s, PointTable.Active(_s) ?? new PointProfile(), week, st.Data, new AppState(), new DateTime(2026, 11, 10, 23, 0, 0));
        Assert.Empty(r.OutsideItems);
        Assert.Equal(r.Lines.Sum(l => l.Sum), r.DayPoints[0]);
    }

    [Fact]
    public void Several_had_events_run_together_and_frames_follow_the_focused_one()
    {
        var st = new ScheduleStore(Path.Combine(_root, "sch.json"), _s);
        var t0 = new DateTime(2026, 11, 10, 20, 0, 0);
        var radio = st.StartHad(HadKind.Radio, t0);
        var items = st.StartHad(HadKind.Items, t0.AddMinutes(5));
        Assert.Equal(2, st.RunningHad(t0.AddMinutes(6)).Count);
        Assert.Equal(HadKind.Items, st.ActiveHad(t0.AddMinutes(6))!.Kind);            // начатое позже — в работе
        st.FocusHad(radio, t0.AddMinutes(10));
        Assert.Equal(HadKind.Radio, st.ActiveHad(t0.AddMinutes(11))!.Kind);
        Assert.Equal(HadKind.Items, st.ActiveHad(t0.AddMinutes(8))!.Kind);            // кадр до переключения остался за прежним событием
        Assert.Throws<InvalidOperationException>(() => st.StartHad(HadKind.Radio, t0.AddMinutes(12)));
        Assert.True(radio.EffectiveEnd > t0.AddHours(48));                             // рацию можно вести несколько дней
    }

    [Fact]
    public void Idle_had_event_stops_claiming_frames_until_touched()
    {
        var st = new ScheduleStore(Path.Combine(_root, "sch.json"), _s);
        var t0 = new DateTime(2026, 11, 10, 20, 0, 0);
        var radio = st.StartHad(HadKind.Radio, t0);
        st.AddHadPerson(radio, "Аня", t0);
        Assert.NotNull(st.ClaimingHad(t0.AddMinutes(20)));
        Assert.Null(st.ClaimingHad(t0.AddMinutes(45)));              // простой: кадры идут по обычным правилам
        st.TouchHad(radio, t0.AddMinutes(46));
        Assert.NotNull(st.ClaimingHad(t0.AddMinutes(60)));
    }

    [Fact]
    public void Paused_had_event_does_not_claim_frames_but_keeps_its_timers()
    {
        var st = new ScheduleStore(Path.Combine(_root, "sch.json"), _s);
        var t0 = new DateTime(2026, 11, 10, 20, 0, 0);
        var radio = st.StartHad(HadKind.Radio, t0);
        var p = st.AddHadPerson(radio, "Аня", t0);
        st.CompleteRadioCircle(radio, t0.AddMinutes(4));
        st.SetHadPaused(radio, true, t0.AddMinutes(5));
        Assert.Null(st.ClaimingHad(t0.AddMinutes(6)));
        Assert.Equal(t0.AddMinutes(9), HadRules.RadioNextCallAt(radio));       // таймер до следующего идёт
        st.SetHadPaused(radio, false, t0.AddMinutes(7));
        Assert.NotNull(st.ClaimingHad(t0.AddMinutes(8)));
    }
}
