using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Панель справа (скрытие, переключение кадров в переносе), подписи кадров дежурства, кэш миниатюр и нагрузка.</summary>
public class ReviewPanelTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_sd29_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly AppState _state = new();
    readonly DateTime _now = DateTime.Parse("2026-10-14 18:49:00");

    public ReviewPanelTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root, Rank = 7 }; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    sealed class FakeTrash : ITrash { public void Delete(string path) => File.Delete(path); }

    sealed class CountingRecognizer : IRecognizer
    {
        public int Calls;
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new FrameAnalysis(new[] { "Вы реанимировали #1" }, true, false));
        }
    }

    string Put(string rel)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[] { 1 });
        return p;
    }

    string Shot(string time) => Put(Path.Combine("12.10_18.10", "На проверку", $"2026-10-14_{time}_Проверка_Город.png"));

    MainViewModel Make(IRecognizer? rec = null)
    {
        var vm = new MainViewModel(_s, _state, new MoveService(_s, Path.Combine(_root, "_journal.json")), new FakeTrash(), rec,
            Path.Combine(_root, "_settings.json"), Path.Combine(_root, "_state.json"), _now);
        vm.AnalyzeDelayMs = 0;
        vm.MinLoadingMs = 0;                                       // в тестах загрузку искусственно не растягиваем
        return vm;
    }

    static async Task<bool> Until(Func<bool> cond)
    {
        for (int i = 0; i < 150 && !cond(); i++) await Task.Delay(20);
        return cond();
    }

    // ---- панель справа ----

    [Fact]
    public void Side_panel_is_hidden_until_a_frame_is_selected_and_can_be_collapsed()
    {
        Shot("18-51-00"); Shot("18-52-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        Assert.False(vm.IsSidePanelVisible);

        vm.SelectedFile = vm.Files[0];
        Assert.True(vm.IsSidePanelVisible);

        vm.HideSidePanelCommand.Execute(null);
        Assert.False(vm.IsSidePanelVisible);

        vm.RevealSidePanel();                                    // щелчок по тому же кадру
        Assert.True(vm.IsSidePanelVisible);

        vm.HideSidePanelCommand.Execute(null);
        vm.SelectedFile = vm.Files[1];                           // другой кадр
        Assert.True(vm.IsSidePanelVisible);

        vm.SelectedFile = null;
        Assert.False(vm.IsSidePanelVisible);
        vm.RevealSidePanel();                                    // выбора нет: панель не появляется
        Assert.False(vm.IsSidePanelVisible);
    }

    [Fact]
    public void Open_transfer_cannot_be_hidden_and_unhides_the_panel()
    {
        Shot("18-51-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        vm.SelectedFile = vm.Files[0];
        vm.HideSidePanelCommand.Execute(null);
        Assert.False(vm.IsSidePanelVisible);
        vm.OpenTransferCommand.Execute(null);
        Assert.True(vm.IsTransferOpen);
        Assert.True(vm.IsSidePanelVisible);
        vm.HideSidePanelCommand.Execute(null);
        Assert.True(vm.IsSidePanelVisible);
    }

    // ---- перенос при смене кадра ----

    [Fact]
    public void Switching_frames_returns_open_transfer_to_preview()
    {
        var a = Shot("18-51-00"); var b = Shot("18-52-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        var ta = vm.Files.First(t => t.Path == a); var tb = vm.Files.First(t => t.Path == b);
        vm.SelectedFile = ta;
        vm.OpenTransferCommand.Execute(null);
        Assert.Equal(a, vm.Transfer!.FilePath);

        vm.SelectedFile = tb;                                     // другой кадр: панель снова показывает предпросмотр уже его
        Assert.Null(vm.Transfer);
        Assert.False(vm.IsTransferOpen);
        Assert.True(vm.IsPreviewVisible);
        Assert.True(vm.IsSidePanelVisible);
        Assert.Equal(b, vm.SelectedFile?.Path);
    }

    [Fact]
    public void Refresh_keeps_selection_and_open_transfer_for_the_same_file()
    {
        var a = Shot("18-51-00"); Shot("18-52-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        vm.SelectedFile = vm.Files.First(t => t.Path == a);
        vm.OpenTransferCommand.Execute(null);
        var transfer = vm.Transfer;

        Shot("18-53-00");                                         // пришёл новый кадр
        vm.Refresh();

        Assert.Equal(3, vm.Files.Count);
        Assert.Equal(a, vm.SelectedFile?.Path);
        Assert.Same(transfer, vm.Transfer);                       // правки в панели не сбрасываются
        Assert.True(vm.IsSidePanelVisible);
    }

    [Fact]
    public void Unchanged_refresh_does_not_rebuild_the_thumbnail_list()
    {
        Shot("18-51-00"); Shot("18-52-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        var before = vm.Files.ToList();
        vm.Refresh();
        Assert.Equal(before.Count, vm.Files.Count);
        for (int i = 0; i < before.Count; i++) Assert.Same(before[i], vm.Files[i]);
    }

    [Fact]
    public void Selected_file_that_left_the_folder_is_deselected_on_refresh()
    {
        var a = Shot("18-51-00"); Shot("18-52-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        vm.SelectedFile = vm.Files.First(t => t.Path == a);
        File.Delete(a);
        vm.Refresh();
        Assert.Null(vm.SelectedFile);
        Assert.False(vm.IsSidePanelVisible);
    }

    [Fact]
    public async Task Late_plate_result_fills_action_in_open_transfer()
    {
        // кадр без действия в имени и пути: действие подставляется по плашке, даже если она распознана после открытия панели
        var p = Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_18-55-00_Проверка_Город.png"));
        var vm = Make(new CountingRecognizer());
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        vm.SelectedFile = vm.Files.First(t => t.Path == p);
        vm.OpenTransferCommand.Execute(null);
        Assert.True(await Until(() => vm.PlateText == "Плашка ✓"));
        Assert.NotNull(vm.Transfer!.SelectedAction);
        Assert.Equal("по плашке", vm.Transfer.ActionOrigin);
    }

    // ---- распознавание: пауза и кэш ----

    [Fact]
    public async Task Fast_browsing_recognizes_only_the_last_frame_and_results_are_cached()
    {
        var a = Shot("18-51-00"); var b = Shot("18-52-00");
        var rec = new CountingRecognizer();
        var vm = Make(rec); vm.AnalyzeDelayMs = 120;
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        var ta = vm.Files.First(t => t.Path == a); var tb = vm.Files.First(t => t.Path == b);

        vm.SelectedFile = ta; vm.SelectedFile = tb;               // быстро перелистнули
        Assert.True(await Until(() => vm.PlateText == "Плашка ✓"));
        Assert.Equal(1, rec.Calls);

        vm.SelectedFile = ta;                                     // вернулись к кадру, который смотрели
        Assert.True(await Until(() => rec.Calls == 2));
        vm.SelectedFile = tb;                                     // этот уже распознан
        await Task.Delay(300);
        Assert.Equal(2, rec.Calls);
        Assert.Equal("Плашка ✓", vm.PlateText);
    }

    // ---- подписи ----

    [Fact]
    public void Duty_frame_without_action_gets_duty_caption_with_place()
    {
        var f = Put(Path.Combine("12.10_18.10", _s.DutyFolder, "Дежурство_14.10", "2026-10-14_19-00-00_" + _s.DutyLabel + "_Город.png"));
        var t = new ThumbVM(f, ShotMetaReader.Read(_root, f, _s), _s);
        Assert.StartsWith(_s.DutyLabel, t.Caption);
        Assert.Contains("Город", t.Caption);
        Assert.True(t.HasCaption);

        var b = Put(Path.Combine("12.10_18.10", _s.BriefingFolder, "Бриф_14.10", "2026-10-14_19-00-00_" + _s.BriefingLabel + "_Город.png"));
        var tb = new ThumbVM(b, ShotMetaReader.Read(_root, b, _s), _s);
        Assert.StartsWith(_s.BriefingLabel, tb.Caption);
    }

    // ---- загрузка другой папки ----

    [Fact]
    public async Task Switching_folder_in_background_shows_loading_state_then_list()
    {
        Shot("18-51-00");
        Put(Path.Combine("05.10_11.10", "На проверку", "2026-10-10_18-14-00_Проверка_Город.png"));
        var vm = Make(); vm.BackgroundLoading = true;
        vm.Refresh();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        await vm.FilesLoading;

        var counts = new List<string>();                           // что видел человек: подпись «Загрузка…» должна мелькнуть сразу
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.CountText)) lock (counts) counts.Add(vm.CountText); };
        vm.SelectedRow = vm.Rows.First(r => r.Name == "05.10_11.10");
        await vm.FilesLoading;
        lock (counts) Assert.Equal("Загрузка…", counts.First());
        Assert.False(vm.FilesBusy);
        Assert.Single(vm.Files);
        Assert.Contains("05.10", vm.Files[0].Path);
    }

    [Fact]
    public async Task Folder_switch_keeps_loading_state_for_minimum_time_but_refresh_does_not()
    {
        Shot("18-51-00");
        Put(Path.Combine("05.10_11.10", "На проверку", "2026-10-10_18-14-00_Проверка_Город.png"));
        var vm = Make(); vm.BackgroundLoading = true; vm.MinLoadingMs = 300;
        vm.Refresh();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        await vm.FilesLoading;
        Assert.True(sw.ElapsedMilliseconds >= 250, "анимация загрузки должна успеть показаться");

        sw.Restart();
        vm.Refresh();                                              // обновление той же папки не задерживается
        await vm.FilesLoading;
        Assert.True(sw.ElapsedMilliseconds < 250);
    }

    [Fact]
    public void Marquee_selection_freezes_side_panel_state()
    {
        Shot("18-51-00"); Shot("18-52-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        Assert.False(vm.IsSidePanelVisible);

        vm.FreezeSidePanel(true);                                  // тянем рамку при скрытой панели: она не выезжает
        vm.SelectedFile = vm.Files[0];
        Assert.False(vm.IsSidePanelVisible);
        vm.SetSelectedFiles(vm.Files);
        vm.FreezeSidePanel(false);
        Assert.False(vm.IsSidePanelVisible);                       // и после отпускания остаётся как была
        vm.RevealSidePanel();                                      // открыть можно щелчком по выбранному кадру
        Assert.True(vm.IsSidePanelVisible);

        vm.FreezeSidePanel(true);                                  // панель открыта: во время выделения не прячется
        vm.SelectedFile = null;
        Assert.True(vm.IsSidePanelVisible);
        vm.FreezeSidePanel(false);
        Assert.False(vm.IsSidePanelVisible);                       // выделения нет, панели нечего показывать
    }

    [Fact]
    public void Side_panel_held_during_click_opens_after_release()
    {
        Shot("18-51-00"); Shot("18-52-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");

        vm.FreezeSidePanel(true);                                  // нажали на кадр: пока кнопка не отпущена, сетка не перестраивается
        vm.SelectedFile = vm.Files[0];
        Assert.False(vm.IsSidePanelVisible);
        var raised = false;
        vm.PropertyChanged += (_, e) => raised |= e.PropertyName == nameof(MainViewModel.IsSidePanelVisible);
        vm.FreezeSidePanel(false, keepState: false);
        Assert.True(raised);
        Assert.True(vm.IsSidePanelVisible);
    }

    [Fact]
    public void Thumb_click_holds_side_panel_until_button_release()
    {
        var code = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "MainWindow.xaml.cs"));
        Assert.Contains("MainViewModel { IsSidePanelVisible: false }", code);
        Assert.Contains("vm.FreezeSidePanel(false, keepState: false)", code);
        Assert.Contains("new Action(ReleaseSidePanel)", code);
        Assert.Contains("finally { _dragging = false; ReleaseSidePanel(); }", code);
    }

    [Fact]
    public void Selection_status_is_cleared_when_group_is_gone()
    {
        Shot("18-51-00"); Shot("18-52-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        vm.SetSelectedFiles(vm.Files);
        vm.ShowSelectionStatus(2);
        Assert.StartsWith("Выбрано кадров: 2.", vm.StatusText);
        vm.SetSelectedFiles(Array.Empty<ThumbVM>());
        Assert.Equal("Готово", vm.StatusText);

        vm.ShowStatus("Скопировано файлов: 2.");                   // чужие сообщения не трогаем
        vm.SetSelectedFiles(Array.Empty<ThumbVM>());
        Assert.StartsWith("Скопировано", vm.StatusText);
    }

    [Fact]
    public void Wheel_scroll_step_uses_render_frame_time()
    {
        var code = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "MainWindow.xaml.cs"));
        Assert.Contains("RenderingEventArgs)e).RenderingTime", code);
        Assert.DoesNotContain("_lastFrameTick", code);             // TickCount64 слишком грубый для шага прокрутки
    }

    [Fact]
    public async Task Refresh_of_same_folder_does_not_show_loading_state()
    {
        Shot("18-51-00");
        var vm = Make(); vm.BackgroundLoading = true;
        vm.Refresh();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        await vm.FilesLoading;
        var counts = new List<string>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.CountText)) lock (counts) counts.Add(vm.CountText); };
        Shot("18-52-00");
        vm.Refresh();
        await vm.FilesLoading;
        lock (counts) Assert.DoesNotContain("Загрузка…", counts);  // старый список остаётся, пока читается новый
        Assert.Equal(2, vm.Files.Count);
    }

    // ---- подписи и цвет кадров дежурства ----

    [Fact]
    public void Frames_moved_from_review_into_duty_and_briefing_get_caption_and_dot()
    {
        var d = Put(Path.Combine("12.10_18.10", _s.DutyFolder, "Деж", "2026-10-14_19-00-00_Проверка_Город.png"));
        var td = new ThumbVM(d, ShotMetaReader.Read(_root, d, _s), _s);
        Assert.Equal(_s.DutyLabel + " · Город", td.Caption);
        Assert.Equal(ActionPalette.DutyHue, td.HueIndex);

        var b = Put(Path.Combine("12.10_18.10", _s.BriefingFolder, "Бриф", "2026-10-14_19-00-00_Проверка_Город.png"));
        var tb = new ThumbVM(b, ShotMetaReader.Read(_root, b, _s), _s);
        Assert.Equal(_s.BriefingLabel + " · Город", tb.Caption);
        Assert.Equal(ActionPalette.BriefingHue, tb.HueIndex);

        var a = Put(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_19-00-00_Таблетка_Город.png"));
        var ta = new ThumbVM(a, ShotMetaReader.Read(_root, a, _s), _s);
        Assert.Equal(0, ta.HueIndex);                              // у обычных кадров цвет действия, как и был

        Assert.Equal(ActionPalette.DutyHue, ActionPalette.HueOfFolder(_s, _s.DutyFolder));
        Assert.Equal(ActionPalette.BriefingHue, ActionPalette.HueOfFolder(_s, _s.BriefingFolder));
    }

    [Fact]
    public void Briefing_copy_is_hidden_in_common_list_but_kept_inside_the_briefing_folder()
    {
        var a = Put(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_19-00-00_Таблетка_Город.png"));
        var b = Put(Path.Combine("12.10_18.10", _s.BriefingFolder, "Бриф", "2026-10-14_19-00-00_Таблетка_Город.png"));
        var only = Put(Path.Combine("12.10_18.10", _s.BriefingFolder, "Бриф", "2026-10-14_19-05-00_Брифинг_Город.png"));
        ThumbVM T(string f) => new(f, ShotMetaReader.Read(_root, f, _s), _s);

        var common = ThumbVM.CollapseCopies(new[] { T(a), T(b), T(only) });          // список недели: оригинал и кадр брифинга без действия
        Assert.Equal(new[] { a, only }, common.Select(t => t.Path));

        var inside = ThumbVM.CollapseCopies(new[] { T(b), T(only) });                // сама папка брифинга: копии на месте
        Assert.Equal(2, inside.Count);
    }

    // ---- фильтр по дате и времени ----

    [Fact]
    public void Filter_parses_dates_and_times_and_validates()
    {
        var f = new FilterVM();
        f.Open(DateTime.Parse("2026-10-30 12:00"), null, null);
        Assert.Equal("30.10.2026", f.FromDate); Assert.Equal("00:00", f.FromTime);
        Assert.Equal("30.10.2026", f.ToDate); Assert.Equal("23:59", f.ToTime);
        Assert.True(f.TryBuild(out var from, out var to, out _));
        Assert.Equal(DateTime.Parse("2026-10-30 00:00:00"), from);
        Assert.Equal(DateTime.Parse("2026-10-30 23:59:59"), to);

        f.FromDate = "29.10"; f.FromTime = "9:05";                 // год можно не писать, часы без нуля
        Assert.True(f.TryBuild(out from, out _, out _));
        Assert.Equal(DateTime.Parse("2026-10-29 09:05"), from);

        f.FromDate = "ерунда";
        Assert.False(f.TryBuild(out _, out _, out var err)); Assert.Contains("Дата", err);
        f.FromDate = "30.10.2026"; f.ToTime = "25:00";
        Assert.False(f.TryBuild(out _, out _, out err)); Assert.Contains("Время", err);
        f.ToTime = "10:00"; f.FromTime = "11:00";
        Assert.False(f.TryBuild(out _, out _, out err)); Assert.Contains("раньше", err);
    }

    [Fact]
    public void Filter_limits_list_in_any_folder_and_resets()
    {
        Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_10-00-00_Проверка_Город.png"));
        Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_18-30-00_Проверка_Город.png"));
        Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-15_09-00-00_Проверка_Город.png"));
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        Assert.Equal(3, vm.Files.Count);
        Assert.False(vm.HasFilter);
        Assert.Equal("Фильтр", vm.FilterText);

        vm.IsFilterOpen = true;                                    // при открытии подставляется сегодняшний день (МСК программы)
        Assert.Equal(_now.ToString("dd.MM.yyyy"), vm.Filter.FromDate);
        vm.Filter.FromDate = "14.10.2026"; vm.Filter.FromTime = "18:00";
        vm.Filter.ToDate = "14.10.2026"; vm.Filter.ToTime = "19:00";
        vm.Filter.ApplyCommand.Execute(null);
        Assert.False(vm.IsFilterOpen);
        Assert.True(vm.HasFilter);
        Assert.Single(vm.Files);
        Assert.Contains("18-30-00", vm.Files[0].Path);
        Assert.Contains("по фильтру", vm.CountText);
        Assert.Contains("14.10", vm.FilterText);

        vm.IsFilterOpen = true;                                    // повторное открытие показывает текущий период
        Assert.Equal("18:00", vm.Filter.FromTime);
        vm.Filter.CancelCommand.Execute(null);
        Assert.False(vm.IsFilterOpen); Assert.True(vm.HasFilter); Assert.Single(vm.Files);

        vm.IsFilterOpen = true;
        vm.Filter.ResetCommand.Execute(null);                      // «Сбросить» возвращает шаблон «сегодня», окно и фильтр остаются
        Assert.True(vm.IsFilterOpen); Assert.True(vm.HasFilter);
        Assert.Equal(_now.ToString("dd.MM.yyyy"), vm.Filter.FromDate); Assert.Equal("00:00", vm.Filter.FromTime);
        Assert.Equal("23:59", vm.Filter.ToTime);
        vm.ClearFilterCommand.Execute(null);                       // убрать фильтр совсем — крестик рядом с кнопкой
        Assert.False(vm.HasFilter); Assert.Equal(3, vm.Files.Count);
    }

    [Fact]
    public void Filter_plus_minus_buttons_step_date_by_day_and_time_by_hour()
    {
        var f = new FilterVM();
        f.Open(DateTime.Parse("2026-10-30 12:00"), null, null);
        f.FromDatePlus.Execute(null); Assert.Equal("31.10.2026", f.FromDate);
        f.FromDateMinus.Execute(null); f.FromDateMinus.Execute(null); Assert.Equal("29.10.2026", f.FromDate);
        f.ToDateMinus.Execute(null); Assert.Equal("29.10.2026", f.ToDate);
        f.FromDate = "01.11.2026"; f.FromDateMinus.Execute(null); Assert.Equal("31.10.2026", f.FromDate);   // переход через месяц
        f.FromTimePlus.Execute(null); Assert.Equal("01:00", f.FromTime);
        f.ToTimeMinus.Execute(null); Assert.Equal("22:59", f.ToTime);                                       // минуты не трогаем
        f.FromTime = "00:30"; f.FromTimeMinus.Execute(null); Assert.Equal("23:30", f.FromTime);              // по кругу в пределах суток
        f.ToDate = "мусор"; f.ToDatePlus.Execute(null); Assert.Equal("31.10.2026", f.ToDate);               // с неверного ввода шаг идёт от сегодняшнего дня
        f.ToDate = "30.10"; f.ToDatePlus.Execute(null); Assert.Equal("31.10.2026", f.ToDate);               // год можно не писать
    }

    [Fact]
    public void Schedule_item_can_open_its_folder_in_the_app()
    {
        var store = new ScheduleStore(Path.Combine(_root, "_schedule.json"), _s);
        var now = DateTime.Parse("2026-10-14 19:30");
        var d = store.AddDuty(now.AddMinutes(-30), now.AddMinutes(30));
        var vm = new ScheduleVM(_s, store, _state, () => now);
        string? got = null;
        vm.OpenFolderRequested += p => got = p;
        vm.Duties[0].OpenCommand.Execute(null);
        Assert.Equal(Path.Combine(_root, d.Week, _s.DutyFolder, d.Name), got);
    }

    [Fact]
    public void Go_to_folder_expands_tree_and_selects_the_row()
    {
        var f = Put(Path.Combine("12.10_18.10", _s.DutyFolder, "Деж_14.10", "2026-10-14_19-00-00_Дежурство_Город.png"));
        var vm = Make();
        vm.GoToFolder(Path.GetDirectoryName(f)!);
        Assert.Equal(Path.GetDirectoryName(f), vm.SelectedRow?.Path);
        Assert.Single(vm.Files);

        vm.GoToFolder(Path.Combine(_root, "12.10_18.10", _s.DutyFolder, "нет такой"));      // папки нет: сообщение, выбор не меняется
        Assert.Contains("Папки ещё нет", vm.StatusText);
        Assert.Equal(Path.GetDirectoryName(f), vm.SelectedRow?.Path);
    }

    [Fact]
    public void Invalid_filter_input_keeps_window_open_and_list_unchanged()
    {
        Shot("18-51-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        vm.IsFilterOpen = true;
        vm.Filter.FromTime = "ab";
        vm.Filter.ApplyCommand.Execute(null);
        Assert.True(vm.IsFilterOpen); Assert.True(vm.Filter.HasError);
        Assert.False(vm.HasFilter); Assert.Single(vm.Files);
    }

    [Fact]
    public void List_is_always_newest_first()
    {
        Shot("18-51-00"); Shot("18-53-00"); Shot("18-52-00");
        _s.ThumbSort = ThumbSort.Place;                            // старая настройка не влияет: порядок один
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        Assert.True(vm.Files[0].SortTime > vm.Files[1].SortTime && vm.Files[1].SortTime > vm.Files[2].SortTime);
    }

    [Fact]
    public void Multi_selection_is_tracked_for_copy_and_drag()
    {
        var a = Shot("18-51-00"); var b = Shot("18-52-00");
        var vm = Make();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "12.10_18.10");
        vm.SetSelectedFiles(vm.Files);
        Assert.Equal(2, vm.SelectedFiles.Count);
        Assert.Contains(vm.SelectedFiles, t => t.Path == a);
        Assert.Contains(vm.SelectedFiles, t => t.Path == b);
    }

    // ---- кэш миниатюр ----

    [Fact]
    public void Byte_budget_cache_evicts_least_recently_used_and_respects_budget()
    {
        var c = new ByteBudgetCache<string, string>(100);
        c.Put("a", "A", 40); c.Put("b", "B", 40);
        Assert.True(c.TryGet("a", out _));                         // a стал свежим
        c.Put("c", "C", 40);                                       // 120 > 100: уходит b
        Assert.False(c.TryGet("b", out _));
        Assert.True(c.TryGet("a", out var a)); Assert.Equal("A", a);
        Assert.True(c.TryGet("c", out _));
        Assert.Equal(80, c.Bytes);

        c.Put("a", "A2", 10);                                      // замена пересчитывает объём
        Assert.Equal(50, c.Bytes);
        Assert.Equal(2, c.Count);

        c.Put("huge", "H", 500);                                   // одна запись больше бюджета остаётся единственной
        Assert.Equal(1, c.Count);
        Assert.True(c.TryGet("huge", out _));
        c.Clear();
        Assert.Equal(0, c.Count); Assert.Equal(0, c.Bytes);
    }

    // ---- разметка ----

    static string AppFile(string name)
    {
        var starts = new List<string> { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        if (Environment.GetEnvironmentVariable("SHOTDESK_ROOT") is { Length: > 0 } env) starts.Add(env);
        foreach (var start in starts)
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            {
                var p = Path.Combine(d.FullName, "src", "ShotDesk.App", name);
                if (File.Exists(p)) return File.ReadAllText(p);
            }
        throw new FileNotFoundException(name);
    }

    [Fact]
    public void Markup_has_collapsible_side_panel_and_no_hover_or_outline_in_transfer()
    {
        var xaml = AppFile("MainWindow.xaml");
        var code = AppFile("MainWindow.xaml.cs");
        foreach (var n in new[] { "SideCol", "SplitCol", "SideCard" })
        {
            Assert.Contains($"x:Name=\"{n}\"", xaml);
            Assert.Contains(n, code);
        }
        Assert.Contains("x:Name=\"HideSideButton\"", xaml);
        Assert.Contains("HideSidePanelCommand", xaml);
        Assert.Contains("IsSidePanelVisible", code);
        Assert.Contains("Thumbs_Click", xaml);
        Assert.DoesNotContain("GridSplitter", xaml);                // панели закреплены: границы мышью не двигаются
        Assert.Contains("x:Name=\"ScanBox\"", xaml);
        Assert.DoesNotContain("x:Name=\"ScanLayer\"", xaml);
        Assert.Contains("FocusRingRound", xaml);
        Assert.Contains("FitNarrow", AppFile("MainWindow.xaml.cs"));
        Assert.DoesNotContain("e.Key == Key.F &&", AppFile("MainWindow.xaml.cs"));   // Ctrl+Shift+F — новая папка, счётчик FPS на F12
        Assert.Contains("ThumbFile(", AppFile("Converters.cs"));
        Assert.Contains("VirtualizingPanel, IScrollInfo", AppFile("ThumbGridPanel.cs"));
        Assert.Contains("SuppressAutoScroll", AppFile("ThumbGridPanel.cs"));
        Assert.Contains("ImageFileConverter.Prefetch", AppFile("MainWindow.xaml.cs"));
        Assert.Contains("RenderTransform = _shift", AppFile("ThumbGridPanel.cs"));
        Assert.Contains("x:Name=\"FpsText\"", xaml);
        Assert.Contains("PreviewMouseWheel=\"Thumbs_Wheel\"", xaml);
        Assert.Contains("x:Name=\"ThumbHeader\"", xaml);
        Assert.Contains("CenterUnder(MorePopup", AppFile("MainWindow.xaml.cs"));
        // «−» и «+» стоят внутри границ поля ввода
        Assert.Contains("StepField", xaml); Assert.Contains("StepButtonLeft", xaml); Assert.Contains("StepButtonRight", xaml);
        Assert.Contains("x:Key=\"StepField\"", ThemeSource.All());
        Assert.Contains("Content=\"Сегодня\"", xaml);
        Assert.Contains("_pendingMarquee", code);                   // рамку можно начать и с невыделенного кадра
        Assert.Contains("Command=\"{Binding OpenCommand}\"", AppFile("SchedulePage.xaml"));
        Assert.Contains("SelectionMode=\"Extended\"", xaml);
        Assert.Contains("PreviewMouseMove=\"Thumbs_MouseMove\"", xaml);
        foreach (var n in new[] { "FilterToggle", "FilterPopup", "FilterCard", "ThumbArea", "LoaderHost", "ViewfinderScale", "ScanShift", "FocusDot", "MarqueeBox", "MarqueeLayer" })
            Assert.Contains($"x:Name=\"{n}\"", xaml);
        foreach (var n in new[] { "FilterPopup", "FilterCard", "ThumbArea", "ViewfinderScale", "ScanShift", "FocusDot", "MarqueeBox" })
            Assert.Contains(n, code);
        Assert.DoesNotContain("ThumbSortMode", xaml);              // сортировку по действию и месту заменил фильтр
        Assert.Contains("DoDragDrop", code);
        Assert.Contains("CopyFiles", code);
        Assert.Contains("UpdateMarquee", code);                    // выделение рамкой и снятие щелчком по пустому месту
        Assert.Contains("LostMouseCapture=\"Thumbs_LostCapture\"", xaml);
        // кнопки окна фильтра не должны вылезать за карточку: «Сбросить» вынесено в шапку, внизу две равные кнопки
        Assert.Contains("Width=\"36\" Height=\"36\"", xaml);        // кнопка сброса фильтра — круг, а не овал
        Assert.Contains("void Thumbs_Click", code);

        var theme = ThemeSource.All();
        var seg = theme[theme.IndexOf("x:Key=\"SegItemFill\"", StringComparison.Ordinal)..];
        seg = seg[..seg.IndexOf("</Style>", StringComparison.Ordinal)];
        Assert.DoesNotContain("IsMouseOver", seg);                  // подсветку пунктов «Куда» делает только скользящая плашка

        var notes = xaml[xaml.IndexOf("Binding HasNotes", StringComparison.Ordinal)..];
        var border = xaml[..xaml.IndexOf("Binding HasNotes", StringComparison.Ordinal)];
        border = border[border.LastIndexOf("<Border", StringComparison.Ordinal)..];
        Assert.DoesNotContain("BorderBrush", border);
        Assert.DoesNotContain("BorderThickness", border);
    }

    [Fact]
    public void Thumbnail_converter_uses_cache_and_limits_parallel_decoding()
    {
        var conv = AppFile("Converters.cs");
        Assert.Contains("ByteBudgetCache", conv);
        Assert.Contains("SemaphoreSlim", conv);
    }

    [Fact]
    public void Day_shift_starts_at_12_and_pm_pmp_at_8()
    {
        var s = new Settings();
        var t = new DateTime(2026, 10, 28, 10, 53, 0);                       // среда
        Assert.Equal(Shift.Night, TimeRules.ShiftOf(t, s));
        Assert.Equal(Shift.Day, TimeRules.ShiftOf(t, s, 9, ActionKind.Pmp));   // PM: ПМП с 8:00 у любого ранга
        Assert.Equal(Shift.Day, TimeRules.ShiftOf(t, s, 10, ActionKind.Pmp));
        Assert.Equal(Shift.Night, TimeRules.ShiftOf(t, s, 10, ActionKind.Cert)); // другие действия с 12:00
        s.Department = Department.HAD;
        Assert.Equal(Shift.Night, TimeRules.ShiftOf(t, s, 10, ActionKind.Pmp)); // остальные отделы: день с 12:00
        Assert.Equal(Shift.Day, TimeRules.ShiftOf(t.AddHours(2), s, 10, ActionKind.Pmp));
        s.Department = Department.PM;
        Assert.Equal(Shift.Day, TimeRules.ShiftOf(t.AddHours(2), s));
        Assert.True(ThemeRules.IsNight(s, t));
    }

    [Fact]
    public void Old_settings_with_day_8_move_to_12_once()
    {
        var path = Path.Combine(Path.GetTempPath(), "sd_shift_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{\"DayShiftStartHour\":8,\"NightShiftStartHour\":22,\"PointsVersion\":2}");
            Assert.Equal(12, Settings.LoadOrCreate(path).DayShiftStartHour);
            File.WriteAllText(path, "{\"DayShiftStartHour\":10,\"NightShiftStartHour\":22,\"PointsVersion\":2}");
            Assert.Equal(10, Settings.LoadOrCreate(path).DayShiftStartHour);     // своя граница остаётся
        }
        finally { try { File.Delete(path); } catch { } }
    }
}
