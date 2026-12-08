using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class MaintenanceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_mt_" + Guid.NewGuid().ToString("N"));
    public MaintenanceTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Quiet_mode_runs_until_time_and_can_be_stopped()
    {
        var q = new QuietMode();
        var t = DateTime.Parse("2026-10-26 20:00:00");
        Assert.False(q.IsActive(t));
        Assert.Null(q.Text(t));
        q.Start(30, t);
        Assert.True(q.IsActive(t.AddMinutes(29)));
        Assert.Equal("Не мешать до 20:30", q.Text(t));
        Assert.False(q.IsActive(t.AddMinutes(30)));
        q.Start(60, t); q.Stop();
        Assert.False(q.IsActive(t));
    }

    [Fact]
    public void Backup_once_a_day_keeps_only_last_n_and_copies_existing_files()
    {
        var s = new Settings { BackupKeepDays = 3 };
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(_dir, "schedule.json"), "[]");
        var b = new BackupService(_dir, s);
        var d1 = b.RunIfDue(DateTime.Parse("2026-10-20 10:00:00"));
        Assert.NotNull(d1);
        Assert.True(File.Exists(Path.Combine(d1!, "settings.json")));
        Assert.True(File.Exists(Path.Combine(d1, "schedule.json")));
        Assert.False(File.Exists(Path.Combine(d1, "state.json")));        // файла нет — не копируется
        Assert.Null(b.RunIfDue(DateTime.Parse("2026-10-20 18:00:00")));  // в тот же день повторно не делается
        for (int day = 21; day <= 24; day++) b.RunIfDue(DateTime.Parse($"2026-10-{day} 09:00:00"));
        var left = Directory.GetDirectories(b.BackupsDir).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Assert.Equal(3, left.Count);
        Assert.StartsWith("2026-10-22", left[0]);
        Assert.StartsWith("2026-10-24", left[2]);
    }

    [Fact]
    public void Backup_list_is_newest_first_and_restore_returns_files_with_safety_copy()
    {
        var s = new Settings { BackupKeepDays = 10 };
        var b = new BackupService(_dir, s);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "старое");
        b.Create(DateTime.Parse("2026-10-20 10:00:00"));
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "новое");
        b.Create(DateTime.Parse("2026-10-21 11:30:00"));
        var list = b.List();
        Assert.Equal(2, list.Count);
        Assert.Equal("21.10.2026 11:30", list[0].Title);
        Assert.Contains("settings.json", list[1].Files);

        b.Restore(list[1].Name, DateTime.Parse("2026-10-22 09:00:00"));
        Assert.Equal("старое", File.ReadAllText(Path.Combine(_dir, "settings.json")));   // вернулось
        var after = b.List();
        Assert.Equal(3, after.Count);                                                    // добавилась страховочная копия
        Assert.Equal("новое", File.ReadAllText(Path.Combine(b.BackupsDir, after[0].Name, "settings.json")));
        Assert.Throws<DirectoryNotFoundException>(() => b.Restore("нет-такой", DateTime.Now));
    }

    [Fact]
    public void Backup_disabled_does_nothing_and_manual_create_never_overwrites()
    {
        var s = new Settings { BackupEnabled = false };
        var b = new BackupService(_dir, s);
        Assert.Null(b.RunIfDue(DateTime.Parse("2026-10-20 10:00:00")));
        var t = DateTime.Parse("2026-10-20 10:00:00");
        var a = b.Create(t); var c = b.Create(t);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void Disk_warning_below_threshold_once_per_six_hours_and_can_be_disabled()
    {
        var s = new Settings { DiskMinFreeGb = 5 };
        var w = new DiskWatcher(s);
        var t = DateTime.Parse("2026-10-26 20:00:00");
        long gb(double g) => (long)(g * 1024 * 1024 * 1024);
        Assert.False(w.ShouldWarn(gb(50), t));
        Assert.True(w.ShouldWarn(gb(3), t));
        Assert.False(w.ShouldWarn(gb(3), t.AddHours(1)));
        Assert.True(w.ShouldWarn(gb(3), t.AddHours(7)));
        s.DiskWarnEnabled = false;
        Assert.False(w.ShouldWarn(gb(1), t.AddDays(3)));
        Assert.Equal("Свободно 3.5 ГБ на диске C:", DiskWatcher.Describe(gb(3.5), "C:"));
    }

    [Fact]
    public void Report_hides_google_client_secret()
    {
        var s = new Settings { CloudGoogleClientSecret = "GOCSPX-секрет-12345" };
        var text = DiagnosticReport.Build("1.0", "Windows 11", s, "2560x1600", true, null, Array.Empty<string>(), Array.Empty<string>(), @"C:\Users\Ivan", "Ivan");
        Assert.DoesNotContain("GOCSPX", text);
        Assert.Contains("(скрыт)", text);
        Assert.Equal("GOCSPX-секрет-12345", s.CloudGoogleClientSecret);   // сами настройки не тронуты
    }

    [Fact]
    public void Report_hides_user_profile_and_name()
    {
        var s = new Settings { RootFolder = @"C:\Users\Ivan\Documents\ShotDesk" };
        var text = DiagnosticReport.Build("1.0", "Windows 11", s, "2560x1600", true, 20L * 1024 * 1024 * 1024,
            new[] { "10:00:00 ошибка в C:\\Users\\Ivan\\AppData" }, new[] { "камера включена" }, @"C:\Users\Ivan", "Ivan");
        Assert.DoesNotContain("Ivan", text);
        Assert.Contains("%USERPROFILE%", text);
        Assert.Contains("Версия: 1.0", text);
        Assert.Contains("камера включена", text);
        Assert.Contains("20.0 ГБ", text);
    }
}
