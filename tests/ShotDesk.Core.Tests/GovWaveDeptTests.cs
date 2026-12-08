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
