using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class HadAbsenceBookingTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_sd82_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public HadAbsenceBookingTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root, Rank = 7, Department = Department.HAD }; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    static readonly DateTime Now = new(2026, 11, 10, 15, 0, 0);

    [Fact]
    public void New_Absence_Event_Takes_Chosen_Time_And_Route()
    {
        var st = new ScheduleStore(Path.Combine(_root, "schedule.json"), _s);
        var vm = new NewHadEventVM(_s, st, new AppState(), () => Now, HadKind.Absence);
        vm.TimeText = "14:40";
        vm.SelectedRoute = HadRoute.Paleto;
        HadEvent? made = null;
        vm.Closed += e => made = e;
        Assert.True(vm.CanCreate);
        vm.CreateCommand.Execute(null);
        Assert.NotNull(made);
        Assert.Equal(new DateTime(2026, 11, 10, 14, 40, 0), made!.StartMsk);
        Assert.Equal(HadRoute.Paleto, made.Route);
    }

    [Fact]
    public void Absence_Can_Be_Booked_In_The_Future()
    {
        var st = new ScheduleStore(Path.Combine(_root, "schedule.json"), _s);
        var vm = new NewHadEventVM(_s, st, new AppState(), () => Now, HadKind.Absence);
        vm.TimeText = "16:00";
        Assert.True(vm.CanCreate);
        HadEvent? made = null;
        vm.Closed += e => made = e;
        vm.CreateCommand.Execute(null);
        Assert.Equal(new DateTime(2026, 11, 10, 16, 0, 0), made!.StartMsk);
    }
}

public class HadRepeatCallTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_sd83_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public HadRepeatCallTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root, Rank = 7, Department = Department.HAD }; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    static DateTime T(string s) => DateTime.Parse("2026-11-10 " + s);

    [Fact]
    public void Silent_Employee_Gets_Two_Repeat_Calls_Then_Penalty()
    {
        var p = new HadPerson { Name = "Аня", StartedMsk = T("20:00"), LastCallMsk = T("20:00") };
        var f = HadRules.FollowUp(p, T("20:01"));
        Assert.Equal(HadRules.RadioStep.CallAgain, f.Step);
        Assert.Equal(TimeSpan.FromMinutes(2), f.Wait);
        Assert.Equal(2, f.Call);                                   // следующий вызов — второй
        p.Calls = 2; p.LastCallMsk = T("20:03");
        f = HadRules.FollowUp(p, T("20:06"));
        Assert.Equal((HadRules.RadioStep.CallAgain, TimeSpan.Zero, 3), f);
        p.Calls = 3; p.LastCallMsk = T("20:06");
        f = HadRules.FollowUp(p, T("20:09"));
        Assert.Equal(HadRules.RadioStep.Penalty, f.Step);
        Assert.Equal(TimeSpan.Zero, f.Wait);
        p.Outcome = HadOutcome.Answered;
        Assert.Equal(HadRules.RadioStep.None, HadRules.FollowUp(p, T("20:20")).Step);
    }

    [Fact]
    public void Repeat_Call_Frames_Count_Once_Per_Call()
    {
        var st = new ScheduleStore(Path.Combine(_root, "schedule.json"), _s);
        var e = st.StartHad(HadKind.Radio, T("20:00"));
        var p = st.AddHadPerson(e, "Аня", T("20:00"));
        Assert.True(st.RegisterRadioCall(e, p, T("20:01")));       // первый кадр шага «Вызов»: время первого вызова
        Assert.False(st.RegisterRadioCall(e, p, T("20:02")));      // второй кадр того же вызова
        Assert.True(st.RegisterRadioCall(e, p, T("20:04")));       // повторный вызов
        Assert.False(st.RegisterRadioCall(e, p, T("20:05")));
        Assert.True(st.RegisterRadioCall(e, p, T("20:07")));       // третий вызов
        Assert.False(st.RegisterRadioCall(e, p, T("20:10")));      // после трёх вызовов дальше взыскание
        Assert.Equal(3, st.ActiveHad(T("20:10"))!.People[0].Calls);
    }
}
