using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class LibraryTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_lib_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public LibraryTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root, Rank = 7 }; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string Put(string rel, byte[]? data = null, DateTime? utc = null)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, data ?? new byte[] { 1 });
        if (utc != null) File.SetLastWriteTimeUtc(p, utc.Value);
        return p;
    }
    MoveService Mover() => new(_s, Path.Combine(_root, "_journal.json"));

    [Fact]
    public void Meta_Is_Read_From_Path_And_Name()
    {
        var p = Put(Path.Combine("12.10_18.10", "Ранг_07", "ПМП", "Ночь", "Загород", "2026-10-15_22-22-00_ПМП_Палето-Бэй.png"));
        var m = ShotMetaReader.Read(_root, p, _s);
        Assert.Equal(ShotKind.Action, m.Kind);
        Assert.Equal("12.10_18.10", m.Week);
        Assert.Equal(7, m.Rank);
        Assert.Equal(ActionKind.Pmp, m.Action);
        Assert.Equal(Shift.Night, m.FolderShift);
        Assert.Equal(Place.Paleto, m.Place);
        Assert.Equal(new DateTime(2026, 10, 15, 22, 22, 0), m.Time);
    }

    [Fact]
    public void Review_And_Duty_Files_Are_Recognized()
    {
        var r = Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_18-49-00_Проверка_Город.png"));
        var d = Put(Path.Combine("05.10_11.10", "Дежурства", "Дежурство_10.10_16-50", "2026-10-10_16-51-00_Дежурство_Город.png"));
        Assert.Equal(ShotKind.Review, ShotMetaReader.Read(_root, r, _s).Kind);
        var md = ShotMetaReader.Read(_root, d, _s);
        Assert.Equal(ShotKind.Duty, md.Kind);
        Assert.Equal("Дежурство_10.10_16-50", md.SubFolder);
    }

    [Fact]
    public void Tree_Counts_Include_Nested_And_Review_Is_Flagged()
    {
        Put(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_18-49-00_Таблетка_Город.png"));
        Put(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_18-50-00_Таблетка_Город.png"));
        Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_18-51-00_Проверка_Город.png"));
        Put(Path.Combine("05.10_11.10", "На проверку", "2026-10-10_18-14-00_Проверка_Город.png"));
        var tree = LibraryScanner.Scan(_root, _s);
        Assert.Equal(4, tree.Count);
        Assert.Equal("12.10_18.10", tree.Children[0].Name);        // свежая неделя сверху
        Assert.Equal(3, tree.Children[0].Count);
        Assert.Equal(2, LibraryScanner.ReviewFiles(_root, _s).Count);
        Assert.Contains(tree.Children[0].Children, c => c.IsReview);
    }

    [Fact]
    public void Tree_sorts_by_real_date_across_month_and_year_boundaries()
    {
        foreach (var n in new[] { "03.12_13-17", "30.11_17-08", "01.12_20-10", "02.12_12-28", "01.12_13-56" })
        {
            var dt = n.Substring(0, 5);
            Put(Path.Combine("30.11_06.12", "Прогулы", "Прогулы_" + n, $"2026-{dt.Substring(3, 2)}-{dt.Substring(0, 2)}_12-00-00_Прогул_Город.png"));
        }
        Put(Path.Combine("28.12_03.01", "На проверку", "2026-12-29_12-00-00_Проверка_Город.png"));
        Put(Path.Combine("04.01_10.01", "На проверку", "2027-01-05_12-00-00_Проверка_Город.png"));
        var tree = LibraryScanner.Scan(_root, _s);
        Assert.Equal(new[] { "04.01_10.01", "28.12_03.01", "30.11_06.12" }, tree.Children.Select(c => c.Name).ToArray());
        var walks = tree.Children[2].Children.Single(c => c.Name == "Прогулы").Children.Select(c => c.Name).ToArray();
        Assert.Equal(new[] { "Прогулы_30.11_17-08", "Прогулы_01.12_13-56", "Прогулы_01.12_20-10", "Прогулы_02.12_12-28", "Прогулы_03.12_13-17" }, walks);
    }

    [Fact]
    public void Week_title_has_year_and_old_briefing_folder_is_still_understood()
    {
        var old = Put(Path.Combine("28.12_03.01", "Бриффинги", "Бриффинг_29.12_13-00", "2026-12-29_13-00-00_Бриффинг_Город.png"));
        Assert.Equal("28.12.2026–03.01.2027", LibraryScanner.WeekTitle(Path.Combine(_root, "28.12_03.01")));
        Assert.Equal(ShotKind.Briefing, ShotMetaReader.Read(_root, old, _s).Kind);
        Assert.Equal("Бриффинги", _s.BriefingFolderIn("28.12_03.01"));
        Assert.Equal("Брифинги", _s.BriefingFolderIn("04.01_10.01"));
        Assert.True(_s.IsBriefingFolder("Бриффинги") && _s.IsBriefingFolder("Брифинги"));
    }

    [Fact]
    public void Suggest_Uses_Folder_Name_And_Time_And_Says_Where_From()
    {
        var p = Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Сэнди-Шорс.png"));
        var sg = Mover().Suggest(p);
        Assert.Equal("12.10_18.10", sg.Draft.Week);
        Assert.Equal(7, sg.Draft.Rank);                              // из настроек
        Assert.Null(sg.Draft.Action);                                // действие не определено
        Assert.Equal(Place.SandyShores, sg.Draft.Place);
        Assert.Equal(Shift.Day, sg.Draft.Shift);                     // 17:04 — день
        Assert.Equal("из папки", sg.Origins["Неделя"]);
        Assert.Equal("из настроек", sg.Origins["Ранг"]);
        Assert.Contains("выберите", sg.Origins["Действие"]);
    }

    [Fact]
    public void Plan_Requires_Action_And_Pmp_Outskirts_Note()
    {
        var p = Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Сэнди-Шорс.png"));
        var mv = Mover();
        var bad = mv.Plan(p, new MoveDraft("12.10_18.10", 7, null, Place.SandyShores, null));
        Assert.False(bad.CanMove);

        var ok = mv.Plan(p, new MoveDraft("12.10_18.10", 7, ActionKind.Pmp, Place.SandyShores, Shift.Day));
        Assert.True(ok.CanMove);
        Assert.EndsWith(Path.Combine("12.10_18.10", "Ранг_07", "ПМП", "День", "Загород", "2026-10-14_17-04-00_ПМП_Сэнди-Шорс.png"), ok.DestPath!);
        Assert.Single(ok.Notes);
    }

    [Fact]
    public void Plan_For_Pill_Ignores_Shift_With_Explanation()
    {
        var p = Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Город.png"));
        var plan = Mover().Plan(p, new MoveDraft("12.10_18.10", 7, ActionKind.Pill, Place.City, Shift.Night));
        Assert.True(plan.CanMove);
        Assert.EndsWith(Path.Combine("Таблетки", "Город", "2026-10-14_17-04-00_Таблетка_Город.png"), plan.DestPath!);
        Assert.Single(plan.Notes);
    }

    [Fact]
    public void Move_Then_Undo_Restores_File()
    {
        var p = Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Город.png"), new byte[] { 5, 6 });
        var mv = Mover();
        var plan = mv.Plan(p, new MoveDraft("12.10_18.10", 7, ActionKind.Vaccine, Place.City, null));
        var dest = mv.Execute(plan);
        Assert.True(File.Exists(dest));
        Assert.False(File.Exists(p));
        var back = mv.UndoLast();
        Assert.Equal(p, back);
        Assert.True(File.Exists(p));
        Assert.False(File.Exists(dest));
        Assert.Null(mv.UndoLast());                                  // отменять больше нечего
    }

    [Fact]
    public void Move_Does_Not_Overwrite_Existing_File()
    {
        var a = Put(Path.Combine("12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Город.png"), new byte[] { 1 });
        var occupied = Put(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_17-04-00_Таблетка_Город.png"), new byte[] { 9 });
        var mv = Mover();
        var dest = mv.Execute(mv.Plan(a, new MoveDraft("12.10_18.10", 7, ActionKind.Pill, Place.City, null)));
        Assert.NotEqual(occupied, dest);
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(occupied));
    }

    [Fact]
    public void Duplicates_Are_Found_By_Content_But_Duty_Copies_Are_Ignored()
    {
        Put(Path.Combine("w", "Ранг_07", "Таблетки", "Город", "a.png"), new byte[] { 1, 2, 3 });
        Put(Path.Combine("w", "На проверку", "b.png"), new byte[] { 1, 2, 3 });
        Put(Path.Combine("w", "Дежурства", "Дежурство_1", "c.png"), new byte[] { 1, 2, 3 });
        Put(Path.Combine("w", "На проверку", "d.png"), new byte[] { 4, 4, 4 });
        var groups = DuplicateFinder.Find(_root, _s);
        Assert.Single(groups);
        Assert.Equal(2, groups[0].Count);
    }

    sealed class Fake : IRecognizer
    {
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default) =>
            Task.FromResult(new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false));
    }

    [Fact]
    public async Task Import_Uses_File_Time_Plus_Three_Hours_And_Skips_Already_Imported()
    {
        var src = Path.Combine(_root, "_old"); Directory.CreateDirectory(src);
        // 15:48 UTC в субботу 03.10 = 18:48 МСК -> неделя 28.09_04.10
        Put(Path.Combine("_old", "x.png"), new byte[] { 7, 7 }, new DateTime(2026, 10, 3, 15, 48, 0, DateTimeKind.Utc));
        var pipe = new ShotPipeline(_s, new AppState(), new Fake());
        var imp = new ImportService(pipe, Path.Combine(_root, "_hashes.json"));

        var r1 = await imp.ImportAsync(src, Place.City, false);
        Assert.Equal(1, r1.Placed);
        var placed = Directory.GetFiles(Path.Combine(_root, "28.09_04.10"), "*.png", SearchOption.AllDirectories);
        Assert.Single(placed);
        Assert.Contains("2026-10-03_18-48-00", placed[0]);

        var r2 = await imp.ImportAsync(src, Place.City, false);
        Assert.Equal(1, r2.Skipped);
        Assert.Equal(0, r2.Placed);
    }
}
