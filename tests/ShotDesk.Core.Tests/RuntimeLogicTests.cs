using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class CameraMonitorTests
{
    static CameraReading R(int? c, bool plate = true) => new(plate, c);

    [Fact]
    public void No_Plate_Means_No_Reminder()
        => Assert.Equal(CameraVerdict.NoPlate, CameraMonitorLogic.Decide(new[] { R(null, false) }));

    [Fact]
    public void Unreadable_Counter_Means_Unknown_And_Retry()
    {
        Assert.Equal(CameraVerdict.Unknown, CameraMonitorLogic.Decide(new[] { R(null) }));
        Assert.Equal(CameraVerdict.Unknown, CameraMonitorLogic.Decide(new[] { R(100), R(null) }));
    }

    [Fact]
    public void Needs_Second_Shot_After_First()
        => Assert.Null(CameraMonitorLogic.Decide(new[] { R(100) }));

    [Fact]
    public void Growing_Counter_Means_On_Without_Third_Shot()
        => Assert.Equal(CameraVerdict.On, CameraMonitorLogic.Decide(new[] { R(100), R(104) }));

    [Fact]
    public void Decreased_Counter_Means_New_Recording_On()
        => Assert.Equal(CameraVerdict.On, CameraMonitorLogic.Decide(new[] { R(4000), R(3) }));

    [Fact]
    public void Frozen_Counter_Needs_Third_Shot_To_Confirm_Off()
    {
        Assert.Null(CameraMonitorLogic.Decide(new[] { R(9), R(9) }));
        Assert.Equal(CameraVerdict.Off, CameraMonitorLogic.Decide(new[] { R(9), R(9), R(9) }));
    }

    [Fact]
    public void Frozen_Game_Then_Moving_Third_Shot_Is_Not_Off()
        => Assert.Equal(CameraVerdict.On, CameraMonitorLogic.Decide(new[] { R(9), R(9), R(15) }));

    [Fact]
    public void Zero_Counter_After_Login_Is_Off_When_Stuck()
        => Assert.Equal(CameraVerdict.Off, CameraMonitorLogic.Decide(new[] { R(0), R(0), R(0) }));

    [Fact]
    public void Unreadable_Third_Shot_Is_Unknown_Not_Off()
        => Assert.Equal(CameraVerdict.Unknown, CameraMonitorLogic.Decide(new[] { R(9), R(9), R(null) }));
}

public class ReminderTests
{
    static DateTime T(string s) => DateTime.Parse("2026-10-10 " + s);
    readonly Settings _s = new();

    static (Duty, DutyProgress) Prog(Duty d, string now, params string[] shots) =>
        (d, DutyScheduler.Build(d, T(now), shots.Select(T)));

    [Fact]
    public void Slot_Reminder_Fires_At_Target_Time_And_Repeats_Every_Two_Minutes_Until_Window_Closes()
    {
        var eng = new DutyReminderEngine(_s);
        var duty = new Duty { Name = "Д", StartMsk = T("17:00"), EndMsk = T("17:30") };   // слоты 17:10, 17:20, 17:30

        Assert.Empty(eng.Update(T("17:09"), duty, Prog(duty, "17:09").Item2).Show);         // рано
        var u1 = eng.Update(T("17:10"), duty, Prog(duty, "17:10").Item2);
        Assert.Single(u1.Show);
        Assert.Equal("Дежурство: скриншот в 17:10", u1.Show[0].Title);
        Assert.Equal("Окно 17:06–17:14", u1.Show[0].Line1);
        Assert.Empty(eng.Update(T("17:11"), duty, Prog(duty, "17:11").Item2).Show);         // ещё рано повторять
        Assert.Single(eng.Update(T("17:12"), duty, Prog(duty, "17:12").Item2).Show);
        Assert.Single(eng.Update(T("17:14"), duty, Prog(duty, "17:14").Item2).Show);
        var closed = eng.Update(T("17:15"), duty, Prog(duty, "17:15").Item2);               // окно закрылось
        Assert.Empty(closed.Show);
        Assert.Contains("duty:Д:1710", closed.Dismiss);
    }

    [Fact]
    public void Accepted_Shot_Dismisses_Reminder()
    {
        var eng = new DutyReminderEngine(_s);
        var duty = new Duty { Name = "Д", StartMsk = T("17:00"), EndMsk = T("17:30") };
        eng.Update(T("17:10"), duty, Prog(duty, "17:10").Item2);
        var u = eng.Update(T("17:11"), duty, Prog(duty, "17:11", "17:10:30").Item2);
        Assert.Empty(u.Show);
        Assert.Single(u.Dismiss);
    }

