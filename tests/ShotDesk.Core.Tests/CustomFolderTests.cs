using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class CustomFolderTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_cf_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public CustomFolderTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string Put(params string[] parts)
    {
        var p = Path.Combine(new[] { _s.RootFolder }.Concat(parts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[] { 1 });
        return p;
    }

    MoveService Mover() => new(_s, Path.Combine(_dir, "journal.json"));

    [Fact]
    public void Folder_names_are_validated()
    {
        Assert.Null(CustomFolders.Validate("Документы", _s));
        Assert.NotNull(CustomFolders.Validate("  ", _s));
        Assert.NotNull(CustomFolders.Validate("a/b", _s));
        Assert.NotNull(CustomFolders.Validate("_data", _s));
        Assert.NotNull(CustomFolders.Validate("12.10_18.10", _s));
        Assert.NotNull(CustomFolders.Validate("На проверку", _s));
        Assert.NotNull(CustomFolders.Validate("в обработке", _s));
        Assert.NotNull(CustomFolders.Validate("Документы ", _s, new[] { "документы" }));
        Assert.NotNull(CustomFolders.Validate("Документы.", _s));
    }

    [Fact]
    public void Listing_skips_weeks_service_and_underscore_folders()
    {
        Put("12.10_18.10", "Ранг_07", "x.png");
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, "Документы"));
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, "Архив"));
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, "_data"));
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, "В обработке"));
        var list = CustomFolders.List(_s.RootFolder, _s);
        Assert.Equal(2, list.Count);
        Assert.Equal("Архив", list[0]);
        Assert.Equal("Документы", list[1]);
    }

    [Fact]
    public void Move_to_custom_folder_keeps_name_and_can_be_undone()
    {
        var src = Put("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Город.png");
        var mv = Mover();
        var plan = mv.PlanToFolder(src, "Документы");
        Assert.True(plan.CanMove);
        var dest = mv.Execute(plan);
        Assert.Equal(Path.Combine(_s.RootFolder, "Документы", "2026-10-14_17-04-00_Проверка_Город.png"), dest);
        Assert.False(File.Exists(src));
        Assert.NotNull(mv.UndoLast());
        Assert.True(File.Exists(src));
        Assert.False(mv.PlanToFolder(src, "a/b").CanMove);
    }

    [Fact]
    public void Return_to_review_from_action_folder_uses_same_week_and_review_name()
    {
        var src = Put("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_17-04-00_Таблетка_Город.png");
        var plan = Mover().PlanReturnToReview(src);
        Assert.True(plan.CanMove);
        Assert.Equal(Path.Combine(_s.RootFolder, "12.10_18.10", "На проверку", "2026-10-14_17-04-00_Таблетка_Город_Проверка.png"), plan.DestPath);
        Assert.False(Mover().PlanReturnToReview(plan.DestPath!).CanMove);   // уже в «На проверку»
    }

    [Fact]
    public void Return_to_review_from_custom_folder_goes_to_week_by_time()
    {
        var src = Put("Документы", "2026-10-14_17-04-00_Проверка_Город.png");
        var plan = Mover().PlanReturnToReview(src);
        Assert.True(plan.CanMove);
        Assert.Equal(Path.Combine(_s.RootFolder, "12.10_18.10", "На проверку"), Path.GetDirectoryName(plan.DestPath));
    }

    [Fact]
    public void Review_to_folder_command_moves_current_frame()
    {
        Put("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Город.png");
        var vm = new ReviewVM(_s, Mover(), new NoTrash(), new ReviewLog());
        vm.PickFolder = (_, _) => "Документы";
        vm.ToFolderCommand.Execute(null);
        Assert.True(vm.IsEmpty);
        Assert.True(File.Exists(Path.Combine(_s.RootFolder, "Документы", "2026-10-14_17-04-00_Проверка_Город.png")));
        vm.PickFolder = (_, _) => null;
        Put("12.10_18.10", "На проверку", "2026-10-14_18-00-00_Проверка_Город.png");
        vm.Reload(null);
        vm.ToFolderCommand.Execute(null);                       // отмена выбора — ничего не меняется
        Assert.Equal(1, vm.Total);
    }

    sealed class NoTrash : ITrash { public void Delete(string path) => File.Delete(path); }

    [Fact]
    public void File_in_custom_folder_has_no_week_and_can_be_suggested()
    {
        var src = Put("Документы", "2026-10-14_17-04-00_Проверка_Город.png");
        var m = ShotMetaReader.Read(_s.RootFolder, src, _s);
        Assert.Null(m.Week);
        var sg = Mover().Suggest(src);
        Assert.Equal("12.10_18.10", sg.Draft.Week);              // неделя по времени снимка, а не имя папки
    }
}
