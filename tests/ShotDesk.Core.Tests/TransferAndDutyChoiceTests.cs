using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Перенос кадра в дежурство и в брифинг: правила MoveService и переключатель «Куда» в панели переноса.</summary>
public class TransferAndDutyChoiceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_sd27_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly ScheduleStore _store;
    readonly MoveService _mover;
    static readonly DateTime T0 = DateTime.Parse("2026-10-26 17:00:00");

    public TransferAndDutyChoiceTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
        _store = new ScheduleStore(Path.Combine(_dir, "schedule.json"), _s);
        _mover = new MoveService(_s, Path.Combine(_dir, "journal.json"), _store);
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string Review(DateTime t)
    {
        var dir = Path.Combine(_s.RootFolder, TimeRules.WeekFolder(t, null), _s.ReviewFolder);
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, $"{t:yyyy-MM-dd_HH-mm-ss}_Проверка_Город.png");
        File.WriteAllBytes(p, new byte[] { 1, 2, 3 });
        return p;
    }

    [Fact]
    public void Plan_to_duty_points_into_duty_folder_and_renames_review_label()
    {
        var d = _store.AddDuty(T0, T0.AddHours(1));
        var shot = Review(T0.AddMinutes(30));
        var plan = _mover.PlanToDuty(shot, d.Name);
        Assert.True(plan.CanMove);
        Assert.Equal(Path.Combine(_s.RootFolder, d.Week, _s.DutyFolder, d.Name, Path.GetFileName(shot).Replace("_Проверка_", "_" + _s.DutyLabel + "_")), plan.DestPath);
        Assert.False(_mover.PlanToDuty(shot, "нет такого").CanMove);
        var moved = _mover.Execute(plan);
        Assert.True(File.Exists(moved));
        Assert.False(_mover.PlanToDuty(moved, d.Name).CanMove);   // уже лежит в этом дежурстве
    }

    [Fact]
    public void Duties_at_shot_time_include_last_slot_window()
    {
        var d = _store.AddDuty(T0, T0.AddHours(1));
        Assert.Single(_mover.DutiesAt(Review(T0.AddMinutes(30))));
        Assert.Single(_mover.DutiesAt(Review(T0.AddHours(1).AddMinutes(2))));     // окно последнего слота ещё открыто
        Assert.Empty(_mover.DutiesAt(Review(T0.AddHours(3))));
        Assert.Equal(d.Name, _mover.Duties()[0].Name);
    }

    [Fact]
    public void Duty_choice_takes_the_one_that_was_running_or_asks_about_outside_shots()
    {
        var d = _store.AddDuty(T0, T0.AddHours(1));
        var inside = Review(T0.AddMinutes(20));
        Assert.Equal(d.Name, DutyChoice.Choose(_mover, inside, null, null, out _));
        var outside = Review(T0.AddHours(4));
        Assert.Null(DutyChoice.Choose(_mover, outside, _ => false, null, out var msg));
        Assert.Contains("вне дежурства", msg);
        Assert.Equal(d.Name, DutyChoice.Choose(_mover, outside, _ => true, list => list[0], out _));
        var empty = new MoveService(_s, Path.Combine(_dir, "j2.json"), new ScheduleStore(Path.Combine(_dir, "none.json"), _s));
        Assert.Null(DutyChoice.Choose(empty, inside, null, null, out var none));
        Assert.Contains("Дежурств пока нет", none);
    }

    TransferVM Panel(string shot)
    {
        var sg = _mover.Suggest(shot);
        var weeks = new[] { TimeRules.WeekFolder(T0, null) };
        return new TransferVM(_mover, _s, shot, sg.Draft, sg.Origins, weeks);
    }

    [Fact]
    public void Transfer_panel_switches_between_action_briefing_and_duty()
    {
        var d = _store.AddDuty(T0, T0.AddHours(1));
        var b = _store.AddBriefing(T0.AddMinutes(-40), 30);
        var shot = Review(T0.AddMinutes(30));
        var p = Panel(shot);
        Assert.True(p.IsActionMode);
        Assert.Contains("Всё подставлено", p.HintText);

        p.IsDutyMode = true;
        Assert.Equal(TransferTarget.Duty, p.Target);
        Assert.False(p.IsActionMode);
        Assert.Equal(d.Name, p.SelectedDuty);
        Assert.True(p.CanApply);
        Assert.Contains(d.Name, p.PathText);
        Assert.False(p.HasNotes);

        p.IsBriefingMode = true;
        Assert.False(p.IsDutyMode);
        Assert.Equal(b.Name, p.Briefings[0].Value);
        Assert.True(p.CanApply);
        Assert.True(p.HasNotes);                               // в 17:30 брифинга уже не было: предупреждение
        Assert.Contains("брифинга не было", p.Notes[0]);

        p.IsDutyMode = true;
        string? dest = null;
        p.Closed += x => dest = x;
        p.ApplyCommand.Execute(null);
        Assert.NotNull(dest);
        Assert.True(File.Exists(dest));
        Assert.Contains(_s.DutyFolder, dest!);
    }

    [Fact]
    public void Transfer_panel_reports_empty_lists_and_can_go_back_to_action()
    {
        var shot = Review(T0.AddMinutes(30));
        var p = Panel(shot);
        p.IsBriefingMode = true;
        Assert.True(p.HasError);
        Assert.False(p.CanApply);
        Assert.Contains("Брифингов пока нет", p.ErrorText);
        p.IsDutyMode = true;
        Assert.Contains("Дежурств пока нет", p.ErrorText);
        p.IsActionMode = true;
        Assert.Equal(TransferTarget.Action, p.Target);
        Assert.DoesNotContain("пока нет", p.ErrorText);
    }

    // ---- вёрстка и анимации (WPF здесь не собирается: проверяем связность файлов) ----

    static string AppFile(string name)
    {
        var starts = new List<string> { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        if (Environment.GetEnvironmentVariable("SHOTDESK_ROOT") is { Length: > 0 } env) starts.Add(env);
        foreach (var start in starts)
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            {
                var p = Path.Combine(d.FullName, "src", "ShotDesk.App", name);
                if (File.Exists(p)) return File.ReadAllText(p);
            }
        throw new FileNotFoundException(name);
    }

    [Fact]
    public void Transfer_choices_cover_all_targets_in_order()
    {
        var shot = Review(T0.AddMinutes(30));
        var p = Panel(shot);
        Assert.Equal(new[] { TransferTarget.Action, TransferTarget.Briefing, TransferTarget.Duty }, p.TargetChoices.Select(c => c.Value).ToArray());
        p.Target = TransferTarget.Duty;
        Assert.True(p.IsDutyMode);
        Assert.False(p.IsBriefingMode);
    }

    [Fact]
    public void Animated_elements_exist_in_xaml_and_are_used_by_code_behind()
    {
        var xaml = AppFile("MainWindow.xaml");
        var code = AppFile("MainWindow.xaml.cs");
        foreach (var name in new[] { "TrModeList", "TrPill", "TrPillText", "TrSegHost", "TrBriefingRow", "TrDutyRow", "TrActionFields",
                                     "PreviewPanel", "PreviewBody", "TransferPanel", "StatusLine", "ThumbList" })
            Assert.Contains($"x:Name=\"{name}\"", xaml);
        foreach (var name in new[] { "TrModeList", "TrPill", "TrPillText", "TrSegHost", "TrBriefingRow", "TrDutyRow", "TrActionFields",
                                     "PreviewPanel", "PreviewBody", "TransferPanel", "StatusLine", "ThumbList" })
            Assert.Contains(name, code);
        Assert.Contains("x:Name=\"FrameImage\"", AppFile("ReviewPage.xaml"));
        Assert.Contains("FrameImage", AppFile("ReviewPage.xaml.cs"));
    }

    [Fact]
    public void Segment_and_attention_styles_are_defined_and_used()
    {
        var theme = ThemeSource.All();
        Assert.Contains("x:Key=\"SegItemFill\"", theme);
        Assert.Contains("x:Key=\"AttentionButton\"", theme);
        Assert.DoesNotContain("ModeTab", theme);
        var main = AppFile("MainWindow.xaml");
        Assert.Contains("StaticResource SegItemFill", main);
        Assert.Contains("StaticResource AttentionButton", main);
        Assert.DoesNotContain("ModeTab", main);
    }
}
