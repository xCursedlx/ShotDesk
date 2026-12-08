using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class AuditTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_audit_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly List<string> _trashed = new();
    const string Week = "26.10_01.11";

    sealed class FakeTrash : ITrash
    {
        readonly List<string> _l; public FakeTrash(List<string> l) { _l = l; }
        public void Delete(string path) { _l.Add(path); File.Delete(path); }
    }

    public AuditTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 9 };
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string Put(string rel)
    {
        var p = Path.Combine(_s.RootFolder, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[] { 1, 2, 3 });
        return p;
    }

    ActionKind Pmp => _s.Actions.First(a => a.Label == "ПМП").Kind;
    string ActionDir(ActionKind k, DateTime t) =>
        new PlacementPlanner(_s).ActionDirectory(Week, k, 9, Place.City, TimeRules.ShiftOf(t, _s));

    [Fact]
    public void Scan_finds_duplicates_and_keeps_the_action_named_file()
    {
        var keep = Put(Path.Combine(Week, _s.BriefingFolder, "Б1", "2026-10-28_13-58-21_ПМП_Город.png"));
        var extra = Put(Path.Combine(Week, _s.BriefingFolder, "Б1", "2026-10-28_13-58-21_Проверка_Город.png"));
        Put(Path.Combine(Week, _s.BriefingFolder, "Б1", "2026-10-28_13-59-00_Проверка_Город.png"));   // другой кадр

        var r = new LibraryAudit(_s, new FakeTrash(_trashed)).Scan();
        var d = Assert.Single(r.Duplicates);
        Assert.Equal(keep, d.Keep);
        Assert.Equal(new[] { extra }, d.Extra.ToArray());
        Assert.Equal(1, r.ExtraCount);
    }

    [Fact]
    public void Scan_finds_briefing_shots_missing_from_action_folder_and_fix_copies_them()
    {
        var t = new DateTime(2026, 10, 28, 13, 58, 21);
        var src = Put(Path.Combine(Week, _s.BriefingFolder, "Б1", "2026-10-28_13-58-21_ПМП_Город.png"));
        Put(Path.Combine(Week, _s.BriefingFolder, "Б1", "2026-10-28_14-10-00_Проверка_Город.png"));   // действие не определить
        var a = new LibraryAudit(_s, new FakeTrash(_trashed));

        var r = a.Scan();
        var m = Assert.Single(r.Missing);
        Assert.Equal(src, m.Source);
        Assert.Equal(0, r.Undetermined);                    // кадр без действия в брифинге — норма
        Assert.StartsWith(Path.Combine(_s.RootFolder, ActionDir(Pmp, t)), m.Target);

        var (trashed, copied) = a.Fix(r);
        Assert.Equal(0, trashed);
        Assert.Equal(1, copied);
        Assert.True(File.Exists(m.Target));
        Assert.True(File.Exists(src));                      // брифинг остаётся как был
        Assert.True(a.Scan().IsClean);                      // повторная проверка чистая
    }

    [Fact]
    public void Shot_already_in_action_folder_is_not_reported_and_fix_trashes_only_extra()
    {
        var t = new DateTime(2026, 10, 28, 13, 58, 21);
        Put(Path.Combine(ActionDir(Pmp, t), "2026-10-28_13-58-21_ПМП_Город.png"));
        Put(Path.Combine(Week, _s.DutyFolder, "Д1", "2026-10-28_13-58-21_ПМП_Город.png"));
        var extra = Put(Path.Combine(Week, _s.DutyFolder, "Д1", "2026-10-28_13-58-21_ПМП_Город_2.png"));
        var a = new LibraryAudit(_s, new FakeTrash(_trashed));

        var r = a.Scan();
        Assert.Empty(r.Missing);
        Assert.Equal(1, r.ExtraCount);
        var (trashed, copied) = a.Fix(r);
        Assert.Equal(1, trashed);
        Assert.Equal(0, copied);
        Assert.Equal(new[] { extra }, _trashed.ToArray());
    }

    [Fact]
    public void Shot_returned_to_review_is_not_restored_to_action_folder()
    {
        // ПМП → «На проверку»: в брифинге осталась копия с именем действия, а в папке ПМП кадра уже нет
        Put(Path.Combine(Week, _s.BriefingFolder, "Б1", "2026-10-28_13-58-21_ПМП_Город.png"));
        Put(Path.Combine(Week, _s.ReviewFolder, "2026-10-28_13-58-21_Проверка_Город.png"));
        var a = new LibraryAudit(_s, new FakeTrash(_trashed));
        var r = a.Scan();
        Assert.Empty(r.Missing);
        Assert.Equal(1, r.MovedAway);
        Assert.True(r.IsClean);
    }

    [Fact]
    public void Move_into_folder_with_same_shot_asks_and_replaces_or_cancels()
    {
        var mover = new MoveService(_s, Path.Combine(_dir, "j.json"));
        var existing = Put(Path.Combine(Week, "Документы", "2026-10-28_13-58-21_ПМП_Город.png"));
        var src = Put(Path.Combine(Week, _s.ReviewFolder, "2026-10-28_13-58-21_Проверка_Город.png"));
        var plan = mover.PlanToFolder(src, "Документы");
        // папка «Документы» в корне, а не в неделе: подставим цель вручную
        plan = new MovePlan(src, Path.Combine(Path.GetDirectoryName(existing)!, "2026-10-28_13-58-21_Проверка_Город.png"), Array.Empty<string>(), null);
        Assert.Equal(existing, mover.FindDuplicate(plan));

        var trash = new FakeTrash(_trashed);
        Assert.False(DuplicateGuard.Resolve(mover, trash, plan, _ => false, out var msg));
        Assert.StartsWith("Перенос отменён", msg);
        Assert.True(File.Exists(existing));

        Assert.True(DuplicateGuard.Resolve(mover, trash, plan, _ => true, out _));
        Assert.Equal(new[] { existing }, _trashed.ToArray());
        Assert.Null(mover.FindDuplicate(plan));
    }

    [Fact]
    public void Replacing_action_named_briefing_copy_warns_when_action_folder_lacks_it()
    {
        var mover = new MoveService(_s, Path.Combine(_dir, "j.json"));
        Put(Path.Combine(Week, _s.BriefingFolder, "Б1", "2026-10-28_13-58-21_ПМП_Город.png"));
        var src = Put(Path.Combine(Week, _s.ReviewFolder, "2026-10-28_13-58-21_Проверка_Город.png"));
        var plan = new MovePlan(src, Path.Combine(_s.RootFolder, Week, _s.BriefingFolder, "Б1", "2026-10-28_13-58-21_Проверка_Город.png"), Array.Empty<string>(), null);
        string asked = "";
        DuplicateGuard.Resolve(mover, new FakeTrash(_trashed), plan, q => { asked = q; return false; }, out _);
        Assert.True(asked.Contains("как «ПМП»") && asked.Contains("его нет"), asked);

        // кадр есть и в папке ПМП: обычный вопрос без предупреждения
        var t = new DateTime(2026, 10, 28, 13, 58, 21);
        Put(Path.Combine(ActionDir(Pmp, t), "2026-10-28_13-58-21_ПМП_Город.png"));
        asked = "";
        DuplicateGuard.Resolve(mover, new FakeTrash(_trashed), plan, q => { asked = q; return false; }, out _);
        Assert.True(asked.StartsWith("Заменить кадр в папке?") && !asked.Contains("без действия"), asked);
    }

    [Fact]
    public void Audit_lists_names_of_shots_moved_away()
    {
        Put(Path.Combine(Week, _s.BriefingFolder, "Б1", "2026-10-28_13-58-21_ПМП_Город.png"));
        Put(Path.Combine(Week, _s.ReviewFolder, "2026-10-28_13-58-21_Проверка_Город.png"));
        var r = new LibraryAudit(_s, new FakeTrash(_trashed)).Scan();
        Assert.Contains("2026-10-28_13-58-21_ПМП_Город.png", r.Summary());
    }

    [Fact]
    public void Briefing_shots_without_action_are_normal_and_not_reported()
    {
        // скриншоты с телефоном и бодикамерой во время брифинга: действия нет, так и задумано
        Put(Path.Combine(Week, _s.BriefingFolder, "Б1", "2026-10-28_13-58-21_Проверка_Город.png"));
        var r = new LibraryAudit(_s, new FakeTrash(_trashed)).Scan();
        Assert.Equal(0, r.Undetermined);
        Assert.Empty(r.Missing);
        Assert.True(r.IsClean);
    }

    [Fact]
    public void Shots_that_went_through_review_can_be_returned_to_action_folder_on_request()
    {
        var mover = new MoveService(_s, Path.Combine(_dir, "j.json"));
        var t = new DateTime(2026, 10, 28, 13, 58, 21);
        var inPmp = Put(Path.Combine(ActionDir(Pmp, t), "2026-10-28_13-58-21_ПМП_Город.png"));
        var inReview = mover.Execute(mover.PlanReturnToReview(inPmp));              // ПМП → «На проверку»
        var inBriefing = Path.Combine(_s.RootFolder, Week, _s.BriefingFolder, "Б1", Path.GetFileName(inReview));
        Directory.CreateDirectory(Path.GetDirectoryName(inBriefing)!);
        File.Move(inReview, inBriefing);                                             // → брифинг

        var a = new LibraryAudit(_s, new FakeTrash(_trashed));
        var r = a.Scan();
        var ret = Assert.Single(r.Returnable);
        Assert.Empty(r.Missing);                                                     // сами не возвращаем
        Assert.Equal(Path.Combine(_s.RootFolder, ActionDir(Pmp, t), "2026-10-28_13-58-21_ПМП_Город.png"), ret.Target);

        a.Fix(r);                                                                    // обычное исправление его не трогает
        Assert.False(File.Exists(ret.Target));
        var (_, copied) = a.Fix(r, restoreReviewed: true);
        Assert.Equal(1, copied);
        Assert.True(File.Exists(ret.Target));
        Assert.True(File.Exists(inBriefing));
        Assert.Empty(a.Scan().Returnable);
    }

    [Fact]
    public void Return_to_review_keeps_action_in_name_and_audit_reports_it_with_old_action()
    {
        var mover = new MoveService(_s, Path.Combine(_dir, "j.json"));
        var t = new DateTime(2026, 10, 28, 13, 58, 21);
        var inPmp = Put(Path.Combine(ActionDir(Pmp, t), "2026-10-28_13-58-21_ПМП_Город.png"));
        var plan = mover.PlanReturnToReview(inPmp);
        Assert.Equal("2026-10-28_13-58-21_ПМП_Город_Проверка.png", Path.GetFileName(plan.DestPath!));
        var inReview = mover.Execute(plan);
        Assert.True(File.Exists(inReview));
        Assert.Null(mover.PlanReturnToReview(Put(Path.Combine(Week, _s.BriefingFolder, "Б1", "x", "2026-10-28_14-00-00_ПМП_Город_Проверка.png"))).Error);
        // из брифинга в проверку повторно суффикс не удваивается
        var again = mover.PlanReturnToReview(Path.Combine(_s.RootFolder, Week, _s.BriefingFolder, "Б1", "x", "2026-10-28_14-00-00_ПМП_Город_Проверка.png"));
        Assert.Equal("2026-10-28_14-00-00_ПМП_Город_Проверка.png", Path.GetFileName(again.DestPath!));

        // потом кадр уходит из проверки в брифинг (имя сохраняется): аудит его не копирует в ПМП, а показывает с прежним действием
        File.Delete(Path.Combine(_s.RootFolder, Week, _s.BriefingFolder, "Б1", "x", "2026-10-28_14-00-00_ПМП_Город_Проверка.png"));
        var dest = Path.Combine(_s.RootFolder, Week, _s.BriefingFolder, "Б1", Path.GetFileName(inReview));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Move(inReview, dest);
        var r = new LibraryAudit(_s, new FakeTrash(_trashed)).Scan();
        Assert.Empty(r.Missing);
        Assert.Equal(1, r.Undetermined);
        Assert.Contains("(было «ПМП»)", r.Summary());
    }

    [Fact]
    public void No_duplicate_means_no_question()
    {
        var mover = new MoveService(_s, Path.Combine(_dir, "j.json"));
        var src = Put(Path.Combine(Week, _s.ReviewFolder, "2026-10-28_13-58-21_Проверка_Город.png"));
        Put(Path.Combine(Week, "Документы", "2026-10-28_14-00-00_ПМП_Город.png"));
        var plan = new MovePlan(src, Path.Combine(_s.RootFolder, Week, "Документы", "2026-10-28_13-58-21_Проверка_Город.png"), Array.Empty<string>(), null);
        bool asked = false;
        Assert.True(DuplicateGuard.Resolve(mover, new FakeTrash(_trashed), plan, _ => { asked = true; return true; }, out _));
        Assert.False(asked);
    }
}
