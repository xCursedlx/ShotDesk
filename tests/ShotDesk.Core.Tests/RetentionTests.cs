using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Автоудаление старых недель: насовсем, но только подтверждённое и только то, что положено.</summary>
public class RetentionTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_ret_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s = new();
    static readonly DateTime Now = new(2026, 11, 2, 12, 0, 0);   // понедельник

    public RetentionTests() { Directory.CreateDirectory(_root); _s.RootFolder = _root; _s.KeepWeeks = 8; _s.RetentionConfirmed = true; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string Put(string rel)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[] { 1, 2, 3 });
        return p;
    }

    string Shot(string week, string time) => Put(Path.Combine(week, "Ранг_07", "Таблетки", "Город", $"{time}_Таблетка_Город.png"));

    [Fact]
    public void Nothing_is_deleted_until_the_term_is_confirmed()
    {
        var old = Shot("25.08_31.08", "2026-08-26_10-00-00");
        _s.RetentionConfirmed = false;
        Assert.False(ScreenshotRetention.Enabled(_s));
        Assert.Equal(0, ScreenshotRetention.Run(_s, Now).WeeksDeleted);
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void Whole_old_week_goes_with_actions_duties_and_briefings_but_fresh_week_stays()
    {
        var a = Shot("25.08_31.08", "2026-08-26_10-00-00");
        var b = Put(Path.Combine("25.08_31.08", _s.BriefingFolder, "Бриф", "2026-08-26_10-00-00_Таблетка_Город.png"));
        var d = Put(Path.Combine("25.08_31.08", _s.DutyFolder, "Деж", "2026-08-27_20-00-00_Дежурство_Город.png"));
        var fresh = Shot("26.10_01.11", "2026-10-30_10-00-00");

        var r = ScreenshotRetention.Run(_s, Now);

        Assert.Equal(1, r.WeeksDeleted);
        Assert.Equal(3, r.FilesDeleted);
        Assert.False(Directory.Exists(Path.Combine(_root, "25.08_31.08")));
        Assert.True(File.Exists(fresh));
        Assert.False(File.Exists(a)); Assert.False(File.Exists(b)); Assert.False(File.Exists(d));
    }

    [Fact]
    public void Week_is_old_only_when_its_last_day_is_past_the_term()
    {
        // 8 недель = 56 дней: граница 2026-09-07 12:00. Неделя 31.08–06.09 закончилась раньше, 07.09–13.09 ещё нет
        Shot("31.08_06.09", "2026-09-01_10-00-00");
        Shot("07.09_13.09", "2026-09-08_10-00-00");
        var names = ScreenshotRetention.Expired(_s, Now, 8).Select(w => w.Name).ToList();
        Assert.Equal(new[] { "31.08_06.09" }, names);
    }

    [Fact]
    public void Week_with_unreviewed_frames_is_kept_and_reported_as_blocked()
    {
        var a = Shot("25.08_31.08", "2026-08-26_10-00-00");
        var review = Put(Path.Combine("25.08_31.08", _s.ReviewFolder, "2026-08-26_10-00-00_Проверка_Город.png"));

        var r = ScreenshotRetention.Run(_s, Now);

        Assert.Equal(0, r.WeeksDeleted);
        Assert.True(File.Exists(a)); Assert.True(File.Exists(review));
        var blocked = Assert.Single(r.Blocked);
        Assert.Equal("25.08_31.08", blocked.Name);
        Assert.Equal(1, blocked.Review);

        File.Delete(review);                                            // кадры разобрали: следующая чистка забирает неделю
        Assert.Equal(1, ScreenshotRetention.Run(_s, Now).WeeksDeleted);
        Assert.False(Directory.Exists(Path.Combine(_root, "25.08_31.08")));
    }

    [Fact]
    public void Incoming_custom_folders_and_foreign_files_are_never_touched()
    {
        var incoming = Put(Path.Combine(_s.IncomingFolder, "2026-08-26_10-00-00.png"));
        var custom = Put(Path.Combine("Документы", "2026-08-26_10-00-00_Справка_Город.png"));
        Shot("25.08_31.08", "2026-08-26_10-00-00");
        var note = Put(Path.Combine("25.08_31.08", "заметка.txt"));

        var r = ScreenshotRetention.Run(_s, Now);

        Assert.True(File.Exists(incoming)); Assert.True(File.Exists(custom));
        Assert.True(File.Exists(note));                                  // чужой файл остаётся, а с ним и неделя
        Assert.Equal(1, r.FilesDeleted);
        Assert.Equal(0, r.WeeksDeleted);
    }

    [Fact]
    public void Zero_weeks_means_never_and_drive_root_or_missing_root_is_refused()
    {
        Shot("25.08_31.08", "2026-08-26_10-00-00");
        _s.KeepWeeks = 0;
        Assert.False(ScreenshotRetention.Enabled(_s));
        Assert.Empty(ScreenshotRetention.Expired(_s, Now, 0));

        _s.RootFolder = Path.Combine(_root, "нет такой");
        Assert.Empty(ScreenshotRetention.Expired(_s, Now, 8));
        _s.RootFolder = Path.GetPathRoot(_root)!;
        Assert.Empty(ScreenshotRetention.Expired(_s, Now, 8));
    }

    [Fact]
    public void Week_end_year_is_taken_from_the_shots_across_new_year()
    {
        Assert.Equal(new DateTime(2026, 1, 4), ScreenshotRetention.WeekEnd("29.12_04.01", new DateTime(2026, 1, 2)));
        Assert.Equal(new DateTime(2025, 1, 5), ScreenshotRetention.WeekEnd("30.12_05.01", new DateTime(2024, 12, 31)));
        Assert.Null(ScreenshotRetention.WeekEnd("Документы", Now));
    }

    [Fact]
    public void Settings_keep_weeks_default_range_and_confirmation_survive_load()
    {
        Assert.Equal(8, new Settings().KeepWeeks);
        Assert.False(new Settings().RetentionConfirmed);                 // по умолчанию не подтверждено
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, "{\"KeepWeeks\":0,\"RetentionConfirmed\":true,\"PointsVersion\":2}");
        var s = Settings.LoadOrCreate(path);
        Assert.Equal(0, s.KeepWeeks); Assert.True(s.RetentionConfirmed);
        File.WriteAllText(path, "{\"KeepWeeks\":1,\"PointsVersion\":2}");
        Assert.Equal(8, Settings.LoadOrCreate(path).KeepWeeks);          // 1 неделя — слишком мало: возвращается 8
    }
}
