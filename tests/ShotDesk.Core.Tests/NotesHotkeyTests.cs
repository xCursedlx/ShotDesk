using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class NotesHotkeyTests
{
    [Fact]
    public void Notes_hotkey_needs_modifier_differs_from_others_and_saves()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sdnk_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { Department = Department.HAD, RootFolder = dir };
            Assert.Equal("", s.NotesHotkey);
            var vm = new SettingsVM(s, Path.Combine(dir, "settings.json"), null);
            Assert.False(vm.HasNotesHotkey);
            Assert.Equal("", vm.Validate());          // не назначена — можно

            vm.NotesHotkey = "F8";
            Assert.Contains("Ctrl", vm.Validate());   // без модификатора нельзя: клавиша глобальная
            vm.NotesHotkey = vm.HotkeyCity;
            Assert.Contains("совпадает", vm.Validate());
            vm.NotesHotkey = "Ctrl+Alt+N";
            Assert.True(vm.HasNotesHotkey);
            Assert.Equal("", vm.Validate());
            Assert.True(vm.TrySave());
            Assert.Equal("Ctrl+Alt+N", s.NotesHotkey);

            vm.NotesHotkey = "";
            Assert.True(vm.TrySave());
            Assert.Equal("", s.NotesHotkey);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Notes_window_on_a_disconnected_monitor_is_detected_as_lost()
    {
        var areas = new List<RectD> { new(0, 0, 1920, 1040) };
        Assert.True(NotesLayout.IsOnScreen(new RectD(1500, 100, 400, 700), areas));
        Assert.False(NotesLayout.IsOnScreen(new RectD(2100, 100, 400, 700), areas));      // стоит на втором мониторе, которого больше нет
        Assert.False(NotesLayout.IsOnScreen(new RectD(1900, 100, 400, 700), areas));      // торчит из-за края меньше, чем на полоску 120 пунктов
        Assert.True(NotesLayout.IsOnScreen(new RectD(2100, 100, 400, 700), new List<RectD> { areas[0], new(1920, 0, 1920, 1040) }));
        // и при следующем запуске окно возвращается на оставшийся экран
        var saved = new WindowBounds(new RectD(2100, 100, 400, 700));
        var back = NotesLayout.Restore(saved, areas, new RectD(100, 100, 1280, 720));
        Assert.True(NotesLayout.IsOnScreen(back, areas));
    }
}
