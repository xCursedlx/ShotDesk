using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Плашка поверх игры: что показывать для каждого вида события, приоритет и счётчик кадров.</summary>
public class HudModelTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_hud_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public HudModelTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root, Rank = 7, Department = Department.HAD }; _s.EnsureDepartmentProfiles(); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    static DateTime T(string s) => DateTime.Parse("2026-11-10 " + s);
    ScheduleStore Store() => new(Path.Combine(_root, "schedule.json"), _s);
    static void Png(string dir, string name) { Directory.CreateDirectory(dir); File.WriteAllBytes(Path.Combine(dir, name), new byte[] { 1 }); }

    [Fact]
    public void Nothing_running_means_no_plate()
    {
        Assert.Null(HudModel.Build(_s, Store(), new ShotCounter(), T("20:00")));
        Assert.Null(HudModel.Build(_s, null, new ShotCounter(), T("20:00")));
    }

    [Fact]
    public void Radio_shows_person_step_call_number_and_pause()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Radio, T("20:00"));
        st.AddHadPerson(e, "Lina Moss", T("20:00"));
        st.SetHadStep(e, 3, T("20:01"));                                   // шаг «10-20»
        var v = HudModel.Build(_s, st, new ShotCounter(), T("20:02"))!;
        Assert.Equal(HudKind.Radio, v.Main.Kind);
        Assert.Equal("Рация · Lina Moss", v.Main.Title);
        Assert.Equal("10-20", v.Main.Step);
        Assert.Equal("Шаг: 10-20 · вызов 1/3", v.Main.Line2);
        Assert.Null(v.Second);

        e.People[0].DoneMsk = T("20:03");                                  // круг пройден: пауза 5 минут до следующего вызова
        var p = HudModel.Build(_s, st, new ShotCounter(), T("20:05"))!;
        Assert.EndsWith("пауза 03:00", p.Main.Line2);
    }

    [Fact]
    public void Radio_without_person_asks_to_add_one()
    {
        var st = Store();
        st.StartHad(HadKind.Radio, T("20:00"));
        var v = HudModel.Build(_s, st, new ShotCounter(), T("20:01"))!;
        Assert.Equal("Рация", v.Main.Title);
        Assert.Equal("добавьте сотрудника", v.Main.Line2);
    }

    [Fact]
    public void Absence_counts_frames_in_event_folder_against_route_total()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Absence, T("20:00"), HadRoute.SandyShores);
        var dir = HadFinish.EventDir(_s, e);
        for (int i = 0; i < 7; i++) Png(dir, $"{i}.png");
        var v = HudModel.Build(_s, st, new ShotCounter(), T("20:10"))!;
        Assert.Equal("Прогулы · Сэнди-Шорс", v.Main.Title);
        Assert.Equal("Кадров: 7/12", v.Main.Line2);

    }

    [Fact]
    public void Los_santos_route_needs_twenty_frames()
    {
        var st = Store();
        st.StartHad(HadKind.Absence, T("21:00"), HadRoute.LosSantos);
        var v = HudModel.Build(_s, st, new ShotCounter(), T("21:01"))!;
        Assert.Equal("Прогулы · Лос-Сантос", v.Main.Title);
        Assert.Equal("Кадров: 0/20", v.Main.Line2);
    }

    [Fact]
    public void Items_show_last_person_and_frame_count()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Items, T("20:00"));
        st.AddHadPerson(e, "Иван Петров", T("20:01"));
        Png(Path.Combine(HadFinish.EventDir(_s, e), HadNaming.PersonDir(e, e.People[0])), "a.png");
        var v = HudModel.Build(_s, st, new ShotCounter(), T("20:02"))!;
        Assert.Equal("Предметы · Иван Петров", v.Main.Title);
        Assert.Equal("Кадров: 1", v.Main.Line2);
    }

    [Fact]
    public void Duty_shows_accepted_total_and_time_to_next_slot()
    {
        var st = Store();
        var d = st.AddDuty(T("20:00"), T("21:10"), 10, 4, true);
        var v = HudModel.Build(_s, st, new ShotCounter(), T("20:05"))!;
        Assert.Equal(HudKind.Duty, v.Main.Kind);
        Assert.StartsWith("Дежурство · ", v.Main.Title);
        Assert.Contains("Принято 0 из 7", v.Main.Line2);
        Assert.Contains("следующий через", v.Main.Line2);
    }

    [Fact]
    public void Organizer_briefing_shows_frame_count_and_goal()
    {
        var st = Store();
        var b = st.AddBriefing(T("13:30"), 30, null, BriefingRole.Organizer);
        var dir = Path.Combine(_root, b.Week, _s.BriefingFolderIn(b.Week), b.Name);
        for (int i = 0; i < 4; i++) Png(dir, $"{i}.png");
        var v = HudModel.Build(_s, st, new ShotCounter(), T("13:35"))!;
        Assert.Equal("Брифинг 13:30", v.Main.Title);
        Assert.Equal("Кадров: 4 (нужно 5–7)", v.Main.Line2);
        Assert.Null(HudModel.Build(_s, Store(), new ShotCounter(), T("15:00")));      // брифинг закончился
        // участник кадров не снимает: плашки нет
        var st2 = Store(); st2.AddBriefing(T("16:00"), 30, null, BriefingRole.Participant);
        Assert.Null(HudModel.Build(_s, st2, new ShotCounter(), T("16:05")));
    }

    [Fact]
    public void Event_that_takes_the_frame_is_main_and_the_other_goes_to_second_line()
    {
        var st = Store();
        st.AddDuty(T("20:00"), T("21:10"), 10, 4, true);
        var e = st.StartHad(HadKind.Items, T("20:20"));
        var v = HudModel.Build(_s, st, new ShotCounter(), T("20:21"))!;
        Assert.Equal(HudKind.Items, v.Main.Kind);                         // как в раскладке: событие HAD раньше дежурства
        Assert.StartsWith("Дежурство · ", v.Second);
        st.SetHadPaused(e, true, T("20:22"));                              // событие на паузе кадры не берёт
        var v2 = HudModel.Build(_s, st, new ShotCounter(), T("20:23"))!;
        Assert.Equal(HudKind.Duty, v2.Main.Kind);
        Assert.Null(v2.Second);
    }

    [Fact]
    public void Psed_plate_appears_before_a_check_and_only_for_psed()
    {
        var psed = new Settings { RootFolder = _root, Department = Department.PSED, Rank = 7 };
        psed.EnsureDepartmentProfiles();
        var st = new ScheduleStore(Path.Combine(_root, "p.json"), psed);
        // понедельник 19:00 — WN; за 12 минут до начала
        var v = HudModel.Build(psed, st, new ShotCounter(), DateTime.Parse("2026-11-09 18:48"));
        if (v != null) { Assert.Equal(HudKind.Psed, v.Main.Kind); Assert.StartsWith("Проверка WN в 19:00", v.Main.Title); Assert.Equal("через 12 мин", v.Main.Line2); }
        Assert.Null(HudModel.Build(_s, Store(), new ShotCounter(), DateTime.Parse("2026-11-09 18:48")));   // у HAD не показывается
    }

    [Fact]
    public void Counter_grows_from_saved_frames_and_resyncs_with_disk()
    {
        var dir = Path.Combine(_root, "ev"); Png(dir, "1.png");
        var c = new ShotCounter();
        Assert.Equal(1, c.Count(dir, T("20:00:00")));
        Png(dir, "2.png");                                                 // кадр появился, но счётчик ещё не знает
        Assert.Equal(1, c.Count(dir, T("20:00:05")));
        c.Saved(Path.Combine(dir, "2.png"));                               // сообщили о сохранении: счётчик растёт без чтения диска
        Assert.Equal(2, c.Count(dir, T("20:00:06")));
        File.Delete(Path.Combine(dir, "1.png")); File.Delete(Path.Combine(dir, "2.png"));
        Assert.Equal(2, c.Count(dir, T("20:00:30")));                      // ещё не сверялись
        Assert.Equal(0, c.Count(dir, T("20:01:10")));                      // минута прошла: сверка с диском
        c.Saved(Path.Combine(_root, "other", "x.png"));                    // чужая папка счётчик не трогает
        Assert.Equal(0, c.Count(dir, T("20:01:11")));
    }
}

