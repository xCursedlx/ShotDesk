using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class CameraCheckTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_cam_" + Guid.NewGuid().ToString("N"));
    public CameraCheckTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class Scripted : ICameraReader
    {
        readonly IReadOnlyList<CameraReading> _items; int _i;
        public int Calls => _i;
        public Scripted(IReadOnlyList<CameraReading> items) { _items = items; }
        public Task<CameraReading> ReadAsync(byte[] png, CancellationToken ct = default) =>
            Task.FromResult(_items[Math.Min(_i++, _items.Count - 1)]);
    }

    static async Task<(CameraCheckResult Res, int Pauses, int Grabs)> Run(string scenario)
    {
        int pauses = 0, grabs = 0;
        var r = await CameraCheckRunner.RunAsync(() => { grabs++; return Array.Empty<byte>(); }, new Scripted(CameraScenarios.Get(scenario)),
            d => { pauses++; return Task.CompletedTask; }, DateTime.Parse("2026-10-26 17:00:00"), "тест");
        return (r, pauses, grabs);
    }

    [Fact]
    public async Task Runner_on_needs_two_frames_with_one_pause()
    {
        var (r, pauses, grabs) = (await Run("on"));
        Assert.Equal(CameraVerdict.On, r.Verdict);
        Assert.Equal(1, pauses);
        Assert.Equal(2, grabs);
    }

    [Fact]
    public async Task Runner_off_is_confirmed_by_third_frame()
    {
        var (r, pauses, grabs) = (await Run("off"));
        Assert.Equal(CameraVerdict.Off, r.Verdict);
        Assert.Equal(2, pauses);
        Assert.Equal(3, grabs);
        Assert.Equal(3, r.Readings.Count);
    }

    [Fact]
    public async Task Runner_frozen_game_that_moves_on_third_frame_is_not_off()
        => Assert.Equal(CameraVerdict.On, (await Run("frozen-then-moves")).Res.Verdict);

    [Fact]
    public async Task Runner_noplate_unreadable_and_restart()
    {
        var np = (await Run("noplate"));
        Assert.Equal(CameraVerdict.NoPlate, np.Res.Verdict);
        Assert.Equal(0, np.Pauses);                       // одного кадра достаточно
        Assert.Equal(CameraVerdict.Unknown, (await Run("unreadable")).Res.Verdict);
        Assert.Equal(CameraVerdict.On, (await Run("restart")).Res.Verdict);   // счётчик уменьшился
    }

    [Fact]
    public void Every_named_scenario_has_data_and_unknown_name_fails()
    {
        foreach (var n in CameraScenarios.Names) Assert.True(CameraScenarios.Get(n).Count > 0);
        Assert.Throws<ArgumentException>(() => CameraScenarios.Get("нет такого"));
    }

    [Fact]
    public async Task Log_describes_and_limits_size()
    {
        var log = new CameraCheckLog();
        var res = (await Run("off")).Res;
        var text = CameraCheckLog.Describe(res);
        Assert.Contains("17:00:00", text);
        Assert.Contains("КАМЕРА ВЫКЛЮЧЕНА", text);
        Assert.Contains("00:00:00", CameraCheckLog.ReadingsText(new[] { new CameraReading(true, 0) }));
        int seen = 0; log.Added += _ => seen++;
        for (int i = 0; i < 80; i++) log.Add(res);
        Assert.Equal(60, log.Items.Count);
        Assert.Equal(80, seen);
    }

    [Fact]
    public void Counter_formatting()
    {
        Assert.Equal("01:13:32", CameraCheckLog.Counter(4412));
        Assert.Equal("00:00:00", CameraCheckLog.Counter(0));
    }

    [Fact]
    public async Task Diag_vm_shows_new_results_first_and_forwards_commands()
    {
        var log = new CameraCheckLog();
        var res = (await Run("on")).Res;
        int delay = -1; string? card = null;
        var vm = new CameraDiagVM(log, "статус", s => delay = s, k => card = k);
        Assert.True(vm.HasNoLines);
        log.Add(res);
        log.Add(res with { Verdict = CameraVerdict.Off });
        Assert.Equal(2, vm.Lines.Count);
        Assert.True(vm.Lines[0].IsOff);
        Assert.False(vm.HasNoLines);
        vm.CheckNowCommand.Execute(null);
        Assert.Equal(5, delay);
        vm.CheckInstantCommand.Execute(null);
        Assert.Equal(0, delay);
        vm.TestCardCommand.Execute(vm.TestCards.First(c => c.Key == "camera"));
        Assert.Equal("camera", card);
        vm.Detach();
        log.Add(res);
        Assert.Equal(2, vm.Lines.Count);                   // после закрытия окна не обновляется
        Assert.Equal(8, vm.TestCards.Count);
    }

    // ---- отмена дежурства/брифинга до начала ----

    ScheduleStore Store(Settings s) => new(Path.Combine(_dir, "sch.json"), s);

    [Fact]
    public void Ending_duty_before_start_removes_it()
    {
        var s = new Settings { RootFolder = _dir };
        var st = Store(s);
        var d = st.AddDuty(DateTime.Parse("2026-10-26 11:58:00"), DateTime.Parse("2026-10-26 12:58:00"));
        var r = st.End(d, DateTime.Parse("2026-10-26 11:50:00"));
        Assert.Equal(EndResult.Cancelled, r);
        Assert.Empty(st.Data.Duties);
        // и новое дежурство на 12:00 теперь не пересекается с призраком
        var vm = new NewDutyVM(s, st, new AppState(), () => DateTime.Parse("2026-10-26 11:51:00"));
        vm.StartText = "1200";
        Assert.False(vm.HasWarning);
    }

    [Fact]
    public void Ending_started_duty_keeps_it_as_finished()
    {
        var s = new Settings { RootFolder = _dir };
        var st = Store(s);
        var d = st.AddDuty(DateTime.Parse("2026-10-26 11:00:00"), DateTime.Parse("2026-10-26 12:00:00"));
        Assert.Equal(EndResult.Ended, st.End(d, DateTime.Parse("2026-10-26 11:30:00")));
        Assert.Single(st.Data.Duties);
        Assert.Equal(DateTime.Parse("2026-10-26 11:30:00"), st.Data.Duties[0].EffectiveEnd);
    }

    [Fact]
    public void Ending_briefing_before_start_removes_it()
    {
        var s = new Settings { RootFolder = _dir };
        var st = Store(s);
        var b = st.AddBriefing(DateTime.Parse("2026-10-26 17:00:00"), 60);
        Assert.Equal(EndResult.Cancelled, st.EndBriefing(b, DateTime.Parse("2026-10-26 16:00:00")));
        Assert.Empty(st.Data.Briefings);
    }

    [Fact]
    public void Leftover_duty_ended_before_its_start_is_cleaned_on_load()
    {
        var s = new Settings { RootFolder = _dir };
        var st = Store(s);
        var d = st.AddDuty(DateTime.Parse("2026-10-26 11:58:00"), DateTime.Parse("2026-10-26 12:58:00"));
        d.EndedAtMsk = DateTime.Parse("2026-10-26 11:50:00");   // так оставляла прежняя версия
        st.Save();
        var fresh = new ScheduleStore(Path.Combine(_dir, "sch.json"), s);
        Assert.Empty(fresh.Data.Duties);
    }

    [Fact]
    public void Duty_panel_cancel_before_start_asks_and_closes()
    {
        var s = new Settings { RootFolder = _dir };
        var st = Store(s);
        var now = DateTime.Parse("2026-10-26 11:50:00");
        var d = st.AddDuty(DateTime.Parse("2026-10-26 11:58:00"), DateTime.Parse("2026-10-26 12:58:00"));
        string? asked = null; bool answer = false; bool closed = false;
        var panel = new DutyPanelVM(s, st, d, now, t => { asked = t; return answer; });
        panel.CloseRequested += () => closed = true;
        Assert.Equal("Отменить дежурство", panel.EndButtonText);
        Assert.False(panel.PauseResumeCommand.CanExecute(null));      // до начала паузы нет
        panel.EndCommand.Execute(null);
        Assert.Contains("Убрать дежурство", asked);
        Assert.False(closed);
        Assert.Single(st.Data.Duties);                                 // ответили «нет»
        answer = true;
        panel.EndCommand.Execute(null);
        Assert.True(closed);
        Assert.Empty(st.Data.Duties);
    }

    [Fact]
    public void Briefing_dialog_quick_starts()
    {
        var s = new Settings { RootFolder = _dir };
        var st = Store(s);
        var now = DateTime.Parse("2026-10-26 16:47:20");
        st.AddBriefing(DateTime.Parse("2026-10-26 16:00:00"), 60);
        var vm = new NewBriefingVM(s, st, new AppState(), () => now);
        Assert.Equal(3, vm.QuickStarts.Count);                    // без «После прошлого»
        vm.SetStartCommand.Execute(vm.QuickStarts.First(c => c.Label.StartsWith("Ближайшие полчаса")));
        Assert.Equal("17:00", vm.TimeText);
        Assert.Equal("26.10.2026", vm.DateText);
        Briefing? created = null; vm.Closed += b => created = b;
        vm.CreateCommand.Execute(null);
        Assert.Equal(DateTime.Parse("2026-10-26 17:00:00"), created!.StartMsk);
    }

    [Fact]
    public void Next_half_hour_rounds_up_to_00_or_30()
    {
        Assert.Equal(DateTime.Parse("2026-10-26 17:00:00"), QuickTimes.NextHalfHour(DateTime.Parse("2026-10-26 16:47:20")));
        Assert.Equal(DateTime.Parse("2026-10-26 16:30:00"), QuickTimes.NextHalfHour(DateTime.Parse("2026-10-26 16:12:00")));
        Assert.Equal(DateTime.Parse("2026-10-26 17:00:00"), QuickTimes.NextHalfHour(DateTime.Parse("2026-10-26 16:30:00")));   // ровно :30 → следующее
        Assert.Equal(DateTime.Parse("2026-10-27 00:00:00"), QuickTimes.NextHalfHour(DateTime.Parse("2026-10-26 23:45:00")));
    }
    [Fact]
    public void Tracker_Judges_Counter_Against_Clock()
    {
        var t = new CameraTracker();
        var t0 = DateTime.Parse("2026-10-27 17:00:00");
        Assert.Equal(TrackVerdict.Unknown, t.Observe(t0, 1000).Verdict);                       // сверить не с чем
        Assert.Equal(TrackVerdict.On, t.Observe(t0.AddSeconds(100), 1099).Verdict);            // идёт, ошибка 1 с
        Assert.Equal(TrackVerdict.Unknown, t.Observe(t0.AddSeconds(103), 1099).Verdict);       // слишком рано судить: 3 с
        Assert.Equal(TrackVerdict.On, t.Observe(t0.AddSeconds(105), 1105).Verdict);            // рядом, но вырос: идёт
        Assert.Equal(TrackVerdict.Stalled, t.Observe(t0.AddSeconds(125), 1105).Verdict);       // 20 с и ни секунды
        var lag = t.Observe(t0.AddSeconds(325), 1205);                                          // 200 с, +100: потеряно 100 с
        Assert.Equal(TrackVerdict.Lagging, lag.Verdict);
        Assert.Equal(100, lag.LostSec);
        Assert.Equal(TrackVerdict.On, t.Observe(t0.AddSeconds(330), 7).Verdict);               // стало меньше: новая запись
        Assert.Equal(TrackVerdict.Unknown, t.Observe(t0.AddSeconds(300), 20).Verdict);         // часы ушли назад
        t.Reset();
        Assert.Equal(TrackVerdict.Unknown, t.Observe(t0.AddSeconds(400), 5000).Verdict);
    }

    [Fact]
    public void Tracker_Tolerates_Small_Drift_On_Long_Gaps()
    {
        var t = new CameraTracker();
        var t0 = DateTime.Parse("2026-10-27 17:00:00");
        t.Record(t0, 1000);
        Assert.Equal(TrackVerdict.On, t.Observe(t0.AddMinutes(30), 1000 + 1800 - 20).Verdict);   // 20 с из 30 минут: шум
        Assert.Equal(TrackVerdict.Lagging, t.Observe(t0.AddMinutes(60), 2780 + 1800 - 300).Verdict);
    }
}
