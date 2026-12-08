using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class HadBriefingPrepTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_sd77_" + Guid.NewGuid().ToString("N"));
    public HadBriefingPrepTests() { Directory.CreateDirectory(_root); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    static readonly DateTime Start = new(2026, 11, 10, 13, 0, 0);

    ScheduleStore Store(Settings s, BriefingRole role = BriefingRole.Organizer)
    {
        var st = new ScheduleStore(Path.Combine(_root, "schedule.json"), s);
        st.AddBriefing(Start, 30, null, role);
        return st;
    }

    [Fact]
    public void Had_Briefing_Shot_Window_Is_30_Minutes_Before_And_20_After_Start()
    {
        var st = Store(new Settings { RootFolder = _root, Department = Department.HAD });
        Assert.Single(st.BriefingsInPrep(Start.AddMinutes(-20)));
        Assert.Single(st.BriefingsInPrep(Start.AddMinutes(-30)));
        Assert.Empty(st.BriefingsInPrep(Start.AddMinutes(-31)));
        Assert.Single(st.BriefingsInPrep(Start));
        Assert.Single(st.BriefingsInPrep(Start.AddMinutes(20)));
        Assert.Empty(st.BriefingsInPrep(Start.AddMinutes(21)));
    }

    [Fact]
    public void Pm_Has_No_Prep_Window()
    {
        var st = Store(new Settings { RootFolder = _root, Department = Department.PM });
        Assert.Empty(st.BriefingsInPrep(Start.AddMinutes(-20)));
    }

    [Fact]
    public void Had_Participant_Has_No_Prep_Window()
    {
        var st = Store(new Settings { RootFolder = _root, Department = Department.HAD }, BriefingRole.Participant);
        Assert.Empty(st.BriefingsInPrep(Start.AddMinutes(-20)));
    }

    [Fact]
    public void Prep_Shots_Without_Action_Go_To_Briefing_Not_Review()
    {
        var s = new Settings();
        var planner = new PlacementPlanner(s);
        var pre = new[] { new FolderRef("Неделя_1", "Брифинг_10.11_13-00") };
        var t = Start.AddMinutes(-20);
        // планшет «Коллеги»: плашка бодикамеры есть, плашки действия нет
        var r = planner.Plan(new PlacementRequest(new FrameAnalysis(new List<string>(), true, false, null), Place.City, t, 9, PreBriefings: pre));
        Assert.Null(r.ReviewReason);
        Assert.Contains(Path.Combine("Неделя_1", s.BriefingFolder, "Брифинг_10.11_13-00"), r.Directories);
        // без папки подготовки (PM) кадр по-прежнему уходит на проверку
        Assert.NotNull(planner.Plan(new PlacementRequest(new FrameAnalysis(new List<string>(), true, false, null), Place.City, t, 9)).ReviewReason);
        // без плашки бодикамеры тоже на проверку
        Assert.NotNull(planner.Plan(new PlacementRequest(new FrameAnalysis(new List<string>(), false, false, null), Place.City, t, 9, PreBriefings: pre)).ReviewReason);
    }

    [Fact]
    public void Prep_Does_Not_Copy_Action_Shots_To_Briefing()
    {
        var s = new Settings();
        var planner = new PlacementPlanner(s);
        var pre = new[] { new FolderRef("Неделя_1", "Брифинг_10.11_13-00") };
        var r = planner.Plan(new PlacementRequest(new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false, null), Place.City, Start.AddMinutes(-20), 9, PreBriefings: pre));
        Assert.DoesNotContain(r.Directories, d => d.Contains(s.BriefingFolder));
    }
}