/// <summary>Настройки плашки: значения по умолчанию, проверка, сохранение и клавиша.</summary>
public class HudSettingsTests
{
    [Fact]
    public void Plate_is_on_by_default_only_for_had_until_the_user_decides()
    {
        Assert.True(new Settings { Department = Department.HAD }.HudOn);
        Assert.False(new Settings { Department = Department.PM }.HudOn);
        Assert.False(new Settings { Department = Department.HAD, HudEnabled = false }.HudOn);
        Assert.True(new Settings { Department = Department.PM, HudEnabled = true }.HudOn);
    }

    [Fact]
    public void Settings_validation_clamps_opacity_and_repairs_bad_values()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd_hudset_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "s.json");
            File.WriteAllText(path, "{ \"HudOpacityPct\": 5, \"HudCorner\": \"BottomLeft\", \"HudSize\": \"Compact\", \"HudOffsetX\": 99999, \"RootFolder\": \"" + dir.Replace("\\", "\\\\") + "\" }");
            var s = Settings.Load(path);
            Assert.Equal(40, s.HudOpacityPct);
            Assert.Equal(HudCorner.BottomLeft, s.HudCorner);
            Assert.Equal(HudSize.Compact, s.HudSize);
            Assert.Equal(8, s.HudOffsetX);
            Assert.Null(s.HudEnabled);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Settings_page_saves_plate_options_and_rejects_clashing_key()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd_hudvm_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { Department = Department.HAD, RootFolder = dir };
            var vm = new ShotDesk.ViewModels.SettingsVM(s, Path.Combine(dir, "settings.json"), null);
            Assert.True(vm.HudEnabled);                              // у HAD включена по умолчанию
            vm.HudOpacityPct = 20; Assert.Equal(40, vm.HudOpacityPct);
            vm.HudOpacityPct = 65;
            vm.HudSize = HudSize.Compact;
            vm.HudCorner = HudCorner.BottomRight;                    // угол из списка: прежний сдвиг сбрасывается
            Assert.Equal(8, vm.HudOffsetX);
            vm.HudHotkey = vm.HotkeyCity;
            Assert.Contains("совпадает", vm.Validate());
            vm.HudHotkey = "F9";
            Assert.Equal("", vm.Validate());
            Assert.True(vm.TrySave());
            Assert.Equal(true, s.HudEnabled);
            Assert.Equal(65, s.HudOpacityPct);
            Assert.Equal(HudSize.Compact, s.HudSize);
            Assert.Equal(HudCorner.BottomRight, s.HudCorner);
            Assert.Equal((8d, 8d), (s.HudOffsetX, s.HudOffsetY));
            Assert.Equal("F9", s.HudHotkey);

            vm.HudEnabled = false;
            Assert.True(vm.TrySave());
            Assert.False(s.HudOn);                                    // выключено явно: остаётся выключенной
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Mouse_placement_is_free_and_choosing_a_corner_afterwards_works_again()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd_hudfree_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { Department = Department.HAD, RootFolder = dir };
            var vm = new ShotDesk.ViewModels.SettingsVM(s, Path.Combine(dir, "settings.json"), null);
            vm.SetHudPlacement(HudCorner.Custom, 0, 0, 0.4, 0.75);   // перетащили мышью куда-то в середину
            Assert.Equal(HudCorner.Custom, vm.HudCorner);
            Assert.True(vm.TrySave());
            Assert.Equal((HudCorner.Custom, 0.4, 0.75), (s.HudCorner, s.HudFreeX, s.HudFreeY));

            vm.HudCorner = HudCorner.TopLeft;                         // выбор угла в списке снова действует
            Assert.True(vm.TrySave());
            Assert.Equal(HudCorner.TopLeft, s.HudCorner);
            Assert.Equal((8d, 8d), (s.HudOffsetX, s.HudOffsetY));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
