using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Дежурство: первые кадры — просто больница; конец дежурства не обрывает последний слот.</summary>
public class DutyHospitalShotTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_sd26_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly ScheduleStore _store;
    static readonly DateTime T0 = DateTime.Parse("2026-10-26 17:00:00");   // 17:00–18:00, шаг 10, допуск 4: слоты 17:10 … 18:00

    sealed class Fake : IRecognizer
    {
        public FrameAnalysis Frame = new(Array.Empty<string>(), true, false);
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default) => Task.FromResult(Frame);
    }

    public DutyHospitalShotTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
        _store = new ScheduleStore(Path.Combine(_dir, "schedule.json"), _s);
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    Duty NewDuty() => _store.AddDuty(T0, T0.AddHours(1));

    [Fact]
    public async Task First_hospital_shots_go_to_duty_folder_then_review()
    {
        var d = NewDuty();
        var fake = new Fake();   // больница: бодикамера есть, плашки действия и телефона нет
        var pipe = new ShotPipeline(_s, new AppState(), fake, _store);
        for (int i = 0; i < 3; i++)
        {
            var r = await pipe.ProcessAsync(new byte[] { (byte)i }, Place.City, T0.AddMinutes(1 + i));
            Assert.False(r.Plan.IsReview);
            Assert.Contains(d.Name, r.SavedPaths[0]);
        }
        var fourth = await pipe.ProcessAsync(new byte[] { 9 }, Place.City, T0.AddMinutes(5));
        Assert.True(fourth.Plan.IsReview);
    }

    [Fact]
    public async Task Hospital_shot_without_bodycam_or_outside_duty_still_goes_to_review()
    {
        NewDuty();
        var pipe = new ShotPipeline(_s, new AppState(), new Fake { Frame = new(Array.Empty<string>(), false, false) }, _store);
        Assert.True((await pipe.ProcessAsync(new byte[] { 1 }, Place.City, T0.AddMinutes(1))).Plan.IsReview);
        var outside = new ShotPipeline(_s, new AppState(), new Fake(), _store);
        Assert.True((await outside.ProcessAsync(new byte[] { 2 }, Place.City, T0.AddHours(3))).Plan.IsReview);
    }

    [Fact]
    public async Task Phone_shot_right_after_planned_end_is_still_accepted_until_last_window_closes()
    {
        var d = NewDuty();
        var phone = new Fake { Frame = new(Array.Empty<string>(), true, true) };
        var pipe = new ShotPipeline(_s, new AppState(), phone, _store);
        var late = await pipe.ProcessAsync(new byte[] { 1 }, Place.City, T0.AddHours(1).AddSeconds(20));   // 18:00:20
        Assert.False(late.Plan.IsReview);
        Assert.Contains(d.Name, late.SavedPaths[0]);
        var tooLate = await pipe.ProcessAsync(new byte[] { 2 }, Place.City, T0.AddHours(1).AddMinutes(5));  // окно закрылось
        Assert.True(tooLate.Plan.IsReview);
    }

    [Fact]
    public void Closing_window_only_for_planned_end()
    {
        var d = NewDuty();
        Assert.Same(d, _store.ActiveDuty(T0.AddHours(1).AddSeconds(1)));
        Assert.Same(d, _store.ActiveDuty(T0.AddHours(1).AddMinutes(4)));
        Assert.Null(_store.ActiveDuty(T0.AddHours(1).AddMinutes(4).AddSeconds(1)));
        var m = _store.AddDuty(T0.AddHours(5), T0.AddHours(6));
        m.EndedAtMsk = T0.AddHours(5).AddMinutes(30);        // завершено вручную: хвоста нет
        Assert.Null(_store.ActiveDuty(T0.AddHours(5).AddMinutes(31)));
    }

    [Fact]
    public void Last_slot_reminder_appears_at_the_planned_end_not_the_summary()
    {
        var d = NewDuty();
        var shots = new[] { 10, 20, 30, 40, 50 }.Select(m => T0.AddMinutes(m)).ToArray();
        var now = T0.AddHours(1).AddSeconds(5);   // ровно конец дежурства
        var active = _store.ActiveDuty(now);
        Assert.NotNull(active);
        var progress = DutyScheduler.Build(active!, now, shots);
        var rem = new DutyReminderEngine(_s).Update(now, active, progress);
        Assert.Contains(rem.Show, r => r.Kind == ReminderKind.Duty && r.Title.Contains("18:00"));
        Assert.DoesNotContain(new NoticeEngine(_s).Update(now, _store.Data, x => DutyScheduler.Build(x, now, shots)), r => r.Kind == ReminderKind.Summary);
    }

    [Fact]
    public void Summary_comes_when_last_slot_is_taken_or_its_window_closes()
    {
        var d = NewDuty();
        var five = new[] { 10, 20, 30, 40, 50 }.Select(m => T0.AddMinutes(m)).ToArray();
        var six = five.Append(T0.AddMinutes(60).AddSeconds(15)).ToArray();
        var after = T0.AddHours(1).AddSeconds(20);
        var withLast = new NoticeEngine(_s).Update(after, _store.Data, x => DutyScheduler.Build(x, after, six));
        Assert.Contains("6 из 6", Assert.Single(withLast.Where(r => r.Kind == ReminderKind.Summary)).Line1);
        var closed = T0.AddHours(1).AddMinutes(5);
        var without = new NoticeEngine(_s).Update(closed, _store.Data, x => DutyScheduler.Build(x, closed, five));
        Assert.Contains("5 из 6", Assert.Single(without.Where(r => r.Kind == ReminderKind.Summary)).Line1);
    }
}
