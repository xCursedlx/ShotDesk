using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class ThemeTests
{
    static DateTime At(int h, int m = 0) => new(2026, 10, 15, h, m, 0);

    [Fact]
    public void Auto_theme_follows_shift_by_msk()
    {
        var s = new Settings();
        Assert.False(ThemeRules.IsNight(s, At(12)));
        Assert.False(ThemeRules.IsNight(s, At(21, 59)));
        Assert.True(ThemeRules.IsNight(s, At(22)));
        Assert.True(ThemeRules.IsNight(s, At(3)));
        Assert.True(ThemeRules.IsNight(s, At(8)));
        Assert.False(ThemeRules.IsNight(s, At(12)));
        Assert.True(ThemeRules.IsNight(s, At(11, 59)));
    }

    [Fact]
    public void Manual_theme_ignores_time_and_follows_changed_boundaries()
    {
        var s = new Settings { ThemeMode = ThemeMode.Day };
        Assert.False(ThemeRules.IsNight(s, At(3)));
        s.ThemeMode = ThemeMode.Night;
        Assert.True(ThemeRules.IsNight(s, At(15)));
        s.ThemeMode = ThemeMode.Auto; s.NightShiftStartHour = 20;
        Assert.True(ThemeRules.IsNight(s, At(20, 30)));
    }

    [Fact]
    public void Theme_mode_is_saved_and_editable_in_settings()
    {
        var path = Path.Combine(Path.GetTempPath(), "sd_theme_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new Settings { RootFolder = Path.GetTempPath() };
            var vm = new SettingsVM(s, path, null);
            Assert.Equal(ThemeMode.Auto, vm.ThemeMode);
            Assert.Equal(3, SettingsVM.ThemeChoices.Count);
            Assert.Equal(ThemeScheme.Dark, vm.ThemeScheme);
            vm.ThemeScheme = ThemeScheme.Light;
            vm.ThemeMode = ThemeMode.Night;
            Assert.True(vm.TrySave());
            Assert.Equal(ThemeMode.Night, s.ThemeMode);
            Assert.Equal(ThemeMode.Night, Settings.Load(path).ThemeMode);
            Assert.Equal(ThemeScheme.Light, s.ThemeScheme);
            Assert.Equal(ThemeScheme.Light, Settings.Load(path).ThemeScheme);
        }
        finally { try { File.Delete(path); } catch { } }
    }
}