    [Fact]
    public void Shot_Before_Target_Time_Means_No_Reminder_At_All()
    {
        var eng = new DutyReminderEngine(_s);
        var duty = new Duty { Name = "Д", StartMsk = T("17:00"), EndMsk = T("17:30") };
        var u = eng.Update(T("17:10"), duty, Prog(duty, "17:10", "17:07").Item2);           // скриншот в окне допуска уже есть
        Assert.Empty(u.Show);
    }

    [Fact]
    public void Pause_Silences_And_Clears_Reminders()
    {
        var eng = new DutyReminderEngine(_s);
        var duty = new Duty { Name = "Д", StartMsk = T("17:00"), EndMsk = T("18:00") };
        eng.Update(T("17:10"), duty, Prog(duty, "17:10").Item2);
        duty.Pauses.Add(new PauseSpan { From = T("17:11") });
        var u = eng.Update(T("17:12"), duty, Prog(duty, "17:12").Item2);
        Assert.Empty(u.Show);
        Assert.Single(u.Dismiss);
    }

    [Fact]
    public void Sound_Flag_Follows_Duty_Setting()
    {
        var eng = new DutyReminderEngine(_s);
        var duty = new Duty { Name = "Д", StartMsk = T("17:00"), EndMsk = T("17:30"), Sound = false };
        Assert.False(eng.Update(T("17:10"), duty, Prog(duty, "17:10").Item2).Show[0].Sound);
    }

    [Fact]
    public void Camera_And_Saved_Reminders_Have_Expected_Text()
    {
        var cam = Reminders.CameraOff(5);
        Assert.Equal("camera", cam.Key);
        Assert.Equal("Бодикамера выключена", cam.Title);
        Assert.Equal("Следующая проверка через 5 мин", cam.Line2);
        Assert.Contains("сохранено", Reminders.Saved("ПМП · Ночь · Город").Title);
        Assert.Equal("Отправлено на проверку", Reminders.Review("нет плашки бодикамеры").Title);
    }
}

public class ScheduleStatusTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_st_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public ScheduleStatusTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root }; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    static DateTime T(string s) => DateTime.Parse("2026-10-17 " + s);

    [Fact]
    public void Briefing_Text_Upcoming_Active_And_None()
    {
        var st = new ScheduleStore(Path.Combine(_root, "s.json"), _s);
        Assert.Equal("Брифинг: нет", ScheduleStatus.Briefing(st, T("16:00")));
        st.AddBriefing(T("17:30"), 60);
        Assert.Equal("Брифинг 17:30, ещё 1 ч 30 мин", ScheduleStatus.Briefing(st, T("16:00")));
        Assert.Equal("Брифинг 17:30: идёт, ещё 42 мин", ScheduleStatus.Briefing(st, T("17:48")));
    }

    [Fact]
    public void Duty_Text_Next_Slot_Pause_And_None()
    {
        var st = new ScheduleStore(Path.Combine(_root, "s.json"), _s);
        Assert.Equal("Дежурство: нет", ScheduleStatus.Duty(st, _s, T("16:00")));
        var d = st.AddDuty(T("17:00"), T("18:00"));
        Assert.Equal("Дежурство 17:00, ещё 30 мин", ScheduleStatus.Duty(st, _s, T("16:30")));
        Assert.Equal("Дежурство: следующий в 17:10 (принято 0 из 6)", ScheduleStatus.Duty(st, _s, T("17:02")));
        st.Pause(d, T("17:20"));
        Assert.Equal("Дежурство: пауза", ScheduleStatus.Duty(st, _s, T("17:25")));
    }

    [Fact]
    public void Span_Formatting()
    {
        Assert.Equal("42 мин", ScheduleStatus.FormatSpan(TimeSpan.FromMinutes(42)));
        Assert.Equal("1 ч 05 мин", ScheduleStatus.FormatSpan(TimeSpan.FromMinutes(65)));
    }
}

