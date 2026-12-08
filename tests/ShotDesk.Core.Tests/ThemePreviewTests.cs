using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Тема в настройках видна сразу, а без сохранения возвращается прежняя.</summary>
public class ThemePreviewTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_theme_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public ThemePreviewTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), ThemeScheme = ThemeScheme.Dark, ThemeMode = ThemeMode.Auto };
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class NullTrash : ITrash { public void Delete(string path) { } }

    MainViewModel Vm() => new(_s, new AppState(), new MoveService(_s, Path.Combine(_dir, "j.json")), new NullTrash(), null,
        Path.Combine(_dir, "set.json"), Path.Combine(_dir, "state.json"), DateTime.Parse("2026-10-14 18:49:00"),
        new ScheduleStore(Path.Combine(_dir, "sch.json"), _s));

    [Fact]
    public void Choice_is_previewed_until_settings_are_left()
    {
        var vm = Vm();
        SettingsVM? page = null;
        var seen = new List<(ThemeMode, ThemeScheme)?>();
        vm.SettingsRequested += p => page = p;
        vm.ThemePreviewChanged += () => seen.Add(vm.ThemePreview);

        vm.OpenSettingsCommand.Execute(null);
        page!.ThemeScheme = ThemeScheme.Light;
        Assert.Equal((ThemeMode.Auto, ThemeScheme.Light), seen[^1]);
        page.ThemeMode = ThemeMode.Night;
        Assert.Equal((ThemeMode.Night, ThemeScheme.Light), seen[^1]);
        Assert.Equal(ThemeScheme.Dark, _s.ThemeScheme);          // настройки ещё не сохранены

        page.RevertCommand.Execute(null);                        // «Отменить»
        Assert.Equal((ThemeMode.Auto, ThemeScheme.Dark), seen[^1]);

        page!.ThemeScheme = ThemeScheme.Light;
        page.ConfirmFunc = _ => true;
        page.CloseCommand.Execute(null);
        Assert.Null(vm.ThemePreview);
        Assert.Null(seen[^1]);
    }

    [Fact]
    public void App_code_names_the_theme_mode_in_full()
    {
        // в WPF есть свой System.Windows.ThemeMode: короткое имя рядом с ним не собирается (CS0104)
        foreach (var file in Directory.EnumerateFiles(ThemeSource.AppDir(), "*.cs", SearchOption.AllDirectories))
        {
            var code = File.ReadAllText(file);
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || !code.Contains("using System.Windows;")) continue;
            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(code, @"(?<![\w.])ThemeMode\b"), Path.GetFileName(file));
        }
    }

    [Fact]
    public void Runtime_tick_does_not_undo_the_preview()
    {
        var runtime = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "AppRuntime.cs"));
        Assert.Contains("ThemeManager.Update(_s, now, _vm.ThemePreview)", runtime);
    }
}
