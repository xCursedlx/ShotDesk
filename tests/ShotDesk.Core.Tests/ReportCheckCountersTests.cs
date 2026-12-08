using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class ReportCheckCountersTests
{
    static PointCounter Row(PointProfile p, string id) => p.Counters.Single(c => c.Id == id);

    [Fact]
    public void Defaults_have_report_check_rows()
    {
        var had = PointTable.HadDefaults().Single(p => p.Name == PointTable.HadSenior);
        Assert.Equal(20, Row(had, "weekly").Points);
        Assert.Equal(15, Row(had, "dutyrep").Points);
        Assert.Equal(15, Row(had, PointTable.Had.PenaltyCheck).Points);
        Assert.Equal(15, Row(had, PointTable.Had.AbsenceCheck).Points);
        var pm = PointTable.Defaults().Single(p => p.Name == PointTable.Senior);
        Assert.Equal(20, Row(pm, "weekly").Points);
        Assert.Equal(15, Row(pm, "dutyrep").Points);
    }

    [Fact]
    public void Saved_profiles_get_new_rows_once_and_keep_own_prices()
    {
        var had = PointTable.HadDefaults().Single(p => p.Name == PointTable.HadSenior);
        had.Counters.RemoveAll(c => c.Id is "dutyrep" or "had-penalty-check" or "had-absence-check");
        Row(had, "weekly").Points = 10;
        var pm = PointTable.Defaults().Single(p => p.Name == PointTable.Senior);
        pm.Counters.RemoveAll(c => c.Id == "dutyrep");
        Row(pm, "weekly").Points = 25;                              // своя цена остаётся
        var s = new Settings { PointProfiles = new() { had, pm } };

        s.AddReportCheckCounters();
        s.AddReportCheckCounters();

        Assert.Equal(20, Row(had, "weekly").Points);
        Assert.Single(had.Counters, c => c.Id == "dutyrep");
        Assert.Single(had.Counters, c => c.Id == PointTable.Had.AbsenceCheck);
        Assert.Equal(25, Row(pm, "weekly").Points);
        Assert.Single(pm.Counters, c => c.Id == "dutyrep");
        Assert.DoesNotContain(pm.Counters, c => c.Id == PointTable.Had.PenaltyCheck);
    }
}
