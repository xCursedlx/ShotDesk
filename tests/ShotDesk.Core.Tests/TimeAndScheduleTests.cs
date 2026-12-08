using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class TimeAndScheduleTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_ts_" + Guid.NewGuid().ToString("N"));
    public TimeAndScheduleTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static readonly DateTime T0 = DateTime.Parse("2026-10-14 13:00:00");

    // ---- часы ----

    [Fact]
    public async Task Clock_falls_back_to_next_host_when_first_is_unreachable()
    {
        var asked = new List<string>();
        var clock = new MskClock((host, ct) =>
        {
            asked.Add(host);
            if (host == "a") throw new HttpRequestException("нет сети");
            return Task.FromResult((DateTime.UtcNow.AddSeconds(30), TimeSpan.Zero));
        }, new[] { "a", "b", "c" });
        Assert.True(await clock.SyncAsync());
        Assert.Equal(new[] { "a", "b" }, asked.ToArray());
        Assert.True(clock.Synced);
        var expected = DateTime.UtcNow.AddHours(3).AddSeconds(30);
        Assert.True((clock.Now - expected).Duration() < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Clock_reports_when_system_time_is_far_off()
    {
        TimeSpan? seen = null;
        var clock = new MskClock((h, ct) => Task.FromResult((DateTime.UtcNow.AddMinutes(10), TimeSpan.Zero)), new[] { "a" });
        clock.DriftDetected += o => seen = o;
        Assert.True(await clock.SyncAsync());
        Assert.NotNull(seen);
        Assert.True(seen!.Value < TimeSpan.FromMinutes(-9));   // компьютер отстаёт
    }

    [Fact]
    public async Task Clock_retries_after_failures_then_settles_to_six_hours()
    {
        int calls = 0;
        var clock = new MskClock((h, ct) =>
        {
            if (++calls <= 2) throw new HttpRequestException("сеть ещё не поднялась");
            return Task.FromResult((DateTime.UtcNow, TimeSpan.Zero));
        }, new[] { "a" });
        var waits = new List<TimeSpan>();
        await clock.RunSyncLoopAsync(CancellationToken.None, t => { waits.Add(t); return Task.CompletedTask; }, maxRounds: 3);
        Assert.Equal(new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromHours(6) }, waits.ToArray());
        Assert.True(clock.Synced);
    }

    [Fact]
    public async Task Clock_without_network_keeps_system_time()
    {
        var clock = new MskClock((h, ct) => throw new HttpRequestException("нет"), new[] { "a", "b" });
        Assert.False(await clock.SyncAsync());
        Assert.False(clock.Synced);
        var expected = DateTime.UtcNow.AddHours(3);
        Assert.True((clock.Now - expected).Duration() < TimeSpan.FromSeconds(2));
    }

    // ---- расписание ----

    ScheduleStore Store() => new(Path.Combine(_dir, "schedule.json"), new Settings { RootFolder = Path.Combine(_dir, "root") });

    [Fact]
    public void Pause_on_stale_duty_object_is_not_lost_after_external_change()
    {
        var path = Path.Combine(_dir, "schedule.json");
        var store = Store();
        var duty = store.AddDuty(T0, T0.AddHours(1));
        // файл изменила другая программа (например, консольная команда): хранилище перечитает его и заменит объекты
        var other = Store();
        other.AddBriefing(T0.AddHours(5), 30);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        store.Pause(duty, T0.AddMinutes(20));
        var check = Store();
        Assert.Single(check.Data.Duties[0].Pauses);
        Assert.Single(check.Data.Briefings);   // чужая запись тоже сохранилась
    }

    [Fact]
    public void Editing_finished_duty_without_time_change_keeps_it_finished_but_new_time_reopens_it()
    {
        var store = Store();
        var d = store.AddDuty(T0, T0.AddHours(1));
        store.End(d, T0.AddMinutes(30));
        Assert.NotNull(store.Data.Duties[0].EndedAtMsk);
        store.UpdateDuty(d, T0, T0.AddHours(1), 10, 3, false);   // только допуск и звук
        Assert.NotNull(store.Data.Duties[0].EndedAtMsk);
        Assert.Equal(3, store.Data.Duties[0].ToleranceMin);
        store.UpdateDuty(d, T0, T0.AddHours(2), 10, 3, false);   // изменено время
        Assert.Null(store.Data.Duties[0].EndedAtMsk);
    }

    [Fact]
    public void Old_finished_entries_are_purged_but_recent_and_active_stay()
    {
        var store = Store();
        var now = DateTime.Parse("2026-10-29 12:00:00");
        store.AddDuty(now.AddDays(-90), now.AddDays(-90).AddHours(1));   // старое
        store.AddBriefing(now.AddDays(-80), 30);                          // старый
        store.AddDuty(now.AddDays(-10), now.AddDays(-10).AddHours(1));   // недавнее
        store.AddDuty(now.AddMinutes(-10), now.AddMinutes(50));          // идёт сейчас
        store.AddBriefing(now.AddDays(1), 30);                            // будущий
        Assert.Equal(2, store.PurgeOld(now, 60));
        Assert.Equal(2, store.Data.Duties.Count);
        Assert.Single(store.Data.Briefings);
        Assert.Equal(0, store.PurgeOld(now, 60));
    }

    [Fact]
    public void Duty_shot_list_sees_new_files_without_waiting()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root") };
        var store = new ScheduleStore(Path.Combine(_dir, "schedule.json"), s);
        var d = store.AddDuty(T0, T0.AddHours(1));
        var folder = Path.Combine(s.RootFolder, d.Week, s.DutyFolder, d.Name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "2026-10-14_13-10-00_Дежурство_Город.png"), "x");
        Assert.Single(DutyScheduler.ShotTimes(s.RootFolder, s, d));
        File.WriteAllText(Path.Combine(folder, "2026-10-14_13-20-00_Дежурство_Город.png"), "x");
        Assert.Equal(2, DutyScheduler.ShotTimes(s.RootFolder, s, d).Count);
    }

    // ---- границы настроек ----

    [Fact]
    public void Invalid_shift_hours_and_limits_are_corrected_on_load()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{\"DayShiftStartHour\":20,\"NightShiftStartHour\":10,\"SaturdayNightStartHour\":3,\"ReminderRepeatMinutes\":0,\"ScheduleKeepDays\":1,\"PointsVersion\":2}");
        var s = Settings.LoadOrCreate(path);
        Assert.True(s.NightShiftStartHour > s.DayShiftStartHour);
        Assert.True(s.SaturdayNightStartHour > s.DayShiftStartHour);
        Assert.Equal(1, s.ReminderRepeatMinutes);
        Assert.Equal(60, s.ScheduleKeepDays);
    }
}
