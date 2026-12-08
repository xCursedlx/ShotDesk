using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class ViewModelTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_vm_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly AppState _state = new();
    readonly DateTime _now = DateTime.Parse("2026-10-14 18:49:00");

    public ViewModelTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root, Rank = 7 }; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    sealed class FakeTrash : ITrash
    {
        public List<string> Deleted = new();
        public void Delete(string path) { Deleted.Add(path); File.Delete(path); }
    }

    sealed class FakeRecognizer : IRecognizer
    {
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default) =>
            Task.FromResult(new FrameAnalysis(new[] { "Вы реанимировали #1" }, true, false));
    }

    string Put(string rel)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[] { 1 });
        return p;
    }

    MainViewModel Make(FakeTrash? trash = null, IRecognizer? rec = null) =>
        new(_s, _state, new MoveService(_s, Path.Combine(_root, "_journal.json")), trash ?? new FakeTrash(), rec,
            Path.Combine(_root, "_settings.json"), Path.Combine(_root, "_state.json"), _now);

    TreeRowVM Row(MainViewModel vm, string name) => vm.Rows.First(r => r.Name == name);

    [Fact]
    public void Tree_Shows_Weeks_Current_Expanded_And_Review_Row_With_Total()
    {
        Put(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_18-49-00_Таблетка_Город.png"));
        Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_18-51-00_Проверка_Город.png"));
        Put(Path.Combine("05.10_11.10", "На проверку", "2026-10-10_18-14-00_Проверка_Город.png"));
        var vm = Make();
        Assert.Equal("12.10–18.10.2026", Row(vm, "12.10_18.10").Title);   // год только в подписи, на диске без года
        Assert.True(Row(vm, "12.10_18.10").IsExpanded);              // текущая неделя раскрыта
        Assert.Equal(2, vm.ReviewTotal);
        Assert.Equal("Все на проверку", vm.Rows[^1].Name);
        Assert.Equal(2, vm.Rows[^1].Count);
    }

    [Fact]
    public void Selecting_Folder_Lists_Nested_Files_Newest_First()
    {
        Put(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_18-49-00_Таблетка_Город.png"));
        Put(Path.Combine("12.10_18.10", "Ранг_07", "Вакцины", "Город", "2026-10-14_19-00-00_Вакцина_Город.png"));
        var vm = Make();
        vm.SelectedRow = Row(vm, "12.10_18.10");
        Assert.Equal(2, vm.Files.Count);
        Assert.Equal("2026-10-14_19-00-00_Вакцина_Город.png", vm.Files[0].FileName);
        Assert.Equal("2 скриншота", vm.CountText);
    }

    [Fact]
    public void Collapse_And_Expand_Rebuilds_Rows_And_Keeps_Selection()
    {
        Put(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_18-49-00_Таблетка_Город.png"));
        var vm = Make();
        var week = Row(vm, "12.10_18.10");
        vm.SelectedRow = week;
        int before = vm.Rows.Count;
        week.IsExpanded = false;
        Assert.True(vm.Rows.Count < before);
        Assert.Equal("12.10_18.10", vm.SelectedRow?.Name);
        Assert.Single(vm.Files);
    }

    [Fact]
    public void Transfer_Panel_Prefills_Shows_Path_And_Moves_File()
    {
        var f = Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Сэнди-Шорс.png"));
        var vm = Make();
        vm.SelectedRow = vm.Rows[^1];                                // «Все на проверку»
        vm.SelectedFile = vm.Files[0];
        vm.OpenTransferCommand.Execute(null);

        var t = vm.Transfer!;
        Assert.True(vm.IsTransferOpen);
        Assert.Equal("12.10_18.10", t.SelectedWeek);
        Assert.Equal("из папки", t.WeekOrigin);
        Assert.False(t.CanApply);                                    // действие не выбрано
        Assert.Contains("выберите", t.ActionOrigin);

        t.SelectedAction = ActionKind.Pmp;
        Assert.Equal("вы выбрали", t.ActionOrigin);
        Assert.True(t.ShiftVisible);
        Assert.True(t.CanApply);
        Assert.Equal("12.10–18.10 / Ранг_07 / ПМП / День / Загород", t.PathText);
        Assert.Single(t.Notes);                                      // «Сэнди-Шорс сохранится как Загород»

        t.ApplyCommand.Execute(null);
        Assert.False(vm.IsTransferOpen);
        Assert.False(File.Exists(f));
        Assert.Equal(0, vm.ReviewTotal);
        Assert.True(Directory.GetFiles(Path.Combine(_root, "12.10_18.10", "Ранг_07", "ПМП", "День", "Загород")).Length == 1);

        vm.UndoCommand.Execute(null);
        Assert.True(File.Exists(f));
        Assert.Equal(1, vm.ReviewTotal);
    }

    [Fact]
    public void Shift_Field_Hidden_For_Pills()
    {
        Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Город.png"));
        var vm = Make();
        vm.SelectedRow = vm.Rows[^1];
        vm.SelectedFile = vm.Files[0];
        vm.OpenTransferCommand.Execute(null);
        vm.Transfer!.SelectedAction = ActionKind.Pill;
        Assert.False(vm.Transfer.ShiftVisible);
        Assert.Equal("12.10–18.10 / Ранг_07 / Таблетки / Город", vm.Transfer.PathText);
    }

    [Fact]
    public void Delete_Asks_Confirmation_And_Sends_To_Trash()
    {
        var f = Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Город.png"));
        var trash = new FakeTrash();
        var vm = Make(trash);
        vm.SelectedRow = vm.Rows[^1];
        vm.SelectedFile = vm.Files[0];

        vm.Confirm = _ => false;
        vm.DeleteCommand.Execute(null);
        Assert.True(File.Exists(f));

        vm.Confirm = _ => true;
        vm.DeleteCommand.Execute(null);
        Assert.Single(trash.Deleted);
        Assert.False(File.Exists(f));
        Assert.Empty(vm.Files);
    }

    [Fact]
    public void Rank_Is_Saved_To_Settings_File()
    {
        var vm = Make();
        vm.Rank = 9;
        Assert.Equal(9, _s.Rank);
        Assert.True(File.Exists(Path.Combine(_root, "_settings.json")));
        vm.Rank = 99;                                                // вне диапазона игнорируется
        Assert.Equal(9, vm.Rank);
    }

    [Fact]
    public void New_Week_Button_Starts_Early_And_Second_Press_Returns_Current_Week()
    {
        var vm = Make();
        Assert.Equal("12.10–18.10", vm.WeekText);
        Assert.False(vm.NewWeekActive);
        Assert.Equal("Новая неделя", vm.NewWeekButtonText);

        vm.Confirm = _ => true;
        vm.NewWeekCommand.Execute(null);
        Assert.Equal("19.10–25.10", vm.WeekText);
        Assert.True(vm.NewWeekActive);
        Assert.Equal("досрочно", vm.WeekNote);
        Assert.Equal("Вернуть текущую неделю", vm.NewWeekButtonText);

        vm.NewWeekCommand.Execute(null);                              // откат
        Assert.Equal("12.10–18.10", vm.WeekText);
        Assert.False(vm.NewWeekActive);
        Assert.Equal("", vm.WeekNote);
    }

    [Fact]
    public void New_Week_Rollback_Declined_Keeps_Early_Week()
    {
        var vm = Make();
        vm.Confirm = _ => true;
        vm.NewWeekCommand.Execute(null);
        vm.Confirm = _ => false;
        vm.NewWeekCommand.Execute(null);
        Assert.True(vm.NewWeekActive);
    }

    [Fact]
    public void Expand_All_Opens_Selected_Folder_Fully_And_Collapse_Keeps_Selection_Visible()
    {
        Put(Path.Combine("05.10_11.10", "Ранг_07", "ПМП", "День", "Город", "2026-10-10_18-14-00_ПМП_Город.png"));
        Put(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_18-49-00_Таблетка_Город.png"));
        var vm = Make();
        var old = Row(vm, "05.10_11.10");
        vm.SelectedRow = old;
        Assert.DoesNotContain(vm.Rows, r => r.Name == "Город" && r.Depth == 4);

        vm.ExpandAllCommand.Execute(null);
        Assert.Contains(vm.Rows, r => r.Name == "Город" && r.Depth == 4);   // 05.10 -> Ранг -> ПМП -> День -> Город

        vm.CollapseAllCommand.Execute(null);
        Assert.Equal("05.10_11.10", vm.SelectedRow?.Name);                  // выбор не потерян
        Assert.DoesNotContain(vm.Rows, r => r.Name == "Ранг_07");
    }

    [Fact]
    public async Task Plate_Found_By_Recognizer_Prefills_Action_For_Review_File()
    {
        Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Город.png"));
        var vm = Make(rec: new FakeRecognizer());
        vm.SelectedRow = vm.Rows[^1];
        vm.SelectedFile = vm.Files[0];
        for (int i = 0; i < 100 && vm.PlateText == "…"; i++) await Task.Delay(20);
        Assert.Equal("Плашка ✓", vm.PlateText);
        vm.OpenTransferCommand.Execute(null);
        Assert.Equal(ActionKind.Pmp, vm.Transfer!.SelectedAction);
        Assert.Equal("по плашке", vm.Transfer.ActionOrigin);
    }

    [Fact]
    public void Plural_Follows_Russian_Rules()
    {
        Assert.Equal("1 скриншот", MainViewModel.Plural(1, "скриншот", "скриншота", "скриншотов"));
        Assert.Equal("3 скриншота", MainViewModel.Plural(3, "скриншот", "скриншота", "скриншотов"));
        Assert.Equal("5 скриншотов", MainViewModel.Plural(5, "скриншот", "скриншота", "скриншотов"));
        Assert.Equal("11 скриншотов", MainViewModel.Plural(11, "скриншот", "скриншота", "скриншотов"));
        Assert.Equal("22 скриншота", MainViewModel.Plural(22, "скриншот", "скриншота", "скриншотов"));
    }
}
