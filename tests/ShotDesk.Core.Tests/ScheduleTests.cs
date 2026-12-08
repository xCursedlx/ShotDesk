using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class ScheduleTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_sch_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public ScheduleTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root, Rank = 7 }; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    static DateTime T(string s) => DateTime.Parse("2026-10-10 " + s);
    ScheduleStore Store() => new(Path.Combine(_root, "schedule.json"), _s);

    [Fact] // пример из ТЗ: начало 17:23, слоты 33, 43, 53, 03; скриншоты 34, 43, 55, 02 засчитываются
    public void Spec_Example_Four_Slots_Accepted()
    {
        var duty = new Duty { StartMsk = T("17:23"), EndMsk = T("18:23") };
        var p = DutyScheduler.Build(duty, T("18:30"), new[] { T("17:34"), T("17:43"), T("17:55"), T("18:02") });
        Assert.Equal(6, p.Total);
        Assert.Equal(4, p.Accepted);
        Assert.Equal(new[] { "17:33", "17:43", "17:53", "18:03", "18:13", "18:23" },
            p.Slots.Select(x => x.Time.ToString("HH:mm")).ToArray());
        Assert.Equal(SlotState.Missed, p.Slots[4].State);
    }

    [Fact] // макет: дежурство 16:50–18:50 даёт 12 слотов
    public void Two_Hour_Duty_Has_Twelve_Slots()
    {
        var p = DutyScheduler.Build(new Duty { StartMsk = T("16:50"), EndMsk = T("18:50") }, T("16:50"), Array.Empty<DateTime>());
        Assert.Equal(12, p.Total);
        Assert.Equal(T("17:00"), p.Slots[0].Time);
        Assert.Equal(T("18:50"), p.Slots[^1].Time);
        Assert.Equal(T("17:00"), p.Next!.Time);
    }

    [Fact]
    public void One_Shot_Closes_One_Slot_Only()
    {
        var duty = new Duty { StartMsk = T("17:00"), EndMsk = T("17:30") };
        var p = DutyScheduler.Build(duty, T("17:40"), new[] { T("17:11"), T("17:12") });
        Assert.Equal(1, p.Accepted);
    }

    [Fact]
    public void Shot_Outside_Tolerance_Is_Not_Counted()
    {
        var duty = new Duty { StartMsk = T("17:00"), EndMsk = T("17:20") };
        var p = DutyScheduler.Build(duty, T("17:40"), new[] { T("17:15") });   // слоты 17:10 и 17:20, до обоих ровно 5 минут, допуск ±4
        Assert.Equal(0, p.Accepted);
    }

    [Fact]
    public void Pause_Recomputes_Grid_From_Resume_And_Greys_Paused_Slots()
    {
        var duty = new Duty { StartMsk = T("17:00"), EndMsk = T("18:00") };
        duty.Pauses.Add(new PauseSpan { From = T("17:25"), To = T("17:45") });
        var p = DutyScheduler.Build(duty, T("17:00"), Array.Empty<DateTime>());
        // 6 слотов по плану: 2 до паузы, остаток 4 строится от возобновления (17:45)
        Assert.Equal(new[] { "17:10", "17:20", "17:30", "17:40", "17:55", "18:05", "18:15", "18:25" },
            p.Slots.Select(x => x.Time.ToString("HH:mm")).ToArray());
        Assert.Equal(SlotState.Paused, p.Slots[2].State);
        Assert.Equal(SlotState.Paused, p.Slots[3].State);
        Assert.Equal(6, p.Total);                                   // серые слоты не считаются, всего слотов по плану 6
        Assert.Equal(T("18:25"), duty.EffectiveEnd);               // конец сдвинулся на паузу
    }

    [Fact]
    public void Shots_During_Pause_Do_Not_Count()
    {
        var duty = new Duty { StartMsk = T("17:00"), EndMsk = T("18:00") };
        duty.Pauses.Add(new PauseSpan { From = T("17:25"), To = T("17:45") });
        var p = DutyScheduler.Build(duty, T("18:10"), new[] { T("17:31"), T("17:55") });
        Assert.Equal(1, p.Accepted);                                // только 17:55
    }

    [Fact]
    public void Open_Pause_Runs_Until_End_And_Retroactive_Pause_Works()
    {
        var duty = new Duty { StartMsk = T("17:00"), EndMsk = T("17:50") };
        duty.Pauses.Add(new PauseSpan { From = T("17:30") });       // не закрыта
        var p = DutyScheduler.Build(duty, T("17:45"), Array.Empty<DateTime>());
        Assert.Equal(2, p.Total);                                   // 17:10, 17:20 до паузы; остальные пересчитаются после возобновления
        Assert.Equal(3, p.Slots.Count(x => x.State == SlotState.Paused));   // 17:30, 17:40, 17:50 серые до планового конца
        Assert.True(duty.IsActiveAt(T("18:30")));                   // идущая пауза не завершает дежурство
    }

    [Fact]
    public void Store_Creates_Names_Weeks_And_Finds_Active_Items()
    {
        var st = Store();
        var d = st.AddDuty(T("16:50"), T("18:50"));
        Assert.Equal("Дежурство_10.10_16-50", d.Name);
        Assert.Equal("05.10_11.10", d.Week);
        var d2 = st.AddDuty(T("16:50"), T("17:50"));
        Assert.Equal("Дежурство_10.10_16-50_2", d2.Name);

        var b = st.AddBriefing(DateTime.Parse("2026-10-17 17:30"), 60);
        Assert.Equal("Брифинг_17.10_17-30", b.Name);
        Assert.Equal("12.10_18.10", b.Week);

        Assert.Equal(d2.Name, st.ActiveDuty(T("17:00"))!.Name);     // позднее начало важнее
        Assert.Null(st.ActiveDuty(T("19:30")));
        Assert.Single(st.ActiveBriefings(DateTime.Parse("2026-10-17 18:00")));
        Assert.Empty(st.ActiveBriefings(DateTime.Parse("2026-10-17 18:31")));
    }

    [Fact]
    public void Store_Persists_And_Pause_Resume_End_Work()
    {
        var st = Store();
        var d = st.AddDuty(T("16:50"), T("18:50"));
        st.Pause(d, T("17:25"));
        Assert.True(d.IsPausedAt(T("17:30")));
        st.Resume(d, T("17:45"));
        Assert.False(d.IsPausedAt(T("17:50")));
        st.End(d, T("18:00"));

        var again = Store();
        var d3 = again.Data.Duties.Single();
        Assert.Equal(T("18:00"), d3.EffectiveEnd);
        Assert.Single(d3.Pauses);
        Assert.Null(again.ActiveDuty(T("18:10")));
    }

    [Fact]
    public void Planner_Copies_Action_Shots_To_Briefing_And_Duty()
    {
        var planner = new PlacementPlanner(_s);
        var frame = new FrameAnalysis(new[] { "Вы вылечили #1" }, true, true);
        var r = planner.Plan(new PlacementRequest(frame, Place.City, DateTime.Parse("2026-10-17 17:45"), 7,
            new FolderRef("12.10_18.10", "Дежурство_17.10_17-00"), null,
            new[] { new FolderRef("12.10_18.10", "Брифинг_17.10_17-30") }));
        Assert.Equal(3, r.Directories.Count);
        Assert.EndsWith(Path.Combine("Дежурства", "Дежурство_17.10_17-00"), r.Directories[1]);
        Assert.EndsWith(Path.Combine("Брифинги", "Брифинг_17.10_17-30"), r.Directories[2]);
    }

    [Fact]
    public void Planner_Does_Not_Copy_Duty_Only_Shot_To_Briefing()
    {
        var planner = new PlacementPlanner(_s);
        var r = planner.Plan(new PlacementRequest(new FrameAnalysis(Array.Empty<string>(), true, true), Place.City,
            DateTime.Parse("2026-10-17 17:45"), 7, new FolderRef("12.10_18.10", "Дежурство_17.10_17-00"), null,
            new[] { new FolderRef("12.10_18.10", "Брифинг_17.10_17-30") }));
        Assert.Single(r.Directories);
    }

    sealed class Fake : IRecognizer
    {
        public FrameAnalysis Frame = new(new[] { "Вы вылечили #1" }, true, false);
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default) => Task.FromResult(Frame);
    }

    [Fact]
    public async Task Pipeline_Copies_Into_Active_Briefing_Only_Inside_Its_Window()
    {
        var st = Store();
        st.AddBriefing(DateTime.Parse("2026-10-17 17:30"), 60);
        var pipe = new ShotPipeline(_s, new AppState(), new Fake(), st);

        var inside = await pipe.ProcessAsync(new byte[] { 1 }, Place.City, DateTime.Parse("2026-10-17 18:00:00"));
        Assert.Equal(2, inside.SavedPaths.Count);
        Assert.Contains(Path.Combine("Брифинги", "Брифинг_17.10_17-30"), inside.SavedPaths[1]);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(inside.SavedPaths[1]));          // физическая копия

        var outside = await pipe.ProcessAsync(new byte[] { 2 }, Place.City, DateTime.Parse("2026-10-17 18:40:00"));
        Assert.Single(outside.SavedPaths);
    }

    [Fact]
    public void Manual_Move_Of_Reviewed_Shot_Copies_Into_Briefing_And_Undo_Removes_Copy()
    {
        var st = Store();
        st.AddBriefing(DateTime.Parse("2026-10-17 17:30"), 60);
        var mover = new MoveService(_s, Path.Combine(_root, "journal.json"), st);
        var review = Path.Combine(_root, "12.10_18.10", "На проверку", "2026-10-17_18-00-00_Проверка_Город.png");
        Directory.CreateDirectory(Path.GetDirectoryName(review)!);
        File.WriteAllBytes(review, new byte[] { 7 });

        var draft = mover.Suggest(review).Draft with { Action = ActionKind.Pill };
        var dest = mover.Execute(mover.Plan(review, draft));
        var copy = Path.Combine(_root, "12.10_18.10", "Брифинги", "Брифинг_17.10_17-30", Path.GetFileName(dest));
        Assert.True(File.Exists(dest));
        Assert.True(File.Exists(copy));                                   // раньше копии в брифинге не было
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(copy));

        mover.UndoLast();
        Assert.False(File.Exists(copy));                                  // отмена убирает и копию
        Assert.True(File.Exists(review));

        // вне окна брифинга копии нет; перенос в свою папку копий не делает
        var late = Path.Combine(_root, "12.10_18.10", "На проверку", "2026-10-17_19-00-00_Проверка_Город.png");
        File.WriteAllBytes(late, new byte[] { 8 });
        var d2 = mover.Execute(mover.Plan(late, mover.Suggest(late).Draft with { Action = ActionKind.Pill }));
        Assert.False(File.Exists(Path.Combine(_root, "12.10_18.10", "Брифинги", "Брифинг_17.10_17-30", Path.GetFileName(d2))));
    }

    [Fact]
    public async Task Phone_Shot_During_Duty_Lands_In_Duty_Folder_And_Counts_As_Slot()
    {
        var st = Store();
        var d = st.AddDuty(T("16:50"), T("18:50"));
        var fake = new Fake { Frame = new FrameAnalysis(Array.Empty<string>(), true, true) };
        var pipe = new ShotPipeline(_s, new AppState(), fake, st);
        var r = await pipe.ProcessAsync(new byte[] { 3 }, Place.City, T("17:01:00"));
        Assert.False(r.Plan.IsReview);
        Assert.Contains(Path.Combine("Дежурства", d.Name), r.SavedPaths[0]);

        var times = DutyScheduler.ShotTimes(_root, _s, d);
        Assert.Single(times);
        var p = DutyScheduler.Build(d, T("17:05"), times);
        Assert.Equal(1, p.Accepted);                                // слот 17:00 закрыт
    }

    [Fact]
    public async Task Phone_Shot_Without_Duty_Goes_To_Review()
    {
        var fake = new Fake { Frame = new FrameAnalysis(Array.Empty<string>(), true, true) };
        var pipe = new ShotPipeline(_s, new AppState(), fake, Store());
        var r = await pipe.ProcessAsync(new byte[] { 3 }, Place.City, T("17:01:00"));
        Assert.True(r.Plan.IsReview);
    }

    [Fact]
    public void Pause_Shifts_The_End_And_Keeps_The_Remaining_Slots()
    {
        // Старт 17:33, 6 слотов по 10 минут. Один снят, пауза с 17:45 до 17:55: остаётся 5 слотов от 17:55, конец 18:45.
        var duty = new Duty { StartMsk = T("17:33"), EndMsk = T("18:33") };
        duty.Pauses.Add(new PauseSpan { From = T("17:45"), To = T("17:55") });
        var p = DutyScheduler.Build(duty, T("17:56"), new[] { T("17:43") });
        Assert.Equal(6, p.Total);
        Assert.Equal(1, p.Accepted);
        Assert.Equal(T("18:45"), duty.EffectiveEnd);
        var active = p.Slots.Where(x => x.State != SlotState.Paused).Select(x => x.Time.ToString("HH:mm")).ToArray();
        Assert.Equal(new[] { "17:43", "18:05", "18:15", "18:25", "18:35", "18:45" }, active);
    }

    [Fact]
    public void Hour_Duty_Has_Six_Slots_Even_When_Start_Has_Seconds()
    {
        var start = T("17:33").AddSeconds(41);
        var duty = new Duty { StartMsk = start, EndMsk = T("18:33") };
        Assert.Equal(6, DutyScheduler.Build(duty, T("17:00"), Array.Empty<DateTime>()).Total);
    }

    [Fact]
    public void Review_Shot_Can_Be_Moved_Into_Chosen_Briefing_And_Undone()
    {
        var st = Store();
        var b = st.AddBriefing(DateTime.Parse("2026-10-17 17:30"), 60);
        var mover = new MoveService(_s, Path.Combine(_root, "journal.json"), st);
        var review = Path.Combine(_root, "12.10_18.10", "На проверку", "2026-10-17_18-00-00_Проверка_Город.png");
        Directory.CreateDirectory(Path.GetDirectoryName(review)!);
        File.WriteAllBytes(review, new byte[] { 5 });

        Assert.Equal(b.Name, Assert.Single(mover.Briefings()).Name);
        var plan = mover.PlanToBriefing(review, b.Name);
        Assert.True(plan.CanMove);
        var dest = mover.Execute(plan);
        Assert.Equal(Path.Combine(_root, "12.10_18.10", "Брифинги", b.Name, "2026-10-17_18-00-00_Брифинг_Город.png"), dest);   // «Проверка» в имени меняется на «Брифинг»
        Assert.True(File.Exists(dest));
        Assert.False(File.Exists(review));

        Assert.False(mover.PlanToBriefing(review, "нет такого").CanMove);
        Assert.False(mover.PlanToBriefing(dest, b.Name).CanMove);          // уже лежит в этом брифинге
        mover.UndoLast();
        Assert.True(File.Exists(review));
        Assert.False(File.Exists(dest));
    }

    ShotDesk.ViewModels.ReviewVM ReviewWith(ScheduleStore st, string rvJson = "rv.json") =>
        new(_s, new MoveService(_s, Path.Combine(_root, "journal.json"), st), new NullTrash(), new ReviewLog(Path.Combine(_root, rvJson)));

    string ReviewShot(string time)
    {
        var f = Path.Combine(_root, "12.10_18.10", "На проверку", $"2026-10-17_{time}_Проверка_Город.png");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, new byte[] { 5 });
        return f;
    }

    [Fact]
    public void Review_Window_Moves_Shot_To_Briefing_Active_At_Shot_Time_Without_Asking()
    {
        var st = Store();
        var b = st.AddBriefing(DateTime.Parse("2026-10-17 17:30"), 60);
        var review = ReviewShot("18-00-00");
        var vm = ReviewWith(st);
        vm.PickBriefing = _ => throw new InvalidOperationException("выбирать не нужно: брифинг один");
        vm.Confirm = _ => throw new InvalidOperationException("предупреждать не о чем");
        vm.ToBriefingCommand.Execute(null);
        Assert.False(File.Exists(review));
        Assert.True(File.Exists(Path.Combine(_root, "12.10_18.10", "Брифинги", b.Name, Path.GetFileName(review).Replace("_Проверка_", "_Брифинг_"))));
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public void Shot_Outside_Any_Briefing_Warns_And_Is_Not_Moved_Unless_User_Agrees()
    {
        var st = Store();
        var b = st.AddBriefing(DateTime.Parse("2026-10-17 17:30"), 60);
        var review = ReviewShot("19-00-00");                       // брифинг закончился в 18:30
        var vm = ReviewWith(st);
        string? warning = null;
        vm.Confirm = text => { warning = text; return false; };
        vm.ToBriefingCommand.Execute(null);
        Assert.Contains("брифинга не было", warning);
        Assert.True(File.Exists(review));                          // отказались: кадр остался
        Assert.Contains("вне брифинга", vm.Status);

        vm.Confirm = _ => true;
        IReadOnlyList<string>? offered = null;
        vm.PickBriefing = names => { offered = names; return names[0]; };
        vm.ToBriefingCommand.Execute(null);                        // согласились: выбор вручную из всех брифингов
        Assert.Equal(new[] { b.Name }, offered);
        Assert.False(File.Exists(review));
        Assert.True(File.Exists(Path.Combine(_root, "12.10_18.10", "Брифинги", b.Name, Path.GetFileName(review).Replace("_Проверка_", "_Брифинг_"))));
    }

    [Fact]
    public void Overlapping_Briefings_Ask_Which_One()
    {
        var st = Store();
        st.AddBriefing(DateTime.Parse("2026-10-17 17:30"), 60);
        st.AddBriefing(DateTime.Parse("2026-10-17 17:50"), 60);
        var review = ReviewShot("18-00-00");
        var vm = ReviewWith(st);
        IReadOnlyList<string>? offered = null;
        vm.PickBriefing = names => { offered = names; return names[^1]; };
        vm.ToBriefingCommand.Execute(null);
        Assert.Equal(2, offered!.Count);
        Assert.False(File.Exists(review));
    }

    sealed class NullTrash : ITrash { public void Delete(string path) => File.Delete(path); }
}
