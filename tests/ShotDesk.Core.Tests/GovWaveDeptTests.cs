using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Гос. волна — только у DI и PSED, даже если действие осталось в настройках после смены отдела.</summary>
public class GovWaveDeptTests
{
    static Settings After(Department now)
    {
        var s = new Settings { Department = Department.PSED };
        s.EnsureDepartmentProfiles();
        s.Department = now;
        s.EnsureDepartmentProfiles();
        return s;
    }

    [Theory]
    [InlineData(Department.PM, false)]
    [InlineData(Department.HAD, false)]
    [InlineData(Department.IN, false)]
    [InlineData(Department.DI, true)]
    [InlineData(Department.PSED, true)]
    public void Shown_and_recognised_only_for_di_and_psed(Department d, bool shown)
    {
        var s = After(d);
        Assert.Equal(shown, s.ShownActions().Any(a => a.Kind == ActionKind.GovWave));
        Assert.Equal(shown ? ActionKind.GovWave : (ActionKind?)null, new PlateClassifier(s).Classify(Settings.GovWavePlate));
        Assert.Equal(shown, CloudReportPlan.Items(s).Any(i => i.Key == CloudReportPlan.ActionPrefix + ActionKind.GovWave.Id));
        // из настроек действие не пропадает: при возврате в PSED всё на месте
        Assert.Contains(s.Actions, a => a.Kind == ActionKind.GovWave);
    }

    [Theory]
    [InlineData(Department.HAD, false)]
    [InlineData(Department.PM, false)]
    [InlineData(Department.PSED, true)]
    [InlineData(Department.DI, true)]
    public void Week_report_counts_the_folder_only_for_di_and_psed(Department d, bool counted)
    {
        var root = Path.Combine(Path.GetTempPath(), "sd-govrep-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s = After(d);
            s.RootFolder = root;
            var dir = Path.Combine(root, "12.10_18.10", "Ранг_7", s.Actions.First(a => a.Kind == ActionKind.GovWave).Folder);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"2026-10-14_12-00-00_Гос. волна_{s.PlaceNames[Place.City]}.png"), new byte[] { 1 });
            var profile = new PointProfile { Name = "t" };
            foreach (var place in Enum.GetValues<Place>()) profile.Values[PointKeys.Action(ActionKind.GovWave, place, null)] = 20;

            var r = WeekReportBuilder.Build(s, profile, "12.10_18.10", new ScheduleData(), new AppState(), new DateTime(2026, 10, 18, 23, 0, 0));

            Assert.Equal(counted, r.Lines.Any(l => l.Key?.StartsWith("act:GovWave:") == true));
            Assert.Equal(counted ? 20 : 0, r.Total);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void Unpriced_gov_wave_line_has_no_zero_multiplication()
    {
        var gov = new ReportLine("g", "Гос. волна", "3", 0, 0, Key: "act:GovWave:City");
        Assert.Equal("3 · без баллов", new ShotDesk.ViewModels.ReportLineVM(gov).Detail);
        Assert.Equal("3 × 20", new ShotDesk.ViewModels.ReportLineVM(gov with { Each = 20 }).Detail);
    }

    [Fact]
    public void Di_gets_the_action_without_having_been_psed()
    {
        var s = new Settings { Department = Department.DI };
        s.EnsureDepartmentProfiles();
        Assert.Contains(s.ShownActions(), a => a.Kind == ActionKind.GovWave);
    }

    [Fact]
    public void Settings_page_list_follows_the_selected_department()
    {
        var path = Path.Combine(Path.GetTempPath(), "sd-gov-" + Guid.NewGuid().ToString("N") + ".json");
        var vm = new ShotDesk.ViewModels.SettingsVM(After(Department.HAD), path, null);
        Assert.DoesNotContain(vm.ShownActions, a => a.Kind == ActionKind.GovWave);
        vm.Department = Department.DI;
        Assert.Contains(vm.ShownActions, a => a.Kind == ActionKind.GovWave);
        vm.Department = Department.PM;
        Assert.DoesNotContain(vm.ShownActions, a => a.Kind == ActionKind.GovWave);
        Assert.Contains(vm.Actions, a => a.Kind == ActionKind.GovWave);
    }
}
