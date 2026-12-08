using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class ReportVmTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_rvm_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    static readonly DateTime Now = DateTime.Parse("2026-10-15 20:00:00");
    string Week => TimeRules.WeekFolder(Now, null);
    public ReportVmTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    ReportVM Make(AppState? st = null) =>
        new(_s, st ?? new AppState(), Path.Combine(_dir, "state.json"), null, () => Now);

    [Fact]
    public void Current_week_is_first_and_selected()
    {
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, "05.10_11.10"));
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, "Документы"));
        var vm = Make();
        Assert.Equal(Week, vm.SelectedWeek);
        Assert.Equal(Week, vm.Weeks[0].Value);
        Assert.Contains("(текущая)", vm.Weeks[0].Label);
        Assert.Contains(vm.Weeks, w => w.Value == "05.10_11.10");
        Assert.DoesNotContain(vm.Weeks, w => w.Value == "Документы");
        Assert.True(vm.NoLines);
        Assert.Equal("0", vm.Total);
    }

    [Fact]
    public void Manual_inputs_change_total_and_are_saved()
    {
        var st = new AppState();
        var vm = Make(st);
        vm.SelectedProfile = PointTable.Senior;
        var promo = vm.Counters.First(c => c.Id == "promo");
        Assert.Equal(0, promo.Count);
        promo.Count = 3;
        vm.ManualSum = 20;
        Assert.Equal("65", vm.Total);
        Assert.Contains("ИТОГО: 65 баллов", vm.Text);
        Assert.True(File.Exists(Path.Combine(_dir, "state.json")));
        var back = AppState.Load(Path.Combine(_dir, "state.json"));
        Assert.Equal(3, back.GetManual(Week, "promo"));
        Assert.Equal(20, back.GetManual(Week, PointKeys.Manual));
    }

    [Fact]
    public void Switching_week_loads_that_weeks_inputs()
    {
        var st = new AppState();
        st.SetManual("05.10_11.10", PointKeys.Manual, 7);
        var vm = Make(st);
        Assert.Equal(0, vm.ManualSum);
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, "05.10_11.10"));
        var vm2 = Make(st);
        vm2.SelectedWeek = "05.10_11.10";
        Assert.Equal(7, vm2.ManualSum);
        Assert.Equal("7", vm2.Total);
    }

    [Fact]
    public void Review_note_and_negative_input()
    {
        var f = Path.Combine(_s.RootFolder, Week, "На проверку", "2026-10-14_17-09-00_Проверка_Город.png");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, new byte[] { 1 });
        var vm = Make();
        Assert.True(vm.HasReviewNote);
        vm.ManualSum = -5;
        Assert.Equal(0, vm.ManualSum);
    }

    [Fact]
    public void Points_editor_round_trips_and_validates()
    {
        var e = new PointsEditVM(_s);
        Assert.Equal(PointTable.Medium, e.ActiveName);
        var row = e.Selected!.Rows.First(r => r.Key == "briefing");
        row.Value = 12;
        e.Selected.Counters.Clear();
        e.AddCounterCommand.Execute(null);
        Assert.Single(e.Selected.Counters);
        var d = _s.Clone();
        e.Apply(d);
        Assert.Equal(12, d.PointProfiles.First(p => p.Name == PointTable.Medium).ValueOf("briefing"));
        Assert.Single(d.PointProfiles.First(p => p.Name == PointTable.Medium).Counters);
        row.Value = -1;
        Assert.NotNull(e.Validate());
    }

    [Fact]
    public void Duty_vm_keeps_place()
    {
        var sch = new ScheduleStore(Path.Combine(_dir, "schedule.json"), _s);
        var vm = new NewDutyVM(_s, sch, new AppState(), () => Now);
        Assert.Equal(Place.City, vm.SelectedPlace);
        Assert.Equal(3, vm.Places.Count);
        vm.SelectedPlace = Place.Paleto;
        Duty? made = null; vm.Closed += d => made = d;
        vm.CreateCommand.Execute(null);
        Assert.Equal(Place.Paleto, made!.Place);
        var next = new NewDutyVM(_s, sch, new AppState(), () => Now);
        Assert.Equal(Place.Paleto, next.SelectedPlace);       // подставляется место прошлого дежурства
    }

    [Fact]
    public void Day_bars_cover_the_week_and_mark_today()
    {
        var vm = Make();
        Assert.Equal(7, vm.DayBars.Count);
        Assert.Equal("Пн", vm.DayBars[0].Day);
        Assert.Equal("12.10", vm.DayBars[0].Date);
        Assert.True(vm.DayBars[3].IsToday);
        Assert.False(vm.HasBars);
    }

    [Fact]
    public void Sections_bars_and_manual_total()
    {
        Directory.CreateDirectory(Path.Combine(_s.RootFolder, Week, "Ранг_07", "Таблетки", "Город"));
        File.WriteAllBytes(Path.Combine(_s.RootFolder, Week, "Ранг_07", "Таблетки", "Город", "2026-10-14_17-04-00_Таблетка_Город.png"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(_s.RootFolder, Week, "Ранг_07", "Таблетки", "Город", "2026-10-14_17-05-00_Таблетка_Город.png"), new byte[] { 1 });
        var vm = Make();
        Assert.Single(vm.Sections);
        Assert.Equal("СКРИНШОТЫ", vm.Sections[0].Title);
        Assert.Equal(ReportLineVM.BarMax, vm.Sections[0].Lines[0].BarWidth);
        Assert.Equal(0, vm.Sections[0].Lines[0].HueIndex);
        vm.ManualSum = 25;
        Assert.Equal("25", vm.ManualTotal);
        Assert.Equal(2, vm.ProfileChoices.Count);
        Assert.Equal("Средний", vm.ProfileChoices[0].Label);
    }
}
