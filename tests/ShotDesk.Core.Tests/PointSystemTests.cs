using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Цены строк отчёта по общей системе баллов фракции.</summary>
public class PointSystemTests
{
    static PointProfile P(string name) => PointTable.Defaults().Concat(PointTable.HadDefaults())
        .Concat(PointTable.PsedDefaults()).Concat(PointTable.DiDefaults()).Single(p => p.Name == name);
    static int Price(string profile, string id) => P(profile).Counters.Single(c => c.Id == id).Points;

    [Fact]
    public void Common_and_senior_rows_are_in_every_department()
    {
        foreach (var name in new[] { PointTable.Medium, PointTable.Senior, PointTable.HadMedium, PointTable.HadSenior,
                                     PointTable.PsedMedium, PointTable.PsedSenior, PointTable.DiMedium, PointTable.DiSenior })
        {
            Assert.Equal(67, Price(name, "supply"));
            Assert.Equal(69, Price(name, "event"));
        }
        foreach (var name in new[] { PointTable.Senior, PointTable.HadSenior, PointTable.PsedSenior, PointTable.DiSenior })
        {
            Assert.Equal(10, Price(name, "audit"));
            Assert.Equal(15, Price(name, "otr"));
            Assert.Equal(15, Price(name, "promo"));
            Assert.Equal(20, Price(name, "weekly"));
            Assert.Equal(15, Price(name, "dutyrep"));
            Assert.Equal(20, Price(name, name == PointTable.HadSenior ? PointTable.Had.Calls : "apps"));
        }
        Assert.Equal(30, Price(PointTable.PsedMedium, "bank"));
    }

    [Fact]
    public void Di_has_its_own_profiles_and_prices()
    {
        Assert.Equal(20, Price(PointTable.DiMedium, "accept-ok"));
        Assert.Equal(10, Price(PointTable.DiMedium, "accept-fail"));
        Assert.Equal(35, Price(PointTable.DiMedium, "instr"));
        Assert.Equal(20, Price(PointTable.DiMedium, "exam"));
        Assert.Equal(15, Price(PointTable.DiMedium, "di-apply"));
        Assert.Equal(40, P(PointTable.DiMedium).ValueOf(PointKeys.Action(ActionKind.GovWave, Place.City, null)));
        Assert.Equal(40, P(PointTable.DiMedium).ValueOf(PointKeys.Duty(Place.City, Shift.Day)));

        var s = new Settings { Department = Department.DI, Rank = 10 };
        s.EnsureDepartmentProfiles();
        Assert.Equal(PointTable.DiSenior, PointTable.ForDepartment(s)!.Name);
        Assert.False(ReportVM.ProfileVisible(s, P(PointTable.Senior)));
        Assert.True(ReportVM.ProfileVisible(s, P(PointTable.DiSenior)));
        Assert.False(ReportVM.ProfileVisible(new Settings(), P(PointTable.DiSenior)));
    }

    [Fact]
    public void Saved_profiles_get_missing_rows_once()
    {
        var had = P(PointTable.HadSenior);
        had.Counters.RemoveAll(c => c.Id is "otr" or "supply" or "event");
        had.Counters.Single(c => c.Id == "weekly").Points = 15;
        var pm = P(PointTable.Senior);
        pm.Counters.RemoveAll(c => c.Id is "otr" or "apps" or "supply" or "event");
        var s = new Settings { PointProfiles = new() { had, pm } };

        s.AddPointSystemRows();
        s.AddPointSystemRows();

        Assert.Equal(20, had.Counters.Single(c => c.Id == "weekly").Points);
        Assert.Single(had.Counters, c => c.Id == "otr");
        Assert.DoesNotContain(had.Counters, c => c.Id == "apps");          // у HAD это строка «Обзвон»
        Assert.Single(pm.Counters, c => c.Id == "apps");
        Assert.Single(pm.Counters, c => c.Id == "supply");
    }
}
