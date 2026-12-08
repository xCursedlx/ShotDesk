using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Этап 4 ревью: отчёт, сохранение настроек.</summary>
public class ReleasePrepTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_rp_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly string _path;
    static readonly DateTime Now = DateTime.Parse("2026-10-15 20:00:00");
    public ReleasePrepTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
        _path = Path.Combine(_dir, "settings.json");
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class BadAuto : IAutoStart
    {
        public bool IsEnabled => false;
        public void Set(bool enabled) => throw new InvalidOperationException("реестр закрыт");
    }

    [Fact]
    public void Autostart_failure_does_not_undo_a_saved_settings_file()
    {
        var vm = new SettingsVM(_s, _path, new BadAuto());
        SettingsSaveResult? res = null; bool closed = false;
        vm.Saved += r => res = r; vm.Closed += _ => closed = true;
        vm.Rank = 9; vm.AutoStartEnabled = true;
        Assert.True(vm.TrySave());
        Assert.True(File.Exists(_path));
        Assert.Equal(9, _s.Rank);
        Assert.NotNull(res);
        Assert.Contains("Автозапуск", res!.Warning);
        Assert.True(closed);
    }

    [Fact]
    public void Relative_screenshot_folder_is_rejected()
    {
        var vm = new SettingsVM(_s, _path, null) { RootFolder = "Shots" };
        Assert.Contains("полный путь", vm.Validate());
        Assert.False(vm.TrySave());
    }

    [Fact]
    public void Unwritable_new_screenshot_folder_is_rejected_and_nothing_saved()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "x");                          // внутри файла папку создать нельзя
        var vm = new SettingsVM(_s, _path, null) { RootFolder = Path.Combine(blocker, "sub") };
        Assert.False(vm.TrySave());
        Assert.Contains("Нельзя записать", vm.Error);
        Assert.False(File.Exists(_path));
        Assert.Equal(Path.Combine(_dir, "root"), _s.RootFolder);
    }

    [Fact]
    public void Unchanged_folder_is_not_probed()
    {
        var vm = new SettingsVM(_s, _path, null) { Rank = 3 };
        Assert.True(vm.TrySave());
        Assert.False(Directory.Exists(_s.RootFolder));            // папку не трогали: её не меняли
    }

    [Fact]
    public void Backups_list_is_read_once_until_refreshed()
    {
        int calls = 0;
        var vm = new SettingsVM(_s, _path, null)
        {
            ListBackupsFunc = () => { calls++; return new[] { new BackupInfo("a", null, new List<string>()) }; },
        };
        _ = vm.Backups; _ = vm.HasBackups; _ = vm.Backups;
        Assert.Equal(1, calls);
        vm.RefreshBackups();
        _ = vm.Backups;
        Assert.Equal(2, calls);
    }

    ReportVM Report(AppState? st = null, string? statePath = null) =>
        new(_s, st ?? new AppState(), statePath ?? Path.Combine(_dir, "state.json"), null, () => Now);

    [Fact]
    public void Counter_is_clamped_to_a_safe_maximum()
    {
        var vm = Report();
        var c = vm.Counters[0];
        c.Count = 2_000_000_000;
        Assert.Equal(CounterInputVM.MaxCount, c.Count);
        Assert.True(c.Sum >= 0);
        c.Count = -5;
        Assert.Equal(0, c.Count);
    }

    [Fact]
    public void Delayed_persist_writes_once_on_flush()
    {
        var state = Path.Combine(_dir, "state.json");
        var vm = Report(statePath: state);
        vm.PersistDelayMs = 60000;
        var c = vm.Counters[0];
        for (int i = 0; i < 10; i++) c.Count++;
        Assert.False(File.Exists(state));                          // пауза ещё не прошла
        vm.FlushPending();
        Assert.True(File.Exists(state));
        Assert.Equal(10, AppState.Load(state).GetManual(vm.SelectedWeek, c.Id));
    }

    [Fact]
    public void Failed_persist_is_shown_in_the_report()
    {
        var blocker = Path.Combine(_dir, "blk");
        File.WriteAllText(blocker, "x");
        var vm = Report(statePath: Path.Combine(blocker, "state.json"));
        vm.Counters[0].Count = 3;
        Assert.StartsWith("Не удалось сохранить", vm.Info);
        Assert.Equal(3, vm.Counters[0].Count);
    }

    [Fact]
    public void Unreadable_root_does_not_stop_the_report_from_opening()
    {
        var blocker = Path.Combine(_dir, "rootfile");
        File.WriteAllText(blocker, "x");
        _s.RootFolder = blocker;                                   // «папка» — на деле файл
        var vm = Report();
        Assert.True(vm.Weeks.Count > 0);
    }
}
