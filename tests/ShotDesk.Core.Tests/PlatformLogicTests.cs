using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class PlatformLogicTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_pl_" + Guid.NewGuid().ToString("N"));
    public PlatformLogicTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Invalid_recognition_zones_are_replaced_by_defaults_on_load()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{\"PlateZone\":{\"X0\":1.5,\"Y0\":0.1,\"X1\":2,\"Y1\":0.2},\"PhoneZone\":{\"X0\":0.5,\"Y0\":0.5,\"X1\":0.4,\"Y1\":0.9}}");
        var s = Settings.LoadOrCreate(path);
        var d = new Settings();
        Assert.Equal(d.PlateZone.X0, s.PlateZone.X0);
        Assert.Equal(d.PhoneZone.X1, s.PhoneZone.X1);
        Assert.True(s.PlateZone.IsValid && s.PhoneZone.IsValid && s.BodycamZone.IsValid && s.BodycamDotZone.IsValid);
    }

    [Fact]
    public void Valid_custom_zone_is_kept()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{\"PlateZone\":{\"X0\":0.1,\"Y0\":0.2,\"X1\":0.6,\"Y1\":0.9}}");
        Assert.Equal(0.1, Settings.LoadOrCreate(path).PlateZone.X0);
    }

    [Fact]
    public void Old_log_files_are_removed_and_fresh_ones_kept()
    {
        var logs = Path.Combine(_dir, "logs"); Directory.CreateDirectory(logs);
        var old = Path.Combine(logs, "2020-01-01.log"); File.WriteAllText(old, "x");
        File.SetLastWriteTime(old, DateTime.Now.AddDays(-AppLog.KeepDays - 5));
        var fresh = Path.Combine(logs, "2026-10-28.log"); File.WriteAllText(fresh, "x");
        var other = Path.Combine(logs, "notes.txt"); File.WriteAllText(other, "x");
        File.SetLastWriteTime(other, DateTime.Now.AddDays(-400));
        Assert.Equal(1, AppLog.Cleanup(logs, DateTime.Now));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(other));   // чужие файлы не трогаем
    }
}
