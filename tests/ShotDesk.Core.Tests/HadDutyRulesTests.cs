using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class HadDutyRulesTests
{
    static readonly DateTime T0 = new(2026, 11, 16, 20, 0, 0);

    [Fact]
    public void Middle_had_duty_has_five_slots_first_at_start_then_every_15_minutes()
    {
        var d = new Duty { StartMsk = T0, EndMsk = T0.AddMinutes(60), IntervalMin = 15, ToleranceMin = 5, FirstAtStart = true };
        var p = DutyScheduler.Build(d, T0, Array.Empty<DateTime>());
        Assert.Equal(5, p.Total);
        Assert.Equal(new[] { 0, 15, 30, 45, 60 }, p.Slots.Select(s => (int)(s.Time - T0).TotalMinutes).ToArray());
    }

    [Fact]
    public void Duty_without_first_at_start_keeps_old_grid()
    {
        var d = new Duty { StartMsk = T0, EndMsk = T0.AddMinutes(60), IntervalMin = 15, ToleranceMin = 5 };
        Assert.Equal(4, DutyScheduler.Build(d, T0, Array.Empty<DateTime>()).Total);
    }

    [Fact]
    public void Senior_had_rule_is_10_minutes_seven_slots_per_hour_and_shot_at_start_is_accepted()
    {
        var rule = DepartmentProfiles.DutyFor(Department.HAD, 10, 10)!;
        Assert.Equal(10, rule.IntervalMin);
        var d = new Duty { StartMsk = T0, EndMsk = T0.AddMinutes(60), IntervalMin = rule.IntervalMin, ToleranceMin = rule.ToleranceMin, FirstAtStart = rule.FirstAtStart };
        var p = DutyScheduler.Build(d, T0.AddMinutes(1), new[] { T0.AddMinutes(1) });
        Assert.Equal(SlotState.Accepted, p.Slots[0].State);
        Assert.Equal(7, p.Total);
        Assert.Equal(T0.AddMinutes(10), p.Slots[1].Time);
    }

    [Fact]
    public void Saved_had_duty_defaults_follow_rank_rule_once()
    {
        var s = new Settings { Department = Department.HAD, Rank = 10, DefaultDutyIntervalMin = 15, DefaultDutyToleranceMin = 5 };
        s.EnsureLimits();
        Assert.Equal(10, s.DefaultDutyIntervalMin);
        s.DefaultDutyIntervalMin = 12;      // позже выбрано вручную: второй раз не трогаем
        s.EnsureLimits();
        Assert.Equal(12, s.DefaultDutyIntervalMin);
    }

    [Fact]
    public void Had_step_keys_are_configurable_validated_and_saved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd117_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { Department = Department.HAD, RootFolder = dir };
            var vm = new SettingsVM(s, Path.Combine(dir, "settings.json"), null);
            Assert.True(vm.IsHad);
            vm.HadStepPrevKey = "F5"; vm.HadStepNextKey = "F5";
            Assert.Contains("разные", vm.Validate());
            vm.HadStepNextKey = vm.HotkeyCity;
            Assert.Contains("совпадает", vm.Validate());
            vm.HadStepNextKey = "F6";
            Assert.Equal("", vm.Validate());
            Assert.True(vm.TrySave());
            Assert.Equal("F5", s.HadStepPrevKey);
            Assert.Equal("F6", s.HadStepNextKey);
            vm.SetStepKey(1, "");                       // очистка отключает клавишу
            Assert.True(vm.TrySave());
            Assert.Equal("", s.HadStepNextKey);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

public class HadCardSecondsTests
{
    [Fact]
    public void Info_cards_are_their_own_kind_and_card_seconds_default_to_automatic()
    {
        Assert.Equal(ReminderKind.Info, Reminders.Info("a").Kind);
        Assert.Equal(SoundEvent.Info, SoundEvents.For(ReminderKind.Info));
        var s = new Settings();
        Assert.Null(s.CardSecondsFor(SoundEvent.Info));
        Assert.True(s.CardFor(SoundEvent.Info));
        Assert.Null(s.SoundFor(SoundEvent.Info));
        s.CardSeconds[SoundEvent.Info] = 0;
        Assert.Equal(0, s.CardSecondsFor(SoundEvent.Info));
    }

    [Fact]
    public void Card_seconds_are_validated_and_saved_per_event()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd117c_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { RootFolder = dir };
            var vm = new SettingsVM(s, Path.Combine(dir, "settings.json"), null);
            var info = vm.SoundRows.First(r => r.Event == SoundEvent.Info);
            var camera = vm.SoundRows.First(r => r.Event == SoundEvent.Camera);
            info.Seconds = "abc";
            Assert.Contains("Время показа", vm.Validate());
            info.Seconds = "9999";
            Assert.Contains("Время показа", vm.Validate());
            info.Seconds = "12"; camera.Seconds = "0";
            Assert.Equal("", vm.Validate());
            Assert.True(vm.TrySave());
            Assert.Equal(12, s.CardSecondsFor(SoundEvent.Info));
            Assert.Equal(0, s.CardSecondsFor(SoundEvent.Camera));
            Assert.Null(s.CardSecondsFor(SoundEvent.Saved));
            var again = new SettingsVM(s, Path.Combine(dir, "settings.json"), null);
            Assert.Equal("12", again.SoundRows.First(r => r.Event == SoundEvent.Info).Seconds);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

public class HadNoticeSoundTests
{
    [Fact]
    public void Every_sound_builds_and_has_title_and_duration()
    {
        foreach (var id in Enum.GetValues<SoundId>())
        {
            Assert.False(string.IsNullOrWhiteSpace(SoundCatalog.Title(id)));
            Assert.True(SoundSynth.Seconds(id) > 0.1);
            Assert.True(SoundSynth.Build(id, 50).Length > 1000);
        }
        Assert.Equal(19, Enum.GetValues<SoundId>().Length);
        Assert.Equal(7, (int)SoundId.Horn);                   // старые числа в settings.json остаются прежними
    }

    [Fact]
    public void Had_notice_kinds_map_to_their_own_events_and_are_silent_by_default()
    {
        var s = new Settings();
        foreach (var k in new[] { ReminderKind.HadStep, ReminderKind.HadCooldown, ReminderKind.HadPause, ReminderKind.HadRepeat, ReminderKind.HadBriefing, ReminderKind.HadAbsence })
        {
            var r = Reminders.Had(k, "t");
            Assert.Equal(k, r.Kind);
            var ev = SoundEvents.For(k);
            Assert.NotEqual(SoundEvent.Review, ev);
            Assert.Null(s.SoundFor(ev));
            Assert.True(s.CardFor(ev));
            Assert.NotNull(r.Ttl);
        }
        Assert.Equal(25, s.HadBriefingLeadMin);
    }

    [Fact]
    public void Answer_step_stops_repeat_call_and_close_calls_count_as_repeat_after_a_minute()
    {
        var e = new HadEvent { Kind = HadKind.Radio };
        var p = new HadPerson { Name = "A", LastCallMsk = new DateTime(2026, 11, 18, 20, 0, 0) };
        e.People.Add(p);
        e.ActiveIndex = 0; e.Step = 1;
        Assert.False(HadRules.AnswerInProgress(e, p));
        e.Step = HadSteps.AnswerStep;
        Assert.True(HadRules.AnswerInProgress(e, p));
        e.ActiveIndex = 1;                                    // активен другой сотрудник: у этого шаг не считается
        Assert.False(HadRules.AnswerInProgress(e, p));
        Assert.Equal(TimeSpan.FromSeconds(90), HadRules.RadioSameCallWindow);
    }
}
