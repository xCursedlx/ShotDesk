using System.Text.RegularExpressions;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 5.3.1: настройки — восемь разделов, своё меню у каждого стиля, «Отменить / Сохранить» только при изменениях.</summary>
public class SettingsFrameTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd_setframe_" + Guid.NewGuid().ToString("N"));
    public SettingsFrameTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    sealed class NullTrash : ITrash { public void Delete(string path) { } }

    static string App(params string[] parts) => File.ReadAllText(Path.Combine(new[] { ThemeSource.AppDir() }.Concat(parts).ToArray()));

    (Settings s, SettingsVM vm) Open()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root") };
        return (s, new SettingsVM(s, Path.Combine(_dir, "settings.json"), null));
    }

    /// <summary>Разметка раздела с номером i: от его начала до начала следующего.</summary>
    static string Section(string page, int i)
    {
        var from = page.IndexOf($"x:Name=\"Sec{i}\"", StringComparison.Ordinal);
        var to = page.IndexOf($"x:Name=\"Sec{i + 1}\"", StringComparison.Ordinal);
        return page[from..(to < 0 ? page.Length : to)];
    }

    [Fact]
    public void Menu_has_eight_sections_in_order()
    {
        var x = App("SettingsPage.xaml");
        var titles = Regex.Matches(x, "<ui:SettingsNavItem x:Name=\"Nav\\d\" Content=\"([^\"]+)\"").Select(m => m.Groups[1].Value);
        Assert.Equal("Основное|Внешний вид|Съёмка и камера|Клавиши|Напоминания|Действия и баллы|Облако|Данные", string.Join("|", titles));
        for (int i = 0; i < 8; i++) Assert.Contains($"x:Name=\"Sec{i}\"", x);
        Assert.DoesNotContain("x:Name=\"Sec8\"", x);
    }

    [Fact]
    public void Each_style_has_its_own_menu_look()
    {
        var classic = App("Theme", "Classic", "Components.xaml");
        var modern = App("Theme", "New", "Components.xaml");
        foreach (var d in new[] { classic, modern })
        {
            Assert.Contains("<Style TargetType=\"{x:Type ui:SettingsNavItem}\">", d);
            Assert.Contains("x:Key=\"SettingsNavScroll\"", d);
        }
        Assert.Contains("{TemplateBinding Caption}", modern);      // в новом стиле значок и «на что влияет»
        Assert.DoesNotContain("{TemplateBinding Caption}", classic);
    }

    [Fact]
    public void Moved_settings_are_in_their_new_sections()
    {
        var x = App("SettingsPage.xaml");
        Assert.Contains("DayShiftStartHour", Section(x, 2));
        Assert.Contains("CameraCheckMinutes", Section(x, 2));
        Assert.Contains("Tag=\"Hud\"", Section(x, 3));
        Assert.Contains("DefaultDutyIntervalMin", Section(x, 4));
        Assert.Contains("ReminderRepeatMinutes", Section(x, 4));
        foreach (var b in new[] { "Binding ShownActions", "Binding Plates", "Binding OrphanRules", "Binding Ignored", "Points.Profiles", "ShowPointsBlock" })
            Assert.Contains(b, Section(x, 5));
        var data = Section(x, 7);
        var danger = data[data.IndexOf("DangerZone", StringComparison.Ordinal)..];
        foreach (var b in new[] { "KeepWeeks", "RestoreBackupCommand", "Import_Click" }) Assert.Contains(b, danger);
    }

    [Fact]
    public void Save_bar_follows_changes()
    {
        var (s, vm) = Open();
        vm.RefreshDirty();
        Assert.False(vm.IsDirty);
        var was = vm.SoundEnabled;
        vm.SoundEnabled = !was; vm.RefreshDirty();
        Assert.True(vm.IsDirty);
        vm.SoundEnabled = was; vm.RefreshDirty();
        Assert.False(vm.IsDirty);
        vm.RefreshDirty(typing: true);                       // в поле набрано, но из него ещё не вышли
        Assert.True(vm.IsDirty);
        s.WeeklyPointsGoal += 10; vm.RefreshDirty();         // программа поменяла своё, пока страница открыта
        Assert.False(vm.IsDirty);
        var code = App("SettingsPage.xaml.cs");
        Assert.Contains("vm!.IsDirty ? Visibility.Visible : Visibility.Collapsed", code);
        Assert.Contains("Motion.FadeOut(SaveBar", code);     // уезжает так же плавно, как выезжает
        // без действий на странице сверки нет: таймер одноразовый, а не опрос
        Assert.Contains("_check.Tick += (_, _) => { _check.Stop();", code);
        Assert.Contains("e.OriginalSource is not ScrollBar", code);
    }

    [Fact]
    public void Save_bar_lies_over_the_window_and_does_not_resize_it()
    {
        var x = App("SettingsPage.xaml");
        Assert.DoesNotContain("Grid.RowSpan=\"2\" Grid.Column=\"0\"", x);
        Assert.Contains("<Border x:Name=\"SaveBar\" VerticalAlignment=\"Bottom\"", x);
        Assert.Contains("Margin=\"{StaticResource SettingsBottomRoom}\"", x);   // последние пункты можно прокрутить выше полосы

        var (_, vm) = Open();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.RefreshDirty();
        Assert.False(vm.HasBar);
        vm.SoundEnabled = !vm.SoundEnabled; vm.RefreshDirty();
        Assert.True(vm.HasBar);
        Assert.Contains("HasBar", raised);
    }

    [Fact]
    public void Close_asks_only_when_there_are_changes()
    {
        var (_, vm) = Open();
        int asked = 0, closed = 0;
        vm.ConfirmFunc = _ => { asked++; return false; };
        vm.Closed += _ => closed++;
        vm.CloseCommand.Execute(null);
        Assert.Equal(0, asked);
        Assert.Equal(1, closed);
        vm.SoundEnabled = !vm.SoundEnabled;
        vm.CloseCommand.Execute(null);
        Assert.Equal(1, asked);
        Assert.Equal(1, closed);                             // отказ: страница остаётся
    }

    [Fact]
    public void Shorter_keep_period_needs_confirmation()
    {
        var (s, vm) = Open();
        var was = s.KeepWeeks;
        var answer = false;
        vm.ConfirmFunc = _ => answer;
        vm.KeepWeeks = 2;
        Assert.False(vm.TrySave());
        Assert.Equal(was, s.KeepWeeks);
        answer = true;
        Assert.True(vm.TrySave());
        Assert.Equal(2, s.KeepWeeks);
    }

    [Fact]
    public void Revert_reopens_settings_with_saved_values_in_the_same_section()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root") };
        var now = DateTime.Parse("2026-12-08 12:00:00");
        var vm = new MainViewModel(s, new AppState(), new MoveService(s, Path.Combine(_dir, "j.json")),
            new NullTrash(), null, Path.Combine(_dir, "set.json"), Path.Combine(_dir, "state.json"), now,
            new ScheduleStore(Path.Combine(_dir, "s.json"), s));
        var asked = 0;
        vm.Confirm = _ => { asked++; return false; };
        vm.OpenSettingsCommand.Execute(null);
        var first = (SettingsVM)vm.CurrentPage!;
        var was = first.SoundEnabled;
        first.Section = 4; first.SoundEnabled = !was;
        first.RevertCommand.Execute(null);
        var second = (SettingsVM)vm.CurrentPage!;
        Assert.NotSame(first, second);
        Assert.Equal(4, second.Section);
        Assert.Equal(was, second.SoundEnabled);
        Assert.Equal(0, asked);                              // «Отменить» не переспрашивает
        second.CancelCommand.Execute(null);
        Assert.False(vm.IsPageOpen);
    }

    [Fact]
    public void General_and_look_sections_use_groups_and_cards_instead_of_lists()
    {
        var x = App("SettingsPage.xaml");
        foreach (var i in new[] { 0, 1 })
        {
            Assert.Contains("<ui:SettingsGroup", Section(x, i));
            Assert.DoesNotContain("<ComboBox", Section(x, i));
        }
        Assert.Contains("SettingsVM.DepartmentChoices", Section(x, 0));
        Assert.Contains("SelectedItem=\"{Binding Rank, Mode=TwoWay}\"", Section(x, 0));
        Assert.Contains("HudAtBottomRight", Section(x, 1));
        Assert.Contains("PlaceHudCommand", Section(x, 1));
        Assert.DoesNotContain("в разработке", x);
        var classic = App("Theme", "Classic", "Components.xaml");
        var modern = App("Theme", "New", "Components.xaml");
        foreach (var d in new[] { classic, modern })
        {
            Assert.Contains("<Style TargetType=\"{x:Type ui:SettingsColumns}\">", d);
            Assert.Contains("<Style TargetType=\"{x:Type ui:SettingsGroup}\">", d);
        }
        Assert.Contains("<Setter Property=\"Columns\" Value=\"1\"/>", classic);   // в классическом одна колонка
        Assert.Contains("<Setter Property=\"Columns\" Value=\"2\"/>", modern);
    }

    [Fact]
    public void Capture_keys_cloud_and_data_keep_every_control_in_the_new_layout()
    {
        var x = App("SettingsPage.xaml");
        foreach (var i in new[] { 2, 3, 6, 7 }) Assert.Contains("<ui:SettingsGroup", Section(x, i));
        var want = new Dictionary<int, string[]>
        {
            [2] = new[] { "OnlyWhenGameFocused", "CaptureFullScreen", "VerifyBodycamRunning", "VerifyRecordingDot", "CameraCheckMinutes",
                          "DayShiftStartHour", "NightShiftStartHour", "SaturdayNightStartHour", "SundayNightStartHour",
                          "GameProcessName", "RecheckUnsureCameraShots", "CameraRetryMinutes" },
            [3] = new[] { "Tag=\"City\"", "Tag=\"SandyShores\"", "Tag=\"Paleto\"", "Tag=\"Notes\"", "Tag=\"HadPrev\"", "Tag=\"HadNext\"", "Tag=\"Hud\"",
                          "ClearPlaceKey_Click", "ClearNotesKey_Click", "ClearStepPrev_Click", "ClearStepNext_Click", "ClearHudKey_Click", "Ctrl+Shift+P", "Ctrl+S" },
            [6] = new[] { "CloudProviderKey", "CloudRestartNote", "CloudClientId", "CloudGoogleClientId", "CloudGoogleClientSecret", "CloudSignInCommand",
                          "CloudSignOutCommand", "CloudCompleteCommand", "CloudCheckCommand", "CloudStatus", "CloudRootFolder", "CloudOnlyWhenGameIdle",
                          "ReportActions", "ReportDept", "ReportOther" },
            [7] = new[] { "InstalledText", "CheckUpdatesOnStart", "CheckUpdatesNowCommand", "UpdateSource,", "BackupEnabled", "BackupKeepDays", "BackupNowCommand",
                          "DiskWarnEnabled", "DiskMinFreeGb", "AuditScanCommand", "AuditFixCommand", "AuditReturnCommand", "AuditText", "Export_Click",
                          "CopyReportCommand", "FloorAboveZero=\"2\"", "RestoreBackupCommand", "Import_Click" },
        };
        foreach (var (i, names) in want)
        {
            var section = Section(x, i);
            foreach (var n in names) Assert.Contains(n, section);
        }
    }

    [Fact]
    public void Settings_scrollbar_lies_over_the_content_and_does_not_shift_it()
    {
        Assert.Contains("<ScrollViewer x:Name=\"Body\" Style=\"{StaticResource OverlayScroll}\"", App("SettingsPage.xaml"));
        var classic = App("Theme", "Classic", "Components.xaml");
        var style = classic[classic.IndexOf("x:Key=\"OverlayScroll\"", StringComparison.Ordinal)..];
        style = style[..style.IndexOf("</Style>", StringComparison.Ordinal)];
        Assert.DoesNotContain("ColumnDefinition", style);       // своей колонки у полосы нет
        Assert.Contains("PART_VerticalScrollBar", style);
        Assert.Contains("Margin=\"{TemplateBinding Padding}\"", style);
    }

    [Fact]
    public void One_animation_switch_covers_on_off_and_speed()
    {
        var (_, vm) = Open();
        vm.AnimationMode = 3;
        Assert.True(vm.AnimationsEnabled); Assert.Equal(2, vm.AnimationSpeed);
        vm.AnimationMode = 0;
        Assert.False(vm.AnimationsEnabled); Assert.Equal(2, vm.AnimationSpeed);   // скорость не теряется
        Assert.Equal(0, vm.AnimationMode);
        vm.AnimationMode = 1;
        Assert.True(vm.AnimationsEnabled); Assert.Equal(0, vm.AnimationSpeed);
    }

    [Fact]
    public void Hud_corner_picks_on_the_screen_diagram()
    {
        var (_, vm) = Open();
        vm.HudAtBottomLeft = true;
        Assert.Equal(HudCorner.BottomLeft, vm.HudCorner);
        vm.HudAtBottomLeft = false;                      // снятие отметки соседним переключателем ничего не меняет
        Assert.Equal(HudCorner.BottomLeft, vm.HudCorner);
        vm.HudCorner = HudCorner.Custom;
        Assert.True(vm.HudIsFree);
        Assert.False(vm.HudAtTopLeft || vm.HudAtTopRight || vm.HudAtBottomLeft || vm.HudAtBottomRight);
    }
}
