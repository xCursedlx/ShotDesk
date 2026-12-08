using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class ScheduleManageTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_mng_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly AppState _state = new();
    DateTime _now = DateTime.Parse("2026-10-25 15:12:30");

    public ScheduleManageTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root }; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    ScheduleStore Store() => new(Path.Combine(_root, "s.json"), _s);
    static DateTime T(string s) => DateTime.Parse("2026-10-25 " + s);

    // ---- ввод без разделителей -------------------------------------------

    [Fact]
    public void Time_Can_Be_Typed_Without_Colon()
    {
        var vm = new NewBriefingVM(_s, Store(), _state, () => _now);
        vm.DateText = "25102026";
        vm.TimeText = "1530";
        Assert.Equal("Брифинг_25.10_15-30", vm.FolderName);
        vm.TimeText = "930";
        Assert.Equal("Брифинг_25.10_09-30", vm.FolderName);
        vm.TimeText = "9";
        Assert.Equal("Брифинг_25.10_09-00", vm.FolderName);
        vm.TimeText = "15.45";
        Assert.Equal("Брифинг_25.10_15-45", vm.FolderName);
    }

    [Fact]
    public void Date_Can_Be_Typed_Short_And_Defaults_To_Current_Year()
    {
        var vm = new NewBriefingVM(_s, Store(), _state, () => _now);
        vm.TimeText = "1530";
        vm.DateText = "2610";
        Assert.Equal("Брифинг_26.10_15-30", vm.FolderName);
        vm.DateText = "261026";
        Assert.Equal("Брифинг_26.10_15-30", vm.FolderName);
        vm.DateText = "26.10";
        Assert.True(vm.CanCreate);
        vm.DateText = "3210";                                       // 32 октября нет
        Assert.False(vm.CanCreate);
        vm.DateText = "2013";                                       // 13-го месяца нет
        Assert.False(vm.CanCreate);
    }

    [Fact]
    public void Normalize_Rewrites_Fields_In_Standard_Form()
    {
        var vm = new NewBriefingVM(_s, Store(), _state, () => _now);
        vm.DateText = "2610"; vm.TimeText = "930";
        vm.NormalizeInputs();
        Assert.Equal("26.10.2026", vm.DateText);
        Assert.Equal("09:30", vm.TimeText);
    }

    [Fact]
    public void Bad_Time_Values_Are_Rejected()
    {
        var vm = new NewBriefingVM(_s, Store(), _state, () => _now);
        foreach (var bad in new[] { "2560", "24:00", "12345", "ab", "", "15:77" })
        {
            vm.TimeText = bad;
            Assert.False(vm.CanCreate);
        }
    }

    // ---- конец дежурства считается сам -----------------------------------

    [Fact]
    public void Duty_End_Follows_Start_And_Keeps_Duration()
    {
        var vm = new NewDutyVM(_s, Store(), _state, () => _now);
        vm.StartText = "1700";
        Assert.Equal("18:00", vm.EndText);                          // по умолчанию 1 час
        vm.EndText = "1830";                                        // пользователь задал 1,5 часа
        vm.StartText = "2000";
        Assert.Equal("21:30", vm.EndText);                          // конец поехал за началом
        vm.DateText = "2610";
        Assert.Equal("21:30", vm.EndText);
    }

    [Fact]
    public void Duty_Past_Midnight_Gets_Next_Day_Note()
    {
        var vm = new NewDutyVM(_s, Store(), _state, () => _now);
        vm.StartText = "2330";
        Assert.Equal("00:30", vm.EndText);
        Assert.Equal("Конец на следующий день.", vm.EndNote);
        Assert.True(vm.CanCreate);
    }

    [Fact]
    public void Duty_Create_Uses_Entered_Times_Not_Current()
    {
        var st = Store();
        var vm = new NewDutyVM(_s, st, _state, () => _now);
        vm.DateText = "25.10.2026"; vm.StartText = "1800"; vm.EndText = "2000";
        Duty? made = null; vm.Closed += d => made = d;
        vm.CreateCommand.Execute(null);
        Assert.Equal(T("18:00"), made!.StartMsk);
        Assert.Equal(T("20:00"), made.EndMsk);
    }

    // ---- пересечения: прошедшее не мешает --------------------------------

    [Fact]
    public void Finished_Duty_Does_Not_Trigger_Overlap_Warning()
    {
        var st = Store();
        var d = st.AddDuty(T("15:12"), T("17:12"));
        st.End(d, T("15:13"));
        _now = T("15:16");
        var vm = new NewBriefingVM(_s, st, _state, () => _now);
        vm.DateText = "25.10.2026"; vm.TimeText = "15:12";
        Assert.False(vm.HasWarning);

        st.AddDuty(T("15:30"), T("16:30"));
        vm.TimeText = "15:40";
        Assert.True(vm.HasWarning);
    }

    // ---- изменить, завершить, убрать -------------------------------------

    [Fact]
    public void Update_Briefing_Renames_Name_And_Moves_Existing_Folder()
    {
        var st = Store();
        var b = st.AddBriefing(T("15:10"), 60);
        var oldDir = Path.Combine(_root, b.Week, _s.BriefingFolder, b.Name);
        Directory.CreateDirectory(oldDir);
        File.WriteAllBytes(Path.Combine(oldDir, "x.png"), new byte[] { 1 });

        st.UpdateBriefing(b, T("17:30"), 90);
        Assert.Equal("Брифинг_25.10_17-30", b.Name);
        Assert.Equal(T("19:00"), b.EndMsk);
        Assert.False(Directory.Exists(oldDir));
        Assert.True(File.Exists(Path.Combine(_root, b.Week, _s.BriefingFolder, "Брифинг_25.10_17-30", "x.png")));
    }

    [Fact]
    public void Update_Duty_Keeps_Pauses_And_Reopens_Ended_Duty()
    {
        var st = Store();
        var d = st.AddDuty(T("16:00"), T("18:00"));
        st.AddPause(d, T("16:30"), T("16:40"));
        st.End(d, T("17:00"));
        st.UpdateDuty(d, T("16:00"), T("19:00"), 15, 3, false);
        Assert.Null(d.EndedAtMsk);
        Assert.Equal(T("19:25"), d.EffectiveEnd);                   // 12 слотов по плану, пауза 10 минут сдвигает остаток
        Assert.Equal(15, d.IntervalMin);
        Assert.Equal(3, d.ToleranceMin);
        Assert.False(d.Sound);
        Assert.Single(d.Pauses);
    }

    [Fact]
    public void End_And_Remove_Work_And_Do_Not_Delete_Folders()
    {
        var st = Store();
        var b = st.AddBriefing(T("15:00"), 120);
        var dir = Path.Combine(_root, b.Week, _s.BriefingFolder, b.Name);
        Directory.CreateDirectory(dir);
        st.EndBriefing(b, T("15:40"));
        Assert.Equal(T("15:40"), b.EndMsk);
        Assert.Empty(st.ActiveBriefings(T("15:50")));

        st.RemoveBriefing(b);
        Assert.Empty(st.Data.Briefings);
        Assert.True(Directory.Exists(dir));                          // папка со скриншотами остаётся

        var d = st.AddDuty(T("16:00"), T("17:00"));
        st.RemoveDuty(d);
        Assert.Empty(st.Data.Duties);
    }

    [Fact]
    public void Edit_Dialog_Prefills_And_Saves_Changes_Without_Self_Overlap()
    {
        var st = Store();
        var b = st.AddBriefing(T("17:00"), 60);
        _now = T("16:00");
        var vm = new NewBriefingVM(_s, st, _state, () => _now, b);
        Assert.False(vm.IsNew);
        Assert.Equal("Изменить брифинг", vm.WindowTitle);
        Assert.Equal("Сохранить", vm.ConfirmText);
        Assert.Equal("17:00", vm.TimeText);
        Assert.Equal(60, vm.SelectedMinutes);
        Assert.False(vm.HasWarning);                                 // сам с собой не пересекается
        vm.TimeText = "1730"; vm.SelectedMinutes = 90;
        vm.CreateCommand.Execute(null);
        Assert.Single(st.Data.Briefings);
        Assert.Equal(T("17:30"), st.Data.Briefings[0].StartMsk);
        Assert.Equal(T("19:00"), st.Data.Briefings[0].EndMsk);
    }

    [Fact]
    public void Duty_Edit_Dialog_Hides_Start_Now_And_Saves()
    {
        var st = Store();
        var d = st.AddDuty(T("17:00"), T("19:00"), 10, 4);
        _now = T("16:00");
        var vm = new NewDutyVM(_s, st, _state, () => _now, d);
        Assert.Equal("Изменить дежурство", vm.WindowTitle);
        Assert.False(vm.CanStartNow);
        Assert.Equal("19:00", vm.EndText);
        vm.SelectedInterval = 15;
        vm.CreateCommand.Execute(null);
        Assert.Equal(15, st.Data.Duties[0].IntervalMin);
    }

    [Fact]
    public void Schedule_Window_Lists_Statuses_And_Commands_Work()
    {
        var st = Store();
        st.AddBriefing(T("15:00"), 60);                              // идёт (сейчас 15:12)
        var d = st.AddDuty(T("18:00"), T("19:00"));                  // впереди
        bool changed = false;
        var confirms = new List<string>();
        var vm = new ScheduleVM(_s, st, _state, () => _now, t => { confirms.Add(t); return true; }, () => changed = true);

        Assert.Equal("идёт", vm.Briefings[0].StatusText);
        Assert.True(vm.Briefings[0].CanEnd);
        Assert.Equal("впереди", vm.Duties[0].StatusText);
        Assert.False(vm.Duties[0].CanEnd);

        vm.Briefings[0].EndCommand.Execute(null);
        Assert.Equal("завершён", vm.Briefings[0].StatusText);
        Assert.True(changed);
        Assert.Contains("Завершить брифинг", confirms[0]);

        vm.Duties[0].DeleteCommand.Execute(null);
        Assert.True(vm.HasNoDuties);
        Assert.Empty(st.Data.Duties);
    }

    [Fact]
    public void Schedule_Window_Declined_Confirmation_Changes_Nothing()
    {
        var st = Store();
        st.AddBriefing(T("15:00"), 60);
        var vm = new ScheduleVM(_s, st, _state, () => _now, _ => false);
        vm.Briefings[0].DeleteCommand.Execute(null);
        Assert.Single(st.Data.Briefings);
    }

    [Fact]
    public void Schedule_Window_Edit_Raises_Dialog_And_Refreshes_After_Save()
    {
        var st = Store();
        st.AddBriefing(T("18:00"), 60);
        var vm = new ScheduleVM(_s, st, _state, () => _now);
        NewBriefingVM? dialog = null;
        vm.EditBriefingRequested += d => dialog = d;
        vm.Briefings[0].EditCommand.Execute(null);
        Assert.NotNull(dialog);
        dialog!.TimeText = "2000";
        dialog.CreateCommand.Execute(null);
        Assert.Contains("20:00", vm.Briefings[0].TimeText);
    }
}
