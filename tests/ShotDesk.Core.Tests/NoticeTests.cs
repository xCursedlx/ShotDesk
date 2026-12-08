using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class NoticeTests
{
    static readonly DateTime T0 = DateTime.Parse("2026-10-26 17:00:00");

    static Duty MakeDuty(DateTime start, int minutes = 60) =>
        new() { Name = "Дежурство_26.10_17-00", StartMsk = start, EndMsk = start.AddMinutes(minutes), IntervalMin = 10, ToleranceMin = 4 };

    static DutyProgress Progress(Duty d, DateTime now, params DateTime[] shots) => DutyScheduler.Build(d, now, shots);

    static ScheduleData Data(Duty? d = null, Briefing? b = null)
    {
        var data = new ScheduleData();
        if (d != null) data.Duties.Add(d);
        if (b != null) data.Briefings.Add(b);
        return data;
    }

    [Fact]
    public void Soon_notice_fires_once_before_duty_start()
    {
        var s = new Settings();
        var e = new NoticeEngine(s);
        var d = MakeDuty(T0);
        var data = Data(d);
        Assert.Empty(e.Update(T0.AddMinutes(-10), data, x => Progress(x, T0.AddMinutes(-10))));
        var shown = e.Update(T0.AddMinutes(-4.5), data, x => Progress(x, T0.AddMinutes(-4.5)));
        var r = Assert.Single(shown);
        Assert.Equal(ReminderKind.Soon, r.Kind);
        Assert.Contains("17:00", r.Title);
        Assert.Contains("5 мин", r.Line1);
        Assert.Empty(e.Update(T0.AddMinutes(-3), data, x => Progress(x, T0.AddMinutes(-3))));   // второй раз не показывается
    }

    [Fact]
    public void Soon_notice_for_briefing_and_toggle_off()
    {
        var b = new Briefing { Name = "Брифинг_26.10_17-00", StartMsk = T0, EndMsk = T0.AddMinutes(30) };
        var on = new NoticeEngine(new Settings { SoonMinutes = 10 });
        var r = Assert.Single(on.Update(T0.AddMinutes(-9), Data(null, b), x => Progress(x, T0)));
        Assert.Contains("Брифинг", r.Title);
        var off = new NoticeEngine(new Settings { SoonMinutes = 5 });
        Assert.Empty(off.Update(T0.AddMinutes(-9), Data(null, b), x => Progress(x, T0)));   // раньше окна предупреждения
    }

    [Fact]
    public void Missed_slot_notice_when_window_just_closed()
    {
        var s = new Settings();
        var e = new NoticeEngine(s);
        var d = MakeDuty(T0);
        var data = Data(d);
        // первый слот 17:10, окно до 17:14; скриншотов нет
        Assert.Empty(e.Update(T0.AddMinutes(13), data, x => Progress(x, T0.AddMinutes(13))));
        var now = T0.AddMinutes(15);
        var shown = e.Update(now, data, x => Progress(x, now));
        var r = Assert.Single(shown);
        Assert.Equal(ReminderKind.Missed, r.Kind);
        Assert.Contains("17:10", r.Title);
        Assert.Empty(e.Update(now.AddSeconds(5), data, x => Progress(x, now.AddSeconds(5))));
    }

    [Fact]
    public void Old_missed_slots_are_silent_after_app_start()
    {
        var e = new NoticeEngine(new Settings());
        var d = MakeDuty(T0);
        var now = T0.AddMinutes(40);   // программу открыли посреди дежурства
        Assert.Empty(e.Update(now, Data(d), x => Progress(x, now)));
    }

    [Fact]
    public void Accepted_slot_gives_no_missed_notice()
    {
        var e = new NoticeEngine(new Settings());
        var d = MakeDuty(T0);
        var now = T0.AddMinutes(15);
        Assert.Empty(e.Update(now, Data(d), x => Progress(x, now, T0.AddMinutes(10))));
    }

    [Fact]
    public void Summary_after_duty_end_once()
    {
        var e = new NoticeEngine(new Settings());
        var d = MakeDuty(T0);
        var shots = new[] { T0.AddMinutes(10), T0.AddMinutes(21), T0.AddMinutes(30) };
        var inside = T0.AddMinutes(30);
        Assert.Empty(e.Update(inside, Data(d), x => Progress(x, inside, shots)));
        var justAfter = T0.AddMinutes(61);   // окно последнего слота (17:60) ещё открыто: итог рано
        Assert.DoesNotContain(e.Update(justAfter, Data(d), x => Progress(x, justAfter, shots)), x => x.Kind == ReminderKind.Summary);
        var after = T0.AddMinutes(65);
        var r = Assert.Single(e.Update(after, Data(d), x => Progress(x, after, shots)).Where(x => x.Kind == ReminderKind.Summary));
        Assert.Contains("из 6", r.Line1);
        Assert.Contains("Пропущено", r.Line2);
        Assert.Empty(e.Update(after.AddSeconds(5), Data(d), x => Progress(x, after, shots)));
    }

    [Fact]
    public void Summary_not_repeated_for_long_finished_duty()
    {
        var e = new NoticeEngine(new Settings());
        var d = MakeDuty(T0);
        var late = T0.AddHours(5);
        Assert.Empty(e.Update(late, Data(d), x => Progress(x, late)));
    }

    [Fact]
    public void Summary_when_duty_ended_manually_counts_early_end()
    {
        var e = new NoticeEngine(new Settings());
        var d = MakeDuty(T0);
        d.EndedAtMsk = T0.AddMinutes(25);
        var now = T0.AddMinutes(26);
        var shown = e.Update(now, Data(d), x => Progress(x, now, T0.AddMinutes(10), T0.AddMinutes(20)));
        Assert.Contains(shown, r => r.Kind == ReminderKind.Summary);
    }

    [Fact]
    public void Camera_back_on_only_after_off()
    {
        var s = new Settings();
        Assert.NotNull(CameraTransition.OnVerdict(CameraVerdict.Off, CameraVerdict.On, s));
        Assert.Null(CameraTransition.OnVerdict(CameraVerdict.On, CameraVerdict.On, s));
        Assert.Null(CameraTransition.OnVerdict(null, CameraVerdict.On, s));
        Assert.Null(CameraTransition.OnVerdict(CameraVerdict.NoPlate, CameraVerdict.On, s));
    }

    [Fact]
    public void Saved_card_shows_path_and_extra_copies()
    {
        var r = Reminders.Saved("ПМП · Ночь · Город", @"19.10_25.10\Ранг_09\ПМП\Ночь\Город", "a.png", 1);
        Assert.Equal("ПМП · Ночь · Город сохранено", r.Title);
        Assert.Contains("Ранг_09", r.Line1);
        Assert.Contains("копий: 1", r.Line2);
        Assert.Equal(ReminderKind.Saved, r.Kind);
    }

    [Fact]
    public void Sound_events_map_every_reminder_kind_and_defaults_cover_all_events()
    {
        foreach (ReminderKind k in Enum.GetValues(typeof(ReminderKind))) _ = SoundEvents.For(k);
        var d = SoundEvents.Defaults();
        foreach (SoundEvent ev in Enum.GetValues(typeof(SoundEvent))) Assert.True(d.ContainsKey(ev));
        // у слота дежурства и камеры звуки разные
        Assert.NotEqual(d[SoundEvent.Duty], d[SoundEvent.Camera]);
    }

    [Fact]
    public void Settings_missing_sound_entries_fall_back_to_defaults()
    {
        var s = new Settings { Sounds = new() { [SoundEvent.Duty] = SoundId.Glass } };
        Assert.Equal(SoundId.Glass, s.SoundFor(SoundEvent.Duty));
        Assert.Equal(SoundId.Pulse, s.SoundFor(SoundEvent.Camera));
    }

    [Fact]
    public void Cards_default_on_and_can_be_turned_off_per_event()
    {
        var s = new Settings();
        foreach (SoundEvent e in Enum.GetValues(typeof(SoundEvent))) Assert.True(s.CardFor(e));
        s.Cards[SoundEvent.Duty] = false;
        Assert.False(s.CardFor(SoundEvent.Duty));
        Assert.True(s.CardFor(SoundEvent.Camera));
        s.Cards = new() { [SoundEvent.Soon] = false };      // неполный список из старого файла
        Assert.True(s.CardFor(SoundEvent.Saved));
        Assert.False(s.CardFor(SoundEvent.Soon));
    }

    [Fact]
    public void Briefing_soon_has_own_event_and_inherits_old_soon_settings()
    {
        Assert.Equal(SoundEvent.BriefingSoon, SoundEvents.For(ReminderKind.BriefingSoon));
        var s = new Settings();
        Assert.Equal(SoundId.Harp, s.SoundFor(SoundEvent.BriefingSoon));
        // старый файл настроек: ключа брифинга нет, значит берётся то, что стояло для «скоро начнётся»
        s.Sounds = new() { [SoundEvent.Soon] = SoundId.Sonar };
        s.Cards = new() { [SoundEvent.Soon] = false };
        Assert.Equal(SoundId.Sonar, s.SoundFor(SoundEvent.BriefingSoon));
        Assert.False(s.CardFor(SoundEvent.BriefingSoon));
        // явный выбор для брифинга сильнее
        s.Sounds[SoundEvent.BriefingSoon] = null; s.Cards[SoundEvent.BriefingSoon] = true;
        Assert.Null(s.SoundFor(SoundEvent.BriefingSoon));
        Assert.True(s.CardFor(SoundEvent.BriefingSoon));
        Assert.False(new Settings().MuteSoundInGame);
    }
}
