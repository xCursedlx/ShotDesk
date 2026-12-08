using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class PsedTests
{
    const string Wave = "Ваше объявление было одобрено.";

    static Settings Psed(int rank = 7)
    {
        var s = new Settings { Department = Department.PSED, Rank = rank };
        s.EnsureDepartmentProfiles();
        return s;
    }

    static PlacementResult Plan(Settings s, FrameAnalysis f) =>
        new PlacementPlanner(s).Plan(new PlacementRequest(f, Place.City, DateTime.Parse("2026-11-24 19:40:00"), s.Rank));

    [Fact]
    public void Gov_wave_action_and_plate_exist_only_for_psed()
    {
        var s = Psed();
        Assert.Contains(s.Actions, a => a.Id == ActionKind.GovWave.Id && a.Folder == "Гос. волны" && !a.SplitByPlace && !a.SplitByShift);
        Assert.Contains(s.PlateRules, r => r.Action == ActionKind.GovWave);
        s.EnsureDepartmentProfiles();   // повторный вызов ничего не дублирует
        Assert.Single(s.Actions.Where(a => a.Id == ActionKind.GovWave.Id));
        Assert.Single(s.PlateRules.Where(r => r.Action == ActionKind.GovWave));

        var pm = new Settings { Department = Department.PM };
        pm.EnsureDepartmentProfiles();
        Assert.DoesNotContain(pm.Actions, a => a.Id == ActionKind.GovWave.Id);
    }

    [Fact]
    public void Gov_wave_shot_goes_to_one_folder_and_needs_bodycam_and_phone()
    {
        var s = Psed();
        var ok = Plan(s, new FrameAnalysis(new[] { Wave }, true, true));
        Assert.Equal(Path.Combine("23.11_29.11", "Ранг_07", "Гос. волны"), ok.Directories[0]);
        Assert.False(ok.IsReview);
        // место съёмки на папку не влияет: все волны лежат вместе
        var other = new PlacementPlanner(s).Plan(new PlacementRequest(new FrameAnalysis(new[] { Wave }, true, true), Place.Paleto, DateTime.Parse("2026-11-24 19:40:00"), 7));
        Assert.Equal(ok.Directories[0], other.Directories[0]);
        Assert.True(Plan(s, new FrameAnalysis(new[] { Wave }, true, false)).IsReview);    // без телефона
        Assert.True(Plan(s, new FrameAnalysis(new[] { Wave }, false, true)).IsReview);    // без бодикамеры
    }

    [Fact]
    public void Psed_profiles_have_calculator_prices_and_follow_rank()
    {
        var s = Psed(7);
        var medium = s.PointProfiles.First(p => p.Name == PointTable.PsedMedium);
        Assert.Equal(20, medium.ValueOf(PointKeys.Action(ActionKind.GovWave, Place.City, null)));
        Assert.Equal(4, medium.ValueOf(PointKeys.Action(ActionKind.Cert, Place.City, Shift.Day)));
        Assert.Equal(40, medium.ValueOf(PointKeys.Duty(Place.City, Shift.Day)));
        Assert.Equal(40, medium.Counters.First(c => c.Id == PointTable.Psed.Gov).Points);
        Assert.Equal(PointTable.PsedMedium, PointTable.ForDepartment(s)!.Name);

        var senior = Psed(10);
        var sp = senior.PointProfiles.First(p => p.Name == PointTable.PsedSenior);
        Assert.Equal(50, sp.ValueOf(PointKeys.Duty(Place.City, Shift.Day)));
        Assert.Equal(60, sp.Counters.First(c => c.Id == PointTable.Psed.GovLead).Points);
        Assert.Equal(80, sp.ValueOf(PointKeys.Briefing));
        Assert.Equal(PointTable.PsedSenior, PointTable.ForDepartment(senior)!.Name);
    }

    [Fact]
    public void Lecture_counter_is_gone_and_removed_from_saved_profiles()
    {
        var s = Psed(10);
        var sp = s.PointProfiles.First(p => p.Name == PointTable.PsedSenior);
        Assert.DoesNotContain(sp.Counters, c => c.Id == "psed-lecture");
        // профиль с лекциями из sd165: строка убирается, изменённые цены остаются
        sp.Counters.Add(new PointCounter { Id = "psed-lecture", Title = "Проведение лекции", Points = 0 });
        sp.Counters.First(c => c.Id == PointTable.Psed.Gov).Points = 45;
        s.EnsureDepartmentProfiles();
        Assert.DoesNotContain(sp.Counters, c => c.Id == "psed-lecture");
        Assert.Equal(45, sp.Counters.First(c => c.Id == PointTable.Psed.Gov).Points);
    }

    [Fact]
    public void Psed_duty_rule_is_like_had()
    {
        Assert.Equal(new DutyRule(15, 5, true), DepartmentProfiles.DutyFor(Department.PSED, 7, 10));
        Assert.Equal(new DutyRule(10, 5, true), DepartmentProfiles.DutyFor(Department.PSED, 10, 10));
    }

    static ReportLine Act(string key, int n, int each) => new("Действие", key, n.ToString(), each, n * each, Key: key);

    [Fact]
    public void Psed_checklist_counts_certs_waves_checks_work_days_and_department_work()
    {
        var r = new WeekReport { Rank = 7 };
        r.DayPoints[0] = 40; r.DayPoints[2] = 20; r.DayPoints[3] = 10;
        r.Lines.Add(Act(PointKeys.Action(ActionKind.Cert, Place.City, Shift.Day), 30, 4));
        r.Lines.Add(Act(PointKeys.Action(ActionKind.Cert, Place.Paleto, Shift.Night), 40, 11));
        r.Lines.Add(Act(PointKeys.Action(ActionKind.GovWave, Place.City, null), 3, 20));
        r.Lines.Add(Act(PointKeys.Action(ActionKind.Pill, Place.City, null), 99, 1));                 // таблетки в работу отдела не входят
        r.Lines.Add(new ReportLine("Вручную", "Участие", "2", 40, 80, PointTable.Psed.Gov, 2));
        r.Lines.Add(new ReportLine("Вручную", "Реестр", "4", 10, 40, PointTable.Psed.Psych, 4));
        var c = DepartmentProfiles.Evaluate(Department.PSED, r);
        Assert.Equal(5, c.Count);
        Assert.Equal(120 + 440 + 60 + 80 + 40, c[0].Have); Assert.Equal(420, c[0].Need); Assert.True(c[0].Done);
        Assert.Equal(70, c[1].Have); Assert.True(c[1].Done);                                           // справки: 30 + 40
        Assert.Equal(3, c[2].Have); Assert.True(c[2].Done);                                            // гос. волны
        Assert.Equal(2, c[3].Have); Assert.False(c[3].Done);                                           // участие в проверках: нужно 3
        Assert.Equal(3, c[4].Have); Assert.Equal(4, c[4].Need); Assert.False(c[4].Done);               // дни с работой: 3 из 4
        r.DayPoints[5] = 5;
        Assert.True(DepartmentProfiles.Evaluate(Department.PSED, r)[4].Done);
    }

    [Fact]
    public void Psed_senior_has_no_weekly_checklist()
    {
        var r = new WeekReport { Rank = 10 };
        Assert.Empty(DepartmentProfiles.Evaluate(Department.PSED, r, 10));
    }
}
