using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Этап 3 ревью: слой интерфейса без WPF.</summary>
public class UiLayerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_ui_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly DateTime _now = DateTime.Parse("2026-10-14 18:49:00");
    public UiLayerTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class NullTrash : ITrash { public void Delete(string path) { } }

    MainViewModel Vm(ScheduleStore? st = null) => new(_s, new AppState(), new MoveService(_s, Path.Combine(_dir, "j.json")),
        new NullTrash(), null, Path.Combine(_dir, "set.json"), Path.Combine(_dir, "state.json"), _now, st ?? new ScheduleStore(Path.Combine(_dir, "sch.json"), _s));

    /// <summary>Хранилище, у которого запись ломается: папка файла подменена обычным файлом.</summary>
    ScheduleStore BrokenStore(out Duty duty, out Briefing briefing)
    {
        var sub = Path.Combine(_dir, "broken");
        Directory.CreateDirectory(sub);
        var st = new ScheduleStore(Path.Combine(sub, "sch.json"), _s);
        duty = st.AddDuty(_now.AddMinutes(-10), _now.AddMinutes(50));
        briefing = st.AddBriefing(_now.AddMinutes(-5), 30);
        Directory.Delete(sub, true);
        File.WriteAllText(sub, "x");
        return st;
    }

    string Put(string name)
    {
        var p = Path.Combine(_s.RootFolder, "12.10_18.10", "Ранг_07", "Вакцины", "Город", name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[] { 1 });
        return p;
    }

    [Fact]
    public void Confirm_style_picks_caption_and_danger_by_text()
    {
        Assert.Equal(("Убрать", true), ConfirmStyle.For("Убрать дежурство X из расписания?"));
        Assert.Equal(("В корзину", true), ConfirmStyle.For("Переместить в корзину файл a.png?"));
        Assert.Equal(("Отбросить", true), ConfirmStyle.For("Отбросить несохранённые изменения?"));
        Assert.Equal(("Завершить", false), ConfirmStyle.For("Завершить брифинг X сейчас?"));
        Assert.Equal(("Установить", false), ConfirmStyle.For("Установить версию 1.4?"));
        Assert.Equal(("Обновить", false), ConfirmStyle.For("Доступна версия 1.4. Обновить сейчас?"));
        Assert.Equal(("Да", false), ConfirmStyle.For("Что-то совсем другое?"));
    }

    [Fact]
    public void Generic_relay_command_honours_can_execute_and_notifies()
    {
        bool allowed = false; int ran = 0, notified = 0;
        var c = new RelayCommand<string>(s => ran++, s => allowed);
        c.CanExecuteChanged += (_, _) => notified++;
        Assert.False(c.CanExecute("a"));
        allowed = true; c.RaiseCanExecuteChanged();
        Assert.True(c.CanExecute("a"));
        c.Execute("a");
        Assert.Equal(1, ran); Assert.Equal(1, notified);
    }

    [Fact]
    public void Open_form_is_not_replaced_without_asking()
    {
        var vm = Vm();
        vm.OpenSettingsCommand.Execute(null);
        Assert.IsType<SettingsVM>(vm.CurrentPage);
        ((SettingsVM)vm.CurrentPage!).WeeklyPointsGoal += 100;    // что-то изменили — уходить молча нельзя
        string? asked = null; bool answer = false;
        vm.Confirm = t => { asked = t; return answer; };
        vm.OpenReviewCommand.Execute(null);                      // например, из трея
        Assert.StartsWith("Отбросить", asked);
        Assert.IsType<SettingsVM>(vm.CurrentPage);               // ответили «нет»: настройки на месте
        answer = true;
        vm.OpenReviewCommand.Execute(null);
        Assert.IsType<ReviewVM>(vm.CurrentPage);
    }

    [Fact]
    public void Untouched_settings_are_replaced_without_a_question()
    {
        var vm = Vm();
        vm.OpenSettingsCommand.Execute(null);
        bool asked = false; vm.Confirm = _ => { asked = true; return true; };
        vm.OpenReviewCommand.Execute(null);
        Assert.IsType<ReviewVM>(vm.CurrentPage);
        Assert.False(asked);
    }

    [Fact]
    public void Ordinary_page_is_replaced_without_a_question()
    {
        var vm = Vm();
        bool asked = false; vm.Confirm = _ => { asked = true; return true; };
        vm.OpenReviewCommand.Execute(null);
        vm.OpenReportCommand.Execute(null);
        Assert.IsType<ReportVM>(vm.CurrentPage);
        Assert.False(asked);
    }

    [Fact]
    public async Task Background_loading_fills_the_list_and_ignores_stale_result()
    {
        Put("2026-10-14_17-04-00_Вакцина_Город.png");
        Put("2026-10-14_17-10-00_Вакцина_Город.png");
        var vm = Vm(); vm.BackgroundLoading = true;
        vm.Refresh();
        var week = vm.Rows.First(r => r.Name == "12.10_18.10");
        vm.SelectedRow = week;
        await vm.FilesLoading;
        Assert.False(vm.FilesBusy);
        Assert.Equal(2, vm.Files.Count);
        vm.SelectedRow = null;                                   // выбор снят: список пуст и «Загрузка» исчезла
        await vm.FilesLoading;
        Assert.Empty(vm.Files);
        Assert.False(vm.FilesBusy);
    }

    sealed class RecTrash : ITrash
    {
        public List<string> Deleted = new();
        public void Delete(string path) { Deleted.Add(path); File.Delete(path); }
    }

    [Fact]
    public void Delete_removes_all_selected_frames_after_one_question()
    {
        var p1 = Put("2026-10-14_17-04-00_Вакцина_Город.png");
        var p2 = Put("2026-10-14_17-05-00_Вакцина_Город.png");
        var p3 = Put("2026-10-14_17-06-00_Вакцина_Город.png");
        var trash = new RecTrash();
        var vm = new MainViewModel(_s, new AppState(), new MoveService(_s, Path.Combine(_dir, "j.json")), trash, null,
            Path.Combine(_dir, "set.json"), Path.Combine(_dir, "state.json"), _now, new ScheduleStore(Path.Combine(_dir, "sch.json"), _s));
        vm.Refresh();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        var asked = new List<string>(); vm.Confirm = t => { asked.Add(t); return true; };
        vm.SetSelectedFiles(vm.Files.Take(2).ToList());
        Assert.Equal("Удалить (2)  ·  Del", vm.DeleteText);
        vm.DeleteCommand.Execute(null);
        Assert.Single(asked);
        Assert.Contains("2 кадра", asked[0]);
        Assert.Equal(2, trash.Deleted.Count);
        Assert.Single(vm.Files);                                  // остался один кадр
        vm.SetSelectedFiles(Array.Empty<ThumbVM>());
        Assert.Equal("Удалить  ·  Del", vm.DeleteText);
    }

    [Fact]
    public void OpenCurrentWeek_selects_this_week_only_when_nothing_is_selected()
    {
        Put("2026-10-14_17-04-00_Вакцина_Город.png");
        var vm = Vm();
        vm.Refresh();
        Assert.Null(vm.SelectedRow);
        vm.OpenCurrentWeek();
        Assert.Equal("12.10_18.10", vm.SelectedRow?.Name);
        Assert.Single(vm.Files);
        var other = vm.Rows.First(r => r.Kind == RowKind.AllReview);
        vm.SelectedRow = other;
        vm.OpenCurrentWeek();                       // уже что-то выбрано: выбор не меняется
        Assert.Same(other, vm.SelectedRow);
    }

    [Fact]
    public void Folder_removed_from_disk_gives_empty_list_not_a_crash()
    {
        Put("2026-10-14_17-04-00_Вакцина_Город.png");
        var vm = Vm();
        vm.Refresh();
        var week = vm.Rows.First(r => r.Name == "12.10_18.10");
        Directory.Delete(Path.Combine(_s.RootFolder, "12.10_18.10"), true);
        vm.SelectedRow = week;
        Assert.Empty(vm.Files);
    }

    [Fact]
    public void Failed_save_of_rank_is_reported_not_thrown()
    {
        var settingsDir = Path.Combine(_dir, "sd");
        File.WriteAllText(settingsDir, "x");                     // папка настроек занята файлом: запись невозможна
        var vm = new MainViewModel(_s, new AppState(), new MoveService(_s, Path.Combine(_dir, "j.json")), new NullTrash(), null,
            Path.Combine(settingsDir, "set.json"), Path.Combine(_dir, "state.json"), _now);
        vm.Rank = 9;
        Assert.StartsWith("Не удалось сохранить", vm.StatusText);
        Assert.Equal(9, vm.Rank);
    }

    [Fact]
    public void Schedule_actions_report_write_failure_and_keep_window_alive()
    {
        var st = BrokenStore(out var duty, out var briefing);
        string? reported = null;
        var vm = new ScheduleVM(_s, st, new AppState(), () => _now, _ => true, null, t => reported = t);
        vm.Duties[0].EndCommand.Execute(null);
        Assert.StartsWith("Не удалось завершить дежурство", reported);
        reported = null;
        vm.Briefings[0].DeleteCommand.Execute(null);
        Assert.StartsWith("Не удалось убрать брифинг", reported);
    }

    [Fact]
    public void Duty_panel_reports_pause_and_end_failures()
    {
        var st = BrokenStore(out var duty, out _);
        string? reported = null;
        var panel = new DutyPanelVM(_s, st, duty, _now, _ => true, t => reported = t);
        panel.PauseResumeCommand.Execute(null);
        Assert.StartsWith("Не удалось изменить паузу", reported);
        reported = null;
        panel.EndCommand.Execute(null);
        Assert.StartsWith("Не удалось завершить дежурство", reported);
    }
}
