using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class PsedCheckTests
{
    // 2026-11-23 — понедельник
    static DateTime T(int day, string hm) => DateTime.Parse($"2026-11-{day:00} {hm}");

    [Fact]
    public void Schedule_matches_regulation()
    {
        var w = PsedChecks.Week;
        Assert.Equal(7, w.Length);
        Assert.Equal(new[] { "WN", "GOV", "LSPD", "EMS", "FIB", "LSCSD", "SANG" }, w.Select(x => x.Org));
        foreach (var x in w.Take(6)) Assert.Equal(19, x.Hour);
        Assert.Equal(15, w[6].Hour);
        Assert.Equal(T(29, "15:00"), w[6].At(T(23, "00:00")));
        Assert.Equal(T(23, "19:00"), w[0].At(T(23, "00:00")));
    }

    [Fact]
    public void Reminders_30_and_5_minutes_before_once_and_only_when_game_runs()
    {
        var eng = new PsedCheckReminderEngine();
        var none = Array.Empty<PsedCheck>();
        Assert.Empty(eng.Update(T(23, "18:20"), none, true));                         // рано
        Assert.Empty(eng.Update(T(23, "18:40"), none, false));                        // окно есть, игры нет: молчим
        var r30 = eng.Update(T(23, "18:40"), none, true);                              // игра запустилась внутри окна — показываем
        Assert.Single(r30);
        Assert.Contains("WN", r30[0].Title);
        Assert.Contains("30", r30[0].Line1);
        Assert.Empty(eng.Update(T(23, "18:50"), none, true));                          // второй раз то же окно не повторяется
        var r5 = eng.Update(T(23, "18:56"), none, true);
        Assert.Single(r5);
        Assert.Contains("5", r5[0].Line1);
        Assert.Empty(eng.Update(T(23, "19:00"), none, true));                          // началась — напоминаний больше нет
        Assert.Empty(eng.Update(T(23, "19:30"), none, true));
    }

    [Fact]
    public void Attended_check_does_not_remind()
    {
        var eng = new PsedCheckReminderEngine();
        var done = new[] { new PsedCheck { Date = T(24, "00:00"), Org = "GOV", Attended = true } };
        Assert.Empty(eng.Update(T(24, "18:35"), done, true));
        Assert.Single(new PsedCheckReminderEngine().Update(T(24, "18:35"), Array.Empty<PsedCheck>(), true));
    }

    [Fact]
    public void Sunday_check_reminds_at_15()
    {
        var eng = new PsedCheckReminderEngine();
        var r = eng.Update(T(29, "14:32"), Array.Empty<PsedCheck>(), true);
        Assert.Single(r);
        Assert.Contains("SANG", r[0].Title);
        Assert.Contains("15:00", r[0].Title);
    }

    [Fact]
    public void Store_saves_marks_and_link_and_counts_the_week()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd_psed_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { Department = Department.PSED, Rank = 7 };
            var path = Path.Combine(dir, "schedule.json");
            var st = new ScheduleStore(path, s);
            st.SetPsedCheck(T(23, "00:00"), "WN", true, "  https://x/1 ");
            st.SetPsedCheck(T(25, "00:00"), "LSPD", true, "");
            st.SetPsedCheck(T(25, "00:00"), "LSPD", false, "");        // снятая отметка
            st.SetPsedCheck(T(26, "00:00"), "EMS", true, "");
            var again = new ScheduleStore(path, s).PsedChecksSnapshot();
            Assert.Equal(3, again.Count);
            Assert.Equal("https://x/1", again.First(c => c.Org == "WN").Link);
            Assert.Equal(2, PsedChecks.AttendedCount(again, "23.11_29.11"));
            Assert.Equal(0, PsedChecks.AttendedCount(again, "16.11_22.11"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Attended_checks_feed_the_gov_norm_and_points()
    {
        // пустая временная папка вместо настоящей папки скриншотов: тест не должен зависеть от файлов на компьютере
        var root = Path.Combine(Path.GetTempPath(), "sd_psedreport_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
        var s = new Settings { Department = Department.PSED, Rank = 7, RootFolder = root };
        s.EnsureDepartmentProfiles();
        var data = new ScheduleData();
        var now = T(27, "20:00");
        var profile = PointTable.ForDepartment(s)!;
        var r0 = WeekReportBuilder.Build(s, profile, "23.11_29.11", data, new AppState(), now);
        var line0 = r0.Lines.FirstOrDefault(l => l.CounterId == PointTable.Psed.Gov);
        Assert.Equal(0, line0?.Count ?? 0);

        foreach (var (d, o) in new[] { (23, "WN"), (24, "GOV"), (26, "EMS") })
            data.PsedChecks.Add(new PsedCheck { Date = T(d, "00:00"), Org = o, Attended = true });
        data.PsedChecks.Add(new PsedCheck { Date = T(25, "00:00"), Org = "LSPD", Attended = false });
        var r = WeekReportBuilder.Build(s, profile, "23.11_29.11", data, new AppState(), now);
        var line = r.Lines.First(l => l.CounterId == PointTable.Psed.Gov);
        Assert.Equal(3, line.Count);
        Assert.Equal(3, line.Auto);
        Assert.Equal(3 * line.Each, line.Sum);
        Assert.True(r.Checklist.First(c => c.Title.Contains("гос. структур")).Done);
        Assert.Equal(3, r.DayPoints.Count(x => x > 0));
        // другой отдел отметки не учитывает
        var pm = new Settings { Department = Department.PM, Rank = 7, RootFolder = root };
        pm.EnsureDepartmentProfiles();
        var rp = WeekReportBuilder.Build(pm, PointTable.ForDepartment(pm)!, "23.11_29.11", data, new AppState(), now);
        Assert.DoesNotContain(rp.Lines, l => l.CounterId == PointTable.Psed.Gov && l.Count > 0);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