public class DialogViewModelTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_dlg_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly AppState _state = new();
    readonly DateTime _now = DateTime.Parse("2026-10-17 17:20:30");
    public DialogViewModelTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root }; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    ScheduleStore Store() => new(Path.Combine(_root, "s.json"), _s);

    [Fact]
    public void New_Briefing_Shows_Name_Window_And_Creates()
    {
        var st = Store();
        var vm = new NewBriefingVM(_s, st, _state, () => _now);
        vm.DateText = "17.10.2026"; vm.TimeText = "17:30"; vm.SelectedMinutes = 60;
        Assert.Equal("Брифинг_17.10_17-30", vm.FolderName);
        Assert.Equal("17:30–18:30", vm.WindowText);
        Assert.Equal("Папка создаётся в папке недели 12.10–18.10.", vm.WeekText);
        Assert.True(vm.CanCreate);

        Briefing? made = null;
        vm.Closed += b => made = b;
        vm.CreateCommand.Execute(null);
        Assert.Equal("Брифинг_17.10_17-30", made!.Name);
        Assert.Single(st.Data.Briefings);
    }

    [Fact]
    public void New_Briefing_Rejects_Bad_Input_And_Warns_About_Duty_Overlap()
    {
        var st = Store();
        st.AddDuty(DateTime.Parse("2026-10-17 17:00"), DateTime.Parse("2026-10-17 18:00"));
        var vm = new NewBriefingVM(_s, st, _state, () => _now);
        vm.DateText = "17.10.2026"; vm.TimeText = "17:30";
        Assert.True(vm.HasWarning);
        Assert.Contains("Пересечение с дежурством 17:00–18:00", vm.Warning);
        vm.TimeText = "25:99";
        Assert.False(vm.CanCreate);
        Assert.True(vm.HasError);
    }

    [Fact]
    public void New_Briefing_Now_Button_Fills_Current_Time()
    {
        var vm = new NewBriefingVM(_s, Store(), _state, () => _now);
        vm.DateText = "01.01.2020"; vm.TimeText = "00:00";
        vm.NowCommand.Execute(null);
        Assert.Equal("17.10.2026", vm.DateText);
        Assert.Equal("17:20", vm.TimeText);
    }

    [Fact]
    public void New_Duty_Previews_Slots_Like_The_Mockup()
    {
        var vm = new NewDutyVM(_s, Store(), _state, () => _now);
        vm.DateText = "10.10.2026"; vm.StartText = "16:50"; vm.EndText = "18:50";
        Assert.Equal("Дежурство_10.10_16-50", vm.FolderName);
        Assert.Equal(12, vm.SlotCount);
        Assert.Equal("Слоты проверки: 12", vm.SlotsTitle);
        Assert.Equal("17:00", vm.SlotLabels[0]);
        Assert.Equal("18:50", vm.SlotLabels[^1]);
        vm.SelectedInterval = 20;
        Assert.Equal(6, vm.SlotCount);
    }

    [Fact]
    public void New_Duty_End_Before_Start_Means_Next_Day_And_Too_Long_Is_Error()
    {
        var vm = new NewDutyVM(_s, Store(), _state, () => _now);
        vm.DateText = "10.10.2026"; vm.StartText = "23:00"; vm.EndText = "01:00";
        Assert.Equal("Конец на следующий день.", vm.EndNote);
        Assert.True(vm.CanCreate);
        vm.StartText = "08:00"; vm.EndText = "22:00";
        Assert.True(vm.HasError);
        Assert.False(vm.CanCreate);
    }

    [Fact]
    public void New_Duty_Create_And_Start_Now()
    {
        var st = Store();
        var vm = new NewDutyVM(_s, st, _state, () => _now);
        vm.DateText = "17.10.2026"; vm.StartText = "19:00"; vm.EndText = "20:00";
        Duty? made = null; vm.Closed += d => made = d;
        vm.StartNowCommand.Execute(null);                          // начать сразу: старт = сейчас (17:20)
        Assert.Equal(DateTime.Parse("2026-10-17 17:20:00"), made!.StartMsk);
        Assert.Equal(DateTime.Parse("2026-10-17 18:20:00"), made.EndMsk);   // введённая длительность 1 час (19:00–20:00) сохраняется
        Assert.Equal("Дежурство_17.10_17-20", made.Name);
    }

    [Fact]
    public void Duty_Panel_Shows_Cells_Next_Slot_Totals_And_Pause_Toggle()
    {
        var st = Store();
        var duty = st.AddDuty(DateTime.Parse("2026-10-17 17:00"), DateTime.Parse("2026-10-17 17:40"));
        var dir = Path.Combine(_root, duty.Week, _s.DutyFolder, duty.Name);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "2026-10-17_17-11-00_Дежурство_Город.png"), new byte[] { 1 });

        var panel = new DutyPanelVM(_s, st, duty, DateTime.Parse("2026-10-17 17:21:00"));   // слоты 17:10 ✓, 17:20 ждёт, 17:30, 17:40
        Assert.Equal("Дежурство 17.10, 17:00–17:40", panel.Title);
        Assert.Equal(4, panel.Cells.Count);
        Assert.Equal("ok", panel.Cells[0].State);
        Assert.Equal("next", panel.Cells[1].State);
        Assert.Equal("20", panel.NextTime.Substring(3));
        Assert.Equal("17:20", panel.NextTime);
        Assert.Equal("допуск 17:16–17:24", panel.NextDetail);
        Assert.Equal("Принято 1 из 4", panel.AcceptedText);
        Assert.Equal("Пропусков нет", panel.MissedText);
        Assert.Equal("Пауза", panel.PauseButtonText);

        panel.PauseResumeCommand.Execute(null);
        Assert.Equal("Продолжить", panel.PauseButtonText);
        Assert.Contains("pause", panel.Cells.Select(c => c.State));                              // слоты внутри паузы серые
        panel.PauseResumeCommand.Execute(null);
        Assert.Equal("Пауза", panel.PauseButtonText);
        Assert.StartsWith("Сетка после паузы пересчитана от", panel.RegridNote);
    }

    [Fact]
    public void Main_View_Model_Raises_Dialog_Requests_And_Updates_Status()
    {
        var st = Store();
        var settings = _s;
        var vm = new MainViewModel(settings, _state, new MoveService(settings, Path.Combine(_root, "j.json")),
            new NullTrash(), null, Path.Combine(_root, "set.json"), Path.Combine(_root, "state.json"), _now, st);
        Assert.Equal("Брифинг: нет", vm.BriefingStatus);
        NewBriefingVM? dialog = null;
        vm.NewBriefingRequested += d => dialog = d;
        vm.NewBriefingCommand.Execute(null);
        Assert.NotNull(dialog);
        dialog!.TimeText = "17:30"; dialog.DateText = "17.10.2026";
        dialog.CreateCommand.Execute(null);
        Assert.Equal("Брифинг 17:30, ещё 10 мин", vm.BriefingStatus);
        Assert.StartsWith("Брифинг создан", vm.StatusText);

        vm.OpenDutyCommand.Execute(null);                          // дежурств нет — подсказка
        Assert.StartsWith("Дежурств пока нет", vm.StatusText);
    }

    sealed class NullTrash : ITrash { public void Delete(string path) { } }

    [Fact]
    public void Forms_and_settings_open_as_pages_and_nested_edit_returns_to_schedule()
    {
        var settings = _s;
        var vm = new MainViewModel(settings, _state, new MoveService(settings, Path.Combine(_root, "j.json")),
            new NullTrash(), null, Path.Combine(_root, "set.json"), Path.Combine(_root, "state.json"), _now, Store());

        vm.NewBriefingCommand.Execute(null);                       // форма брифинга: компактная карточка, по фону не закрывается
        Assert.IsType<NewBriefingVM>(vm.CurrentPage);
        Assert.True(vm.PageCompact);
        vm.ClosePage();
        Assert.True(vm.IsPageOpen);
        ((NewBriefingVM)vm.CurrentPage!).CancelCommand.Execute(null);
        Assert.False(vm.IsPageOpen);

        vm.OpenSettingsCommand.Execute(null);
        Assert.IsType<SettingsVM>(vm.CurrentPage);
        var sv = vm.CurrentPage;
        vm.OpenSettingsCommand.Execute(null);                      // повторно не открывается: правки не потеряются
        Assert.Same(sv, vm.CurrentPage);
        vm.ClosePage();
        Assert.True(vm.IsPageOpen);
        ((SettingsVM)vm.CurrentPage!).CancelCommand.Execute(null);
        Assert.False(vm.IsPageOpen);

        vm.OpenScheduleCommand.Execute(null);
        var schedule = vm.CurrentPage;
        Assert.IsType<ScheduleVM>(schedule);
        vm.NewDutyCommand.Execute(null);                           // другая страница заменяет расписание
        Assert.IsType<NewDutyVM>(vm.CurrentPage);
    }

    [Fact]
    public void Schedule_opens_as_page_and_closes()
    {
        var settings = _s;
        var vm = new MainViewModel(settings, _state, new MoveService(settings, Path.Combine(_root, "j.json")),
            new NullTrash(), null, Path.Combine(_root, "set.json"), Path.Combine(_root, "state.json"), _now, Store());
        ScheduleVM? wired = null;
        vm.ScheduleRequested += s => wired = s;
        vm.OpenScheduleCommand.Execute(null);
        Assert.NotNull(wired);
        Assert.Same(wired, vm.CurrentPage);
        Assert.True(vm.IsPageOpen);
        Assert.False(vm.PageFull);
        wired!.CloseCommand.Execute(null);
        Assert.False(vm.IsPageOpen);
        vm.OpenScheduleCommand.Execute(null);
        vm.ClosePage();
        Assert.False(vm.IsPageOpen);
    }

    [Fact]
    public void Report_opens_as_page_and_review_replaces_it()
    {
        var settings = _s;
        var vm = new MainViewModel(settings, _state, new MoveService(settings, Path.Combine(_root, "j.json")),
            new NullTrash(), null, Path.Combine(_root, "set.json"), Path.Combine(_root, "state.json"), _now, Store());
        ReportVM? wired = null;
        vm.ReportRequested += r => wired = r;

        vm.OpenReportCommand.Execute(null);
        Assert.True(vm.IsPageOpen);
        Assert.False(vm.IsReviewOpen);
        Assert.NotNull(wired);
        Assert.Same(wired, vm.CurrentPage);
        Assert.False(vm.PageFull);

        wired!.OpenReviewCommand.Execute(null);                  // «Разобрать» из отчёта: страница отчёта сменяется разбором
        Assert.True(vm.IsReviewOpen);
        Assert.False(ReferenceEquals(wired, vm.CurrentPage));

        vm.ClosePage();
        Assert.False(vm.IsPageOpen);

        vm.OpenReportCommand.Execute(null);
        vm.ClosePage();                                          // щелчок по фону закрывает и отчёт
        Assert.False(vm.IsPageOpen);
    }

    [Fact]
    public void Camera_diagnostics_opens_as_page_and_closes()
    {
        var settings = _s;
        var vm = new MainViewModel(settings, _state, new MoveService(settings, Path.Combine(_root, "j.json")),
            new NullTrash(), null, Path.Combine(_root, "set.json"), Path.Combine(_root, "state.json"), _now, Store());
        vm.OpenCameraDiagCommand.Execute(null);
        Assert.IsType<CameraDiagVM>(vm.CurrentPage);
        vm.OpenCameraDiagCommand.Execute(null);                  // повторное открытие не плодит страницы
        Assert.IsType<CameraDiagVM>(vm.CurrentPage);
        vm.ClosePage();
        Assert.False(vm.IsPageOpen);
    }

    [Fact]
    public void Review_opens_as_page_in_main_window_and_can_pop_out()
    {
        var settings = _s;
        var vm = new MainViewModel(settings, _state, new MoveService(settings, Path.Combine(_root, "j.json")),
            new NullTrash(), null, Path.Combine(_root, "set.json"), Path.Combine(_root, "state.json"), _now, Store());
        ReviewVM? windowed = null;
        vm.ReviewRequested += r => windowed = r;

        vm.OpenReviewCommand.Execute(null);
        Assert.True(vm.IsReviewOpen);
        Assert.NotNull(vm.CurrentReview);
        Assert.True(vm.CurrentReview!.CanPopOut);
        Assert.Null(windowed);
        var first = vm.CurrentReview;
        vm.OpenReviewCommand.Execute(null);                       // повторное открытие не плодит страницы
        Assert.Same(first, vm.CurrentReview);

        first.CloseCommand.Execute(null);
        Assert.False(vm.IsReviewOpen);

        vm.OpenReviewCommand.Execute(null);
        var second = vm.CurrentReview!;
        second.PopOutCommand.Execute(null);                       // «в отдельном окне»: тот же разбор уходит в окно
        Assert.False(vm.IsReviewOpen);
        Assert.Same(second, windowed);
        Assert.False(second.CanPopOut);
    }

    [Fact]
    public void Recognition_health_warns_once_after_three_empty_frames_and_resets_on_good_one()
    {
        var h = new RecognitionHealth();
        Assert.Null(h.Record(false, 2560, 1600));
        Assert.Null(h.Record(true, 1920, 1080));
        Assert.Null(h.Record(true, 1920, 1080));
        var w = h.Record(true, 1920, 1080);
        Assert.NotNull(w);
        Assert.Contains("было 2560×1600, стало 1920×1080", w);
        Assert.Null(h.Record(true, 1920, 1080));        // повторно в той же серии не напоминает
        Assert.Null(h.Record(false, 1920, 1080));        // нормальный кадр сбрасывает серию
        Assert.Null(h.Record(true, 1920, 1080));
        Assert.Null(h.Record(true, 1920, 1080));
        Assert.NotNull(h.Record(true, 1920, 1080));
    }
}
