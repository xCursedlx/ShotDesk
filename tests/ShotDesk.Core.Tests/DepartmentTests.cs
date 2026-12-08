using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class DepartmentTests
{
    static ReportLine Act(ActionKind k, Place p, Shift? sh, int n, int each) =>
        new("S", "t", n.ToString(), each, n * each, Key: PointKeys.Action(k, p, sh));

    [Fact]
    public void Pm_checklist_counts_pmp_day_pills_and_department_points()
    {
        var r = new WeekReport();
        r.Lines.Add(Act(ActionKind.Pmp, Place.City, Shift.Day, 20, 3));
        r.Lines.Add(Act(ActionKind.Pmp, Place.Paleto, Shift.Day, 10, 6));
        r.Lines.Add(Act(ActionKind.Pmp, Place.City, Shift.Night, 5, 6));
        r.Lines.Add(Act(ActionKind.Pill, Place.City, null, 40, 1));
        r.Lines.Add(Act(ActionKind.Pill, Place.SandyShores, null, 15, 3));
        r.Lines.Add(Act(ActionKind.Pill, Place.Paleto, null, 25, 3));
        var c = DepartmentProfiles.Evaluate(Department.PM, r);
        Assert.Equal(4, c.Count);
        Assert.Equal(30, c[0].Have); Assert.True(c[0].Done);          // ПМП днём
        Assert.Equal(40, c[1].Have); Assert.True(c[1].Done);          // таблетки в городе
        Assert.Equal(40, c[2].Have); Assert.True(c[2].Done);          // в пригороде: SS + Paleto
        Assert.Equal(150, c[3].Have); Assert.False(c[3].Done);        // 60 + 60 + 30 баллов за ПМП из 350
        Assert.Equal("150 из 350", c[3].Text);
    }

    static ReportLine Counter(string id, int n, int each) =>
        new("Вручную", id, n.ToString(), each, n * each, id, n);

    [Fact]
    public void Had_middle_checklist_has_radio_absence_routes_briefing_duties_and_department_work()
    {
        var r = new WeekReport { Rank = 7, DutyHours = 2, AbsenceRouteCounts = new[] { 1, 1, 0 } };
        r.Lines.Add(Counter(PointTable.Had.Radio, 3, 10));
        r.Lines.Add(Counter(PointTable.Had.Absence, 2, 50));
        r.Lines.Add(Counter(PointTable.Had.BriefOrg, 1, 80));
        r.Lines.Add(new ReportLine("Дежурство", "d", "2 ч", 40, 80, Key: PointKeys.Duty(Place.City, Shift.Day)));
        r.Lines.Add(Act(ActionKind.Pmp, Place.City, Shift.Day, 50, 3));           // ПМП в работу отдела HAD не входит
        r.Lines.Add(Counter("promo", 5, 15));                                       // а проверки отчётов входят
        var c = DepartmentProfiles.Evaluate(Department.HAD, r);
        Assert.Equal(6, c.Count);
        Assert.Equal(30 + 100 + 80 + 80 + 75, c[0].Have);   // рация + прогулы + брифинг + дежурство + проверки отчётов
        Assert.Equal(3, c[1].Have); Assert.True(c[1].Done);
        Assert.Equal(2, c[2].Have); Assert.False(c[2].Done);   // нужно 3 проверки на прогулы
        Assert.Equal(2, c[3].Have); Assert.Equal(3, c[3].Need); Assert.False(c[3].Done);   // закрыто 2 маршрута из 3
        Assert.Equal(1, c[4].Need); Assert.True(c[4].Done);    // брифинг: 1
        Assert.True(c[5].Done);
        r.AbsenceRouteCounts = new[] { 1, 1, 1 };
        Assert.True(DepartmentProfiles.Evaluate(Department.HAD, r)[3].Done);
    }

    [Fact]
    public void Had_senior_checklist_follows_the_senior_regulation()
    {
        var r = new WeekReport { Rank = 10, DutyHours = 4, AbsenceRouteCounts = new[] { 2, 2, 1 } };
        r.Lines.Add(Counter(PointTable.Had.Radio, 6, 10));
        r.Lines.Add(Counter(PointTable.Had.Absence, 5, 50));
        r.Lines.Add(Counter(PointTable.Had.BriefOrg, 2, 80));
        var c = DepartmentProfiles.Evaluate(Department.HAD, r);
        Assert.Equal(6, c.Count);
        Assert.Equal(6, c[1].Need); Assert.True(c[1].Done);                  // рация: 2 отчёта по 3 человека
        Assert.Equal(6, c[2].Need); Assert.False(c[2].Done);                 // прогулы: 6
        Assert.Equal(2, c[3].Have); Assert.False(c[3].Done);                 // по 2 раза: два маршрута закрыты из трёх
        Assert.Equal(2, c[4].Need); Assert.True(c[4].Done);                  // брифинги: 2
        Assert.Equal(4, c[5].Need); Assert.True(c[5].Done);                  // дежурства: 4 часа
        r.AbsenceRouteCounts = new[] { 2, 2, 2 };
        Assert.True(DepartmentProfiles.Evaluate(Department.HAD, r)[3].Done);
        Assert.Equal(2, DepartmentProfiles.RoutePerNorm(Department.HAD, 10, 10));
        Assert.Equal(1, DepartmentProfiles.RoutePerNorm(Department.HAD, 7, 10));
    }

    [Fact]
    public void Had_profiles_have_the_calculator_prices()
    {
        var p = PointTable.HadDefaults();
        Assert.Equal(2, p.Count);
        var m = p.First(x => x.Name == PointTable.HadMedium);
        int Price(string id) => m.Counters.First(c => c.Id == id).Points;
        Assert.Equal(10, Price(PointTable.Had.Radio)); Assert.Equal(50, Price(PointTable.Had.Absence));
        Assert.Equal(5, Price(PointTable.Had.Items)); Assert.Equal(10, Price(PointTable.Had.Penalty));
        Assert.Equal(80, Price(PointTable.Had.BriefOrg)); Assert.Equal(15, Price(PointTable.Had.BriefCo));
        Assert.Equal(20, Price(PointTable.Had.Calls));
        Assert.Equal(40, m.ValueOf(PointKeys.Duty(Place.City, Shift.Day)));
        Assert.Equal(50, p.First(x => x.Name == PointTable.HadSenior).ValueOf(PointKeys.Duty(Place.Paleto, Shift.Night)));
        Assert.Equal(3, m.ValueOf(PointKeys.Action(ActionKind.Pmp, Place.City, Shift.Day)));
    }

    [Fact]
    public void Had_profiles_are_added_only_for_had_and_picked_by_rank()
    {
        var s = new Settings();
        s.EnsureDepartmentProfiles();
        Assert.DoesNotContain(s.PointProfiles, x => x.Name == PointTable.HadMedium);
        s.Department = Department.HAD; s.Rank = 7;
        s.EnsureDepartmentProfiles(); s.EnsureDepartmentProfiles();
        Assert.Equal(4, s.PointProfiles.Count);
        Assert.Equal(PointTable.HadMedium, PointTable.ForDepartment(s)!.Name);
        s.Rank = 10;
        Assert.Equal(PointTable.HadSenior, PointTable.ForDepartment(s)!.Name);
        s.Department = Department.PM;
        Assert.Equal(PointTable.Medium, PointTable.ForDepartment(s)!.Name);
    }

    [Fact]
    public void Had_duty_rule_depends_on_rank()
    {
        Assert.Equal(new DutyRule(15, 5, true), DepartmentProfiles.DutyFor(Department.HAD, 7, 10));
        Assert.Equal(new DutyRule(10, 5, true), DepartmentProfiles.DutyFor(Department.HAD, 10, 10));
        Assert.Null(DepartmentProfiles.DutyFor(Department.PM, 7, 10));
    }

    [Fact]
    public void Draft_departments_have_goal_but_no_automatic_items()
    {
        Assert.Equal(600, DepartmentProfiles.Get(Department.PSED).WeeklyGoal);
        Assert.Empty(DepartmentProfiles.Evaluate(Department.DI, new WeekReport()));
        Assert.Equal(5, DepartmentProfiles.All.Count);
    }

    [Fact]
    public void Default_department_is_pm_and_report_text_has_checklist()
    {
        var s = new Settings();
        Assert.Equal(Department.PM, s.Department);
        var r = new WeekReport { DepartmentCode = "PM" };
        r.Checklist.AddRange(DepartmentProfiles.Evaluate(Department.PM, r));
        Assert.Contains("Норма отдела PM", r.ToText());
        Assert.Equal(0.5, new ChecklistItem("t", 15, 30).Fraction);
    }

    [Fact]
    public void Department_survives_settings_roundtrip()
    {
        var s = new Settings { Department = Department.HAD };
        var json = System.Text.Json.JsonSerializer.Serialize(s, JsonDefaults.Options);
        var back = System.Text.Json.JsonSerializer.Deserialize<Settings>(json, JsonDefaults.Options)!;
        Assert.Equal(Department.HAD, back.Department);
    }
}
