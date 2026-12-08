using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class SettingsWizardTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_set_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly string _path;

    public SettingsWizardTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "settings.json");
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 5 };
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class FakeAuto : IAutoStart
    {
        public bool IsEnabled { get; private set; }
        public void Set(bool enabled) => IsEnabled = enabled;
    }

    sealed class FakeProbe : IEnvironmentProbe
    {
        public bool Ocr = true, Game = true;
        public bool OcrAvailable() => Ocr;
        public bool GameRunning(string processName) => Game;
        public string ScreenInfo() => "2560x1600";
    }

    [Fact]
    public void Settings_old_json_without_new_fields_gets_defaults()
    {
        File.WriteAllText(_path, "{ \"Rank\": 9 }");
        var s = Settings.Load(_path);
        Assert.Equal(9, s.Rank);
        Assert.Equal(CloseBehavior.Ask, s.CloseBehavior);
        Assert.True(s.SoundEnabled);
        Assert.False(s.FirstRunCompleted);
        Assert.Equal(10, s.DefaultDutyIntervalMin);
    }

    [Fact]
    public void Settings_clone_is_independent_and_copyfrom_keeps_reference()
    {
        var c = _s.Clone();
        c.Rank = 11; c.PlateRules.Clear();
        Assert.Equal(5, _s.Rank);
        Assert.Equal(5, _s.PlateRules.Count);
        _s.CopyFrom(c);
        Assert.Equal(11, _s.Rank);
        Assert.Empty(_s.PlateRules);
    }

    [Fact]
    public void Settings_vm_starts_from_current_values()
    {
        var vm = new SettingsVM(_s, _path, new FakeAuto());
        Assert.Equal(5, vm.Rank);
        Assert.Equal("Ctrl+Num7", vm.HotkeyCity);
        Assert.Equal(5, vm.Rules.Count);
        Assert.Equal("", vm.Validate());
    }

    [Fact]
    public void Settings_save_applies_to_live_object_and_file()
    {
        var auto = new FakeAuto();
        var vm = new SettingsVM(_s, _path, auto);
        SettingsSaveResult? res = null;
        vm.Saved += r => res = r;
        vm.Rank = 9; vm.CloseBehavior = CloseBehavior.Exit; vm.AutoStartEnabled = true; vm.HotkeyCity = "Ctrl+Num1";
        vm.CameraCheckMinutes = 3;
        Assert.True(vm.TrySave());
        Assert.Equal(9, _s.Rank);
        Assert.Equal(CloseBehavior.Exit, _s.CloseBehavior);
        Assert.Equal(3, _s.CameraCheckMinutes);
        Assert.Equal("Ctrl+Num1", _s.Hotkeys[Place.City]);
        Assert.True(auto.IsEnabled);
        Assert.True(res!.HotkeysChanged);
        Assert.False(res.RestartRequired);
        Assert.Equal(9, Settings.Load(_path).Rank);
    }

    [Fact]
    public void Settings_save_reports_root_change()
    {
        var vm = new SettingsVM(_s, _path, null);
        SettingsSaveResult? res = null;
        vm.Saved += r => res = r;
        vm.RootFolder = Path.Combine(_dir, "other");
        Assert.True(vm.TrySave());
        Assert.True(res!.RestartRequired);
        Assert.False(res.HotkeysChanged);
    }

    [Fact]
    public void Settings_invalid_input_is_rejected_and_live_settings_untouched()
    {
        var vm = new SettingsVM(_s, _path, null);
        vm.HotkeySandy = "Ctrl+Бред";
        Assert.False(vm.TrySave());
        Assert.True(vm.HasError);
        Assert.Contains("Сэнди-Шорс", vm.Error);
        Assert.Equal("Ctrl+Num8", _s.Hotkeys[Place.SandyShores]);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void Settings_duplicate_hotkeys_rejected()
    {
        var vm = new SettingsVM(_s, _path, null);
        vm.HotkeySandy = "ctrl + num7";
        Assert.Contains("разные", vm.Validate());
    }

    [Fact]
    public void Settings_numeric_limits()
    {
        var vm = new SettingsVM(_s, _path, null);
        vm.CameraCheckMinutes = 0;
        Assert.Contains("бодикамеры", vm.Validate());
        vm.CameraCheckMinutes = 5;
        vm.DefaultDutyToleranceMin = 10; vm.DefaultDutyIntervalMin = 10;
        Assert.Contains("Допуск", vm.Validate());
        vm.DefaultDutyToleranceMin = 4;
        vm.Rank = 15;
        Assert.Contains("Ранг", vm.Validate());
    }

    [Fact]
    public void Settings_rules_add_remove_and_empty_rejected()
    {
        var vm = new SettingsVM(_s, _path, null);
        vm.AddRuleCommand.Execute(null);
        Assert.Contains("пустая", vm.Validate());
        vm.RemoveRuleCommand.Execute(vm.Rules[^1]);
        Assert.Equal("", vm.Validate());
        vm.AddIgnoredCommand.Execute(null);
        vm.Ignored[^1].Text = "тестовая плашка";
        vm.AddIgnoredCommand.Execute(null);   // пустая строка игнорируется при сохранении
        Assert.True(vm.TrySave());
        Assert.Contains("тестовая плашка", _s.IgnoredPlates);
        Assert.DoesNotContain("", _s.IgnoredPlates);
    }

    [Fact]
    public void Settings_export_import_roundtrip()
    {
        var vm = new SettingsVM(_s, _path, null);
        vm.Rank = 12;
        var file = Path.Combine(_dir, "export.json");
        _s.Rank = 12; _s.ToastSeconds = 7;
        vm.ExportTo(file);

        var other = new Settings { RootFolder = Path.Combine(_dir, "x") };
        var vm2 = new SettingsVM(other, Path.Combine(_dir, "o.json"), null);
        Assert.True(vm2.ImportFrom(file));
        Assert.Equal(12, vm2.Rank);
        Assert.Equal(7, vm2.ToastSeconds);
        Assert.Equal(1, other.Rank);   // пока не нажато «Сохранить»
    }

    [Fact]
    public void Settings_import_garbage_gives_error()
    {
        var file = Path.Combine(_dir, "bad.json");
        File.WriteAllText(file, "не json");
        var vm = new SettingsVM(_s, _path, null);
        Assert.False(vm.ImportFrom(file));
        Assert.True(vm.HasError);
    }

    [Fact]
    public void Duty_dialog_uses_default_interval_from_settings()
    {
        _s.DefaultDutyIntervalMin = 15; _s.DefaultDutyToleranceMin = 3;
        var store = new ScheduleStore(Path.Combine(_dir, "schedule.json"), _s);
        var vm = new NewDutyVM(_s, store, new AppState(), () => DateTime.Parse("2026-10-14 18:00:00"));
        Assert.Equal(15, vm.SelectedInterval);
        Assert.Equal(3, vm.SelectedTolerance);
    }

    [Fact]
    public void Wizard_all_good_finishes_and_saves()
    {
        var auto = new FakeAuto();
        var vm = new WizardVM(_s, _path, new FakeProbe(), auto);
        Assert.True(vm.CanFinish);
        Assert.False(vm.HasFailure);
        vm.Rank = 9; vm.AutoStartEnabled = true;
        bool done = false; vm.Finished += () => done = true;
        Assert.True(vm.TryFinish());
        Assert.True(done);
        Assert.True(_s.FirstRunCompleted);
        Assert.Equal(9, _s.Rank);
        Assert.True(auto.IsEnabled);
        Assert.True(Settings.Load(_path).FirstRunCompleted);
    }

    [Fact]
    public void Wizard_missing_ocr_is_failure_but_can_still_finish()
    {
        var vm = new WizardVM(_s, _path, new FakeProbe { Ocr = false }, null);
        Assert.True(vm.HasFailure);
        Assert.True(vm.CanFinish);
        Assert.Contains("Распознавание", vm.Checks[0].Title);
        Assert.True(vm.Checks[0].IsFail);
        Assert.Contains("Установить русский пакет", vm.Checks[0].Hint);
        Assert.True(vm.OcrMissing);
    }

    [Fact]
    public void Wizard_game_not_running_is_only_warning()
    {
        var vm = new WizardVM(_s, _path, new FakeProbe { Game = false }, null);
        Assert.True(vm.Checks.Single(c => c.Title == "Игра").IsWarn);
        Assert.True(vm.CanFinish);
    }

    [Fact]
    public void Wizard_unwritable_folder_blocks_finish()
    {
        var blocker = Path.Combine(_dir, "file.txt");
        File.WriteAllText(blocker, "x");
        var vm = new WizardVM(_s, _path, new FakeProbe(), null);
        vm.RootFolder = Path.Combine(blocker, "sub");   // «папка» внутри файла
        Assert.False(vm.CanFinish);
        Assert.False(vm.TryFinish());
        Assert.False(_s.FirstRunCompleted);
        vm.RootFolder = Path.Combine(_dir, "ok");
        Assert.True(vm.CanFinish);
    }

    [Fact]
    public void Duty_dialog_default_duration_is_one_hour()
    {
        var store = new ScheduleStore(Path.Combine(_dir, "schedule2.json"), _s);
        var vm = new NewDutyVM(_s, store, new AppState(), () => DateTime.Parse("2026-10-14 18:00:00"));
        Assert.Equal("19:00", vm.EndText);
        _s.DefaultDutyDurationMin = 90;
        var vm2 = new NewDutyVM(_s, store, new AppState(), () => DateTime.Parse("2026-10-14 18:00:00"));
        Assert.Equal("19:30", vm2.EndText);
    }

    [Fact]
    public void Settings_duration_and_theme_roundtrip_and_validation()
    {
        var vm = new SettingsVM(_s, _path, null);
        Assert.Equal(60, vm.DefaultDutyDurationMin);
        Assert.Equal(40, vm.SoundVolume);
        vm.DefaultDutyDurationMin = 0;
        Assert.Contains("Длительность", vm.Validate());
        vm.DefaultDutyDurationMin = 45; vm.SoundRows.First(r => r.Event == SoundEvent.Camera).Selected = SettingsVM.SoundChoices.First(c => c.Value == SoundId.Sonar);
        vm.SoundRows.First(r => r.Event == SoundEvent.Duty).Selected = SettingsVM.SoundChoices.First(c => c.Value == null);
        Assert.True(vm.TrySave());
        var back = Settings.Load(_path);
        Assert.Equal(45, back.DefaultDutyDurationMin);
        Assert.Equal(SoundId.Sonar, back.SoundFor(SoundEvent.Camera));
        Assert.Null(back.SoundFor(SoundEvent.Duty));
    }

    [Fact]
    public void Synth_produces_valid_wav_for_every_sound()
    {
        foreach (SoundId id in Enum.GetValues(typeof(SoundId)))
        {
            var b = SoundSynth.Build(id, 50);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(b, 0, 4));
            Assert.Equal(b.Length - 44, BitConverter.ToInt32(b, 40));
            Assert.True(b.Length > 44 + 8000);
            Assert.True(Math.Abs(BitConverter.ToInt16(b, b.Length - 2)) < 50);   // без щелчка в конце
            Assert.True(SoundCatalog.Title(id).Length > 5);
        }
    }

    static int Peak(byte[] wav)
    {
        int peak = 0;
        for (int i = 44; i + 1 < wav.Length; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(wav, i)));
        return peak;
    }

    [Fact]
    public void Synth_volume_scales_peak_and_never_clips()
    {
        var quiet = Peak(SoundSynth.Build(SoundId.Bell, 20));
        var loud = Peak(SoundSynth.Build(SoundId.Bell, 100));
        Assert.True(loud > quiet * 4);
        Assert.True(loud < 32767);
        Assert.Equal(0, Peak(SoundSynth.Build(SoundId.Bell, 0)));
    }

    [Fact]
    public void Synth_every_sound_differs_in_shape_not_just_pitch()
    {
        var ids = Enum.GetValues<SoundId>();
        var lengths = ids.Select(i => SoundSynth.Build(i, 60).Length).ToList();
        for (int a = 0; a < ids.Length; a++)
            for (int b = a + 1; b < ids.Length; b++)
                Assert.False(SoundSynth.Build(ids[a], 60).SequenceEqual(SoundSynth.Build(ids[b], 60)));
        Assert.True(lengths.Distinct().Count() >= 4);   // разная длительность: узнаются по ритму
    }

    [Fact]
    public void Default_duty_and_camera_sounds_are_different()
    {
        var s = new Settings();
        Assert.NotEqual(s.SoundFor(SoundEvent.Duty), s.SoundFor(SoundEvent.Camera));
        Assert.Null(s.SoundFor(SoundEvent.Saved));
    }

    [Fact]
    public void Settings_card_and_sound_are_independent_per_event()
    {
        var vm = new SettingsVM(_s, _path, null);
        var duty = vm.SoundRows.First(r => r.Event == SoundEvent.Duty);
        var cam = vm.SoundRows.First(r => r.Event == SoundEvent.Camera);
        Assert.True(duty.ShowCard);
        duty.ShowCard = false;                                                           // только звук
        cam.Selected = SettingsVM.SoundChoices.First(c => c.Value == null);              // только карточка
        Assert.True(vm.TrySave());
        var back = Settings.Load(_path);
        Assert.False(back.CardFor(SoundEvent.Duty));
        Assert.NotNull(back.SoundFor(SoundEvent.Duty));
        Assert.True(back.CardFor(SoundEvent.Camera));
        Assert.Null(back.SoundFor(SoundEvent.Camera));
    }

    [Fact]
    public void Duty_dialog_quick_starts_set_start_and_shift_end()
    {
        var store = new ScheduleStore(Path.Combine(_dir, "schedule3.json"), _s);
        var now = DateTime.Parse("2026-10-26 16:47:30");
        var vm = new NewDutyVM(_s, store, new AppState(), () => now);
        Assert.Equal("Начать сейчас (16:47)", vm.StartNowText);
        var hour = vm.QuickStarts.First(c => c.Label.StartsWith("Ближайшие полчаса"));
        Assert.Equal(DateTime.Parse("2026-10-26 17:00:00"), hour.Value);
        vm.SetStartCommand.Execute(hour);
        Assert.Equal("17:00", vm.StartText);
        Assert.Equal("18:00", vm.EndText);                        // длительность 1 час сохранилась
        Assert.True(vm.CanCreate);
        Duty? created = null; vm.Closed += d => created = d;
        vm.CreateCommand.Execute(null);                           // «Создать» берёт время из полей, а не текущее
        Assert.Equal(DateTime.Parse("2026-10-26 17:00:00"), created!.StartMsk);
        Assert.Equal(DateTime.Parse("2026-10-26 18:00:00"), created.EndMsk);
    }

    [Fact]
    public void Duty_dialog_has_no_after_previous_quick_start()
    {
        var store = new ScheduleStore(Path.Combine(_dir, "schedule4.json"), _s);
        var now = DateTime.Parse("2026-10-26 17:30:00");
        store.AddDuty(DateTime.Parse("2026-10-26 17:00:00"), DateTime.Parse("2026-10-26 18:10:00"));
        var vm = new NewDutyVM(_s, store, new AppState(), () => now);
        Assert.Equal(3, vm.QuickStarts.Count);
    }

    [Fact]
    public void Settings_actions_and_rules_get_stable_hues()
    {
        var vm = new SettingsVM(_s, _path, null);
        Assert.Equal(new[] { 0, 1, 2, 3 }, vm.Actions.Take(4).Select(a => a.HueIndex));
        vm.AddActionCommand.Execute(null);
        vm.AddActionCommand.Execute(null);
        Assert.Equal(4, vm.Actions[^2].HueIndex);
        Assert.Equal(5, vm.Actions[^1].HueIndex);
        var rule = vm.Rules.First();
        Assert.Equal(vm.Actions.First(a => a.Id == rule.Action.Id).HueIndex, rule.HueIndex);
    }
}
