using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class ReviewTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_rv_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly ReviewLog _log;
    readonly List<string> _trashed = new();

    sealed class FakeTrash : ITrash
    {
        readonly List<string> _list;
        public FakeTrash(List<string> list) { _list = list; }
        public void Delete(string path) { _list.Add(path); File.Delete(path); }
    }

    public ReviewTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
        _log = new ReviewLog(Path.Combine(_dir, "review.json"));
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string Put(string name, string week = "12.10_18.10")
    {
        var p = Path.Combine(_s.RootFolder, week, "На проверку", name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[] { 1, 2, 3 });
        return p;
    }

    ReviewVM Vm() => new(_s, new MoveService(_s, Path.Combine(_dir, "journal.json")), new FakeTrash(_trashed), _log);

    [Fact]
    public void Log_remembers_reason_and_survives_reload()
    {
        _log.Set("a.png", "нет плашки действия");
        Assert.Equal("нет плашки действия", new ReviewLog(Path.Combine(_dir, "review.json")).Get("a.png"));
        _log.Remove("a.png");
        Assert.Null(new ReviewLog(Path.Combine(_dir, "review.json")).Get("a.png"));
    }

    [Fact]
    public void Log_keeps_only_latest_500()
    {
        for (int i = 0; i < 520; i++) _log.Set($"f{i}.png", "r");
        Assert.Null(_log.Get("f0.png"));
        Assert.Equal("r", _log.Get("f519.png"));
    }

    [Fact]
    public void Shows_oldest_first_with_reason_time_and_place()
    {
        Put("2026-10-14_18-00-00_Проверка_Город.png");
        var first = Put("2026-10-14_17-04-00_Проверка_Сэнди-Шорс.png");
        _log.Set("2026-10-14_17-04-00_Проверка_Сэнди-Шорс.png", "телефон открыт вне назначенного дежурства");
        var vm = Vm();
        Assert.Equal(first, vm.CurrentPath);
        Assert.Equal("1 из 2", vm.CounterText);
        Assert.Contains("телефон", vm.ReasonText);
        Assert.Contains("17:04:00", vm.TimeText);
        Assert.Equal("Сэнди-Шорс", vm.PlaceText);
        vm.NextCommand.Execute(null);
        Assert.Equal("2 из 2", vm.CounterText);
        Assert.Contains("Причина не сохранена", vm.ReasonText);
    }

    [Fact]
    public void Action_button_moves_file_to_rank_action_place_and_advances()
    {
        var a = Put("2026-10-14_17-04-00_Проверка_Город.png");
        Put("2026-10-14_17-10-00_Проверка_Город.png");
        _log.Set(Path.GetFileName(a), "нет плашки действия");
        var vm = Vm();
        int changed = 0; vm.Changed += () => changed++;
        vm.Assign(ActionKind.Pill);
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(Path.Combine(_s.RootFolder, "12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_17-04-00_Таблетка_Город.png")));
        Assert.Null(_log.Get(Path.GetFileName(a)));
        Assert.Equal("1 из 1", vm.CounterText);
        Assert.Equal(1, changed);
        Assert.True(vm.CanUndo);
    }

    [Fact]
    public void Pmp_goes_to_shift_and_outskirts_automatically()
    {
        Put("2026-10-14_23-30-00_Проверка_Палето-Бэй.png");
        var vm = Vm();
        vm.AssignByNumber(3);            // третье действие — ПМП
        Assert.True(File.Exists(Path.Combine(_s.RootFolder, "12.10_18.10", "Ранг_07", "ПМП", "Ночь", "Загород", "2026-10-14_23-30-00_ПМП_Палето-Бэй.png")));
        Assert.True(vm.IsEmpty);
        Assert.Equal("Кадров нет", vm.CounterText);
    }

    [Fact]
    public void Delete_sends_to_trash_and_never_touches_other_files()
    {
        var a = Put("2026-10-14_17-04-00_Проверка_Город.png");
        var b = Put("2026-10-14_17-10-00_Проверка_Город.png");
        var vm = Vm();
        vm.DeleteCommand.Execute(null);
        Assert.Single(_trashed);
        Assert.Equal(a, _trashed[0]);
        Assert.True(File.Exists(b));
        Assert.Equal(b, vm.CurrentPath);
    }

    [Fact]
    public void Undo_returns_file_to_review_and_selects_it()
    {
        var a = Put("2026-10-14_17-04-00_Проверка_Город.png");
        var vm = Vm();
        vm.Assign(ActionKind.Vaccine);
        Assert.True(vm.IsEmpty);
        vm.UndoCommand.Execute(null);
        Assert.True(File.Exists(a));
        Assert.Equal(a, vm.CurrentPath);
        Assert.False(vm.CanUndo);
        vm.UndoCommand.Execute(null);
        Assert.Contains("Отменять нечего", vm.Status);
    }

    [Fact]
    public void Custom_actions_appear_as_buttons_with_numbers()
    {
        _s.Actions.Add(new ActionDef { Id = "Quiz", Folder = "Допросы", Label = "Допрос" });
        var vm = Vm();
        Assert.Equal(5, vm.Actions.Count);
        Assert.Equal("5  Допрос", vm.Actions[4].Caption);
        Put("2026-10-14_17-04-00_Проверка_Город.png");
        vm.Reload(null);
        vm.AssignByNumber(5);
        Assert.True(File.Exists(Path.Combine(_s.RootFolder, "12.10_18.10", "Ранг_07", "Допросы", "Город", "2026-10-14_17-04-00_Допрос_Город.png")));
    }

    [Fact]
    public void Empty_review_does_nothing_without_errors()
    {
        var vm = Vm();
        Assert.True(vm.IsEmpty);
        vm.Assign(ActionKind.Pill); vm.DeleteCommand.Execute(null); vm.NextCommand.Execute(null); vm.PrevCommand.Execute(null);
        Assert.Null(vm.CurrentPath);
    }
}
