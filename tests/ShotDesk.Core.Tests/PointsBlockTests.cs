using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Блок баллов в главном окне: те же числа, что в отчёте, и аккуратное поведение при выключении.</summary>
public class PointsBlockTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_pts_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly DateTime _now = DateTime.Parse("2026-11-25 20:00:00");
    public PointsBlockTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7, Department = Department.HAD };
        _s.EnsureDepartmentProfiles();
        Directory.CreateDirectory(_s.RootFolder);
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class NullTrash : ITrash { public void Delete(string path) { File.Delete(path); } }

    MainViewModel Vm(AppState? st = null) => new(_s, st ?? new AppState(), new MoveService(_s, Path.Combine(_dir, "j.json")), new NullTrash(), null,
        Path.Combine(_dir, "set.json"), Path.Combine(_dir, "state.json"), _now, new ScheduleStore(Path.Combine(_dir, "sch.json"), _s));

    [Fact]
    public void Summary_matches_the_report_total_and_lists_pending_norm_items()
    {
        var st = new AppState();
        var schedule = new ScheduleStore(Path.Combine(_dir, "sch.json"), _s);
        var sum = PointsSummary.Compute(_s, st, schedule, _now);
        var week = TimeRules.WeekFolder(_now, st.ForcedMonday);
        var rep = WeekReportBuilder.Build(_s, PointTable.ForDepartment(_s)!, week, schedule.Data, st, _now);
        Assert.Equal(rep.Total, sum.Total);
        Assert.Equal(rep.Checklist.Count, sum.Checklist.Count);
        Assert.Equal(week, sum.Week);
        Assert.Equal("HAD", sum.DepartmentCode);
        Assert.False(sum.NormDone);                       // на пустой неделе норма не выполнена
        Assert.True(sum.Pending.Count <= PointsSummary.MaxPending);
        Assert.Equal(sum.Checklist.Count(c => !c.Done) - sum.Pending.Count, sum.MorePending);
    }

    [Fact]
    public void Block_shows_after_refresh_and_hides_when_switched_off()
    {
        var vm = Vm();
        vm.Refresh();
        Assert.True(vm.ShowPointsBlock);
        Assert.Equal("БАЛЛЫ · HAD", vm.PointsTitle);
        Assert.StartsWith("Норма:", vm.PointsNormText);
        Assert.True(vm.PointsRows.Count > 0);
        Assert.Equal("и ещё", string.Join(" ", vm.PointsRows.Last().Title.Split(' ').Take(2)));
        _s.ShowPointsBlock = false;
        vm.Refresh();
        Assert.False(vm.ShowPointsBlock);
        Assert.Empty(vm.PointsRows);
    }

    [Fact]
    public void Collapse_is_remembered_in_settings_and_keeps_total_visible()
    {
        var vm = Vm();
        vm.Refresh();
        Assert.True(vm.PointsExpanded);
        vm.TogglePointsCommand.Execute(null);
        Assert.False(vm.PointsExpanded);
        Assert.True(vm.ShowPointsBlock);                  // итог и цель остаются
        Assert.True(_s.PointsBlockCollapsed);
        var vm2 = Vm(); vm2.Refresh();                    // после перезапуска остаётся свёрнутым
        Assert.False(vm2.PointsExpanded);
        Assert.Equal("▾", vm2.PointsCollapseGlyph);
    }

    [Fact]
    public void Failing_calculation_keeps_previous_value()
    {
        var vm = Vm();
        vm.Refresh();
        var before = vm.PointsTotalText;
        _s.RootFolder = "\0bad";                           // расчёт может падать на кривом пути — окно не должно ломаться
        vm.RecomputePoints();
        Assert.Equal(before, vm.PointsTotalText);
    }

    [Fact]
    public void Block_follows_week_switch_and_timer_without_new_shots()
    {
        var vm = Vm();
        vm.Refresh();
        var week = vm.Points!.Week;
        vm.Confirm = _ => true;
        vm.NewWeekCommand.Execute(null);                  // «Новая неделя» досрочно: баллы считаются уже по новой неделе
        Assert.NotEqual(week, vm.Points!.Week);
        Assert.Equal("0", vm.PointsTotalText);
        vm.NewWeekCommand.Execute(null);                  // вернуть текущую
        Assert.Equal(week, vm.Points!.Week);

        _s.WeeklyPointsGoal = 777;                        // правка настроек подхватывается таймером (каждые 30 с)
        vm.Tick(DateTime.Parse("2026-11-25 20:00:30"));
        Assert.Contains("777", vm.PointsGoalText);
    }
}
