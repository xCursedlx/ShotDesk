using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Групповые действия над несколькими выделенными кадрами: один вопрос, общая отмена.</summary>
public class GroupActionsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_grp_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly DateTime _now = DateTime.Parse("2026-10-14 18:49:00");
    readonly MoveService _mover;
    public GroupActionsTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
        _mover = new MoveService(_s, Path.Combine(_dir, "j.json"));
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class NullTrash : ITrash { public void Delete(string path) { File.Delete(path); } }

    MainViewModel Vm() => new(_s, new AppState(), _mover, new NullTrash(), null,
        Path.Combine(_dir, "set.json"), Path.Combine(_dir, "state.json"), _now, new ScheduleStore(Path.Combine(_dir, "sch.json"), _s));

    string Put(string name)
    {
        var p = Path.Combine(_s.RootFolder, "12.10_18.10", "На проверку", name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[] { 1 });
        return p;
    }

    [Fact]
    public void Move_to_folder_moves_all_selected_after_one_question_and_undo_returns_all()
    {
        Put("2026-10-14_17-04-00_Проверка_Город.png");
        Put("2026-10-14_17-05-00_Проверка_Город.png");
        Put("2026-10-14_17-06-00_Проверка_Город.png");
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, "Документы"));
        var vm = Vm();
        vm.Refresh();
        vm.SelectedRow = vm.Rows.First(r => r.IsReview && r.Name == "На проверку");
        var asked = new List<string>(); vm.Confirm = t => { asked.Add(t); return true; };
        vm.PickFolder = (_, _) => "Документы";
        vm.SetSelectedFiles(vm.Files.Take(2).ToList());
        Assert.Equal("Перенести (2)", vm.TransferText);
        Assert.Equal("ДЕЙСТВИЯ С КАДРАМИ: 2", vm.ActionsTitle);
        vm.MoveToFolderCommand.Execute(null);
        Assert.Single(asked);
        Assert.Contains("2 кадра", asked[0]);
        Assert.Contains("Документы", asked[0]);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_s.RootFolder, "Документы")).Length);
        Assert.Contains("Ctrl+Z", vm.StatusText);
        Assert.Contains("2 кадра", vm.UndoText);                  // отмена вернёт группу целиком
        vm.UndoCommand.Execute(null);
        Assert.Empty(Directory.GetFiles(Path.Combine(_s.RootFolder, "Документы")));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(_s.RootFolder, "12.10_18.10", "На проверку")).Length);
    }

    [Fact]
    public void Group_move_is_cancelled_without_changes_when_not_confirmed()
    {
        Put("2026-10-14_17-04-00_Проверка_Город.png");
        Put("2026-10-14_17-05-00_Проверка_Город.png");
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, "Документы"));
        var vm = Vm();
        vm.Refresh();
        vm.SelectedRow = vm.Rows.First(r => r.IsReview && r.Name == "На проверку");
        vm.Confirm = _ => false;
        vm.PickFolder = (_, _) => "Документы";
        vm.SetSelectedFiles(vm.Files.ToList());
        vm.MoveToFolderCommand.Execute(null);
        Assert.Empty(Directory.GetFiles(Path.Combine(_s.RootFolder, "Документы")));
        Assert.Equal("Перенос отменён.", vm.StatusText);
    }

    [Fact]
    public void Group_to_briefing_uses_one_briefing_for_all_and_warns_about_frames_outside()
    {
        var st = new ScheduleStore(Path.Combine(_dir, "sch.json"), _s);
        var b = st.AddBriefing(DateTime.Parse("2026-10-14 17:00:00"), 30);
        var inside = Put("2026-10-14_17-10-00_Проверка_Город.png");
        var outside = Put("2026-10-14_18-30-00_Проверка_Город.png");
        var vm = new MainViewModel(_s, new AppState(), new MoveService(_s, Path.Combine(_dir, "j2.json"), st), new NullTrash(), null,
            Path.Combine(_dir, "set.json"), Path.Combine(_dir, "state.json"), _now, st);
        vm.Refresh();
        vm.SelectedRow = vm.Rows.First(r => r.IsReview && r.Name == "На проверку");
        var asked = new List<string>(); vm.Confirm = t => { asked.Add(t); return true; };
        vm.PickBriefing = list => list[0];
        vm.SetSelectedFiles(vm.Files.ToList());
        vm.MoveToBriefingCommand.Execute(null);
        Assert.Single(asked);
        Assert.Contains(b.Name, asked[0]);
        Assert.Contains("не во время этого брифинга: 1", asked[0]);
        var dir = Path.Combine(_s.RootFolder, b.Week, _s.BriefingFolderIn(b.Week), b.Name);
        Assert.Equal(2, Directory.GetFiles(dir).Length);
    }

    [Fact]
    public void Group_return_to_review_moves_every_selected_frame()
    {
        var a = Path.Combine(_s.RootFolder, "12.10_18.10", "Документы", "2026-10-14_17-04-00_Вакцина_Город.png");
        Directory.CreateDirectory(Path.GetDirectoryName(a)!);
        File.WriteAllBytes(a, new byte[] { 1 });
        var c = Path.Combine(_s.RootFolder, "12.10_18.10", "Документы", "2026-10-14_17-05-00_Вакцина_Город.png");
        File.WriteAllBytes(c, new byte[] { 1 });
        var vm = Vm();
        vm.Refresh();
        vm.SelectedRow = vm.Rows.First(r => r.Name == "Документы");
        var asked = new List<string>(); vm.Confirm = t => { asked.Add(t); return true; };
        vm.SetSelectedFiles(vm.Files.ToList());
        vm.ReturnToReviewCommand.Execute(null);
        Assert.Single(asked);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_s.RootFolder, "12.10_18.10", "На проверку")).Length);
    }

    [Fact]
    public void Undo_of_single_move_still_returns_one_frame()
    {
        var p = Put("2026-10-14_17-04-00_Проверка_Город.png");
        Put("2026-10-14_17-05-00_Проверка_Город.png");
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, "Документы"));
        var plan1 = _mover.PlanToFolder(p, "Документы");
        _mover.Execute(plan1);
        Assert.Equal(1, _mover.PeekUndoCount());
        _mover.UndoLast();
        Assert.Equal(1, _mover.LastUndoCount);
        Assert.True(File.Exists(p));
    }

    [Fact]
    public void Transfer_panel_in_group_mode_moves_every_frame_and_asks_once()
    {
        var st = new ScheduleStore(Path.Combine(_dir, "sch3.json"), _s);
        var b = st.AddBriefing(DateTime.Parse("2026-10-14 17:00:00"), 30);
        var a1 = Put("2026-10-14_17-04-00_Проверка_Город.png");
        var a2 = Put("2026-10-14_17-05-00_Проверка_Город.png");
        var mover = new MoveService(_s, Path.Combine(_dir, "j3.json"), st);
        var vm = new TransferVM(mover, _s, a1, new MoveDraft("12.10_18.10", 7, null, Place.City, null),
            new Dictionary<string, string>(), new[] { "12.10_18.10" }, new[] { a1, a2 });
        Assert.True(vm.IsGroup);
        Assert.Equal("2 кадра", vm.FileName);
        vm.Target = TransferTarget.Briefing;
        vm.SelectedBriefing = b.Name;
        var asked = new List<string>(); vm.ConfirmGroup = q => { asked.Add(q); return true; };
        string? closed = "x"; vm.Closed += d => closed = d;
        vm.ApplyCommand.Execute(null);
        Assert.Single(asked);
        Assert.Equal(2, vm.GroupMoved);
        Assert.NotNull(closed);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_s.RootFolder, b.Week, _s.BriefingFolderIn(b.Week), b.Name)).Length);
        Assert.Equal(2, mover.PeekUndoCount());
    }
}
