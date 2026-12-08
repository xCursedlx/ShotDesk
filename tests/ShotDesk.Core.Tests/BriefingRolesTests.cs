using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Участие и соучастие в брифинге.</summary>
public class BriefingRolesTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_roles_" + Guid.NewGuid().ToString("N"));
    static readonly DateTime Start = DateTime.Parse("2026-12-09 18:00:00");
    public BriefingRolesTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    Settings S(Department d, int rank) => new() { RootFolder = Path.Combine(_dir, "root"), Department = d, Rank = rank };
    ScheduleStore Store(Settings s) => new(Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json"), s);
    NewBriefingVM Form(Settings s) => new(s, Store(s), new AppState(), () => Start);
    static BriefingRole[] Roles(NewBriefingVM vm) => vm.Roles.Select(r => r.Value).ToArray();

    [Fact]
    public void Offered_roles_depend_on_department_and_rank()
    {
        Assert.False(Form(S(Department.PM, 7)).ShowRole);
        var pm = Form(S(Department.PM, 10));
        Assert.Equal(new[] { BriefingRole.Participant, BriefingRole.Attendee }, Roles(pm));
        Assert.Equal(BriefingRole.Attendee, pm.SelectedRole);
        foreach (var rank in new[] { 7, 10 })
            Assert.Equal(new[] { BriefingRole.Organizer, BriefingRole.Participant }, Roles(Form(S(Department.HAD, rank))));
    }

    [Fact]
    public void Had_co_host_takes_no_frames()
    {
        var s = S(Department.HAD, 10);
        var co = Store(s);
        co.AddBriefing(Start, 60, null, BriefingRole.Participant);
        Assert.Empty(co.OrdinaryBriefings(Start.AddMinutes(5)));
        Assert.Empty(co.BriefingsInPrep(Start.AddMinutes(-10)));
        Assert.Null(HudModel.Build(s, co, new ShotCounter(), Start.AddMinutes(5)));
    }

    [Fact]
    public void Pm_briefing_has_no_frame_goal_and_either_role_takes_frames()
    {
        var s = S(Department.PM, 10);
        foreach (var role in new[] { BriefingRole.None, BriefingRole.Attendee, BriefingRole.Participant })
        {
            var st = Store(s);
            st.AddBriefing(Start, 60, null, role);
            Assert.Single(st.OrdinaryBriefings(Start.AddMinutes(5)));
            Assert.Equal("Кадров: 0", HudModel.Build(s, st, new ShotCounter(), Start.AddMinutes(5))!.Main.Line2);
        }
    }

    [Fact]
    public void Saved_profiles_get_new_prices_once_and_own_prices_stay()
    {
        var old = new Settings { CountersVersion = 1, PointProfiles = PointTable.Defaults().Concat(PointTable.HadDefaults()).ToList() };
        var senior = old.PointProfiles.First(p => p.Name == PointTable.Senior);
        senior.Values[PointKeys.Briefing] = 0;
        foreach (var p in old.PointProfiles.Where(p => p.Name is PointTable.HadMedium or PointTable.HadSenior))
        {
            p.Counters.Add(new PointCounter { Id = "had-brief-part", Title = "Брифинг: участие", Points = 15 });   // из пробной сборки
            p.Counters.First(c => c.Id == PointTable.Had.BriefCo).Points = 15;
        }
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(old, JsonDefaults.Options));

        var s = Settings.LoadOrCreate(path);
        Assert.Equal(3, s.CountersVersion);
        Assert.Equal(20, s.PointProfiles.First(p => p.Name == PointTable.Senior).ValueOf(PointKeys.Briefing));
        int Price(string profile, string id) => s.PointProfiles.First(p => p.Name == profile).Counters.Single(c => c.Id == id).Points;
        Assert.Equal(20, Price(PointTable.HadSenior, PointTable.Had.BriefCo));
        Assert.Equal(15, Price(PointTable.HadMedium, PointTable.Had.BriefCo));
        Assert.DoesNotContain(s.PointProfiles.SelectMany(p => p.Counters), c => c.Id == "had-brief-part");

        var own = new Settings { CountersVersion = 1 };
        own.PointProfiles.First(p => p.Name == PointTable.Senior).Values[PointKeys.Briefing] = 33;
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(own, JsonDefaults.Options));
        Assert.Equal(33, Settings.LoadOrCreate(path).PointProfiles.First(p => p.Name == PointTable.Senior).ValueOf(PointKeys.Briefing));
    }
}
