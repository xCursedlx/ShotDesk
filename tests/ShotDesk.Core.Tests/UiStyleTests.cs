using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 2.1: выбор стиля интерфейса (классический / новый) в настройках, применяется после перезапуска.</summary>
public class UiStyleTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-uistyle-" + Guid.NewGuid().ToString("N"));
    public UiStyleTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Default_is_classic_and_unknown_values_fall_back_to_classic()
    {
        Assert.Equal(UiStyles.Classic, new Settings().UiStyle);
        Assert.Equal(UiStyles.New, UiStyles.Normalize(" New "));
        Assert.Equal(UiStyles.Classic, UiStyles.Normalize("fancy"));
        Assert.Equal(UiStyles.Classic, UiStyles.Normalize(null));

        var path = Path.Combine(_dir, "settings.json");
        new Settings { RootFolder = _dir, UiStyle = "fancy" }.Save(path);
        Assert.Equal(UiStyles.Classic, Settings.Load(path).UiStyle);
        new Settings { RootFolder = _dir, UiStyle = UiStyles.New }.Save(path);
        Assert.Equal(UiStyles.New, Settings.Load(path).UiStyle);
    }

    [Fact]
    public void Changing_style_asks_for_restart_and_is_saved()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root") };
        var vm = new SettingsVM(s, Path.Combine(_dir, "settings.json"), null) { ActiveUiStyle = UiStyles.Classic };
        Assert.False(vm.UiStyleChanged);
        vm.UiStyle = UiStyles.New;
        Assert.True(vm.UiStyleChanged);
        Assert.Contains("перезапуска", vm.UiStyleNote);

        SettingsSaveResult? result = null;
        vm.Saved += r => result = r;
        Assert.True(vm.TrySave(), vm.Error);
        Assert.NotNull(result);
        Assert.True(result!.RestartRequired);
        Assert.True(result.UiStyleChanged);
        Assert.False(result.CloudProviderChanged);
        Assert.Equal(UiStyles.New, s.UiStyle);
    }

    [Fact]
    public void Same_style_as_running_does_not_ask_for_restart()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root"), UiStyle = UiStyles.New };
        var vm = new SettingsVM(s, Path.Combine(_dir, "settings.json"), null) { ActiveUiStyle = UiStyles.New };
        Assert.False(vm.UiStyleChanged);
        SettingsSaveResult? result = null;
        vm.Saved += r => result = r;
        Assert.True(vm.TrySave(), vm.Error);
        Assert.False(result!.UiStyleChanged);
        Assert.False(result.RestartRequired);
    }

    [Fact]
    public void New_style_dictionaries_take_the_classic_places()
    {
        var dir = ThemeSource.AppDir();
        foreach (var name in new[] { "Controls", "Components" })
        {
            var file = Path.Combine(dir, "Theme", "New", name + ".xaml");
            Assert.True(File.Exists(file), "нет Theme/New/" + name + ".xaml");
            // новый стиль надстраивается над классическим: всё, что не переопределено, берётся оттуда
            Assert.Contains("Source=\"/ShotDesk;component/Theme/Classic/" + name + ".xaml\"", File.ReadAllText(file));
        }
        var loader = File.ReadAllText(Path.Combine(dir, "UiStyleLoader.cs"));
        Assert.Contains("Theme/New/", loader);
        var app = File.ReadAllText(Path.Combine(dir, "App.xaml.cs"));
        var apply = app.IndexOf("UiStyleLoader.Apply(this, settings.UiStyle)", StringComparison.Ordinal);
        var firstWindow = app.IndexOf("new MainWindow", StringComparison.Ordinal);
        Assert.True(apply > 0 && apply < firstWindow, "стиль должен подключаться до создания окон");
    }

    [Fact]
    public void Style_is_picked_with_two_preview_cards()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root") };
        var vm = new SettingsVM(s, Path.Combine(_dir, "settings.json"), null);
        Assert.True(vm.UiStyleIsClassic);
        vm.UiStyleIsNew = true;
        Assert.Equal(UiStyles.New, vm.UiStyle);
        Assert.False(vm.UiStyleIsClassic);
        vm.UiStyleIsNew = false;                           // снятие отметки (соседняя карточка) само стиль не меняет
        Assert.Equal(UiStyles.New, vm.UiStyle);

        var dir = ThemeSource.AppDir();
        var page = File.ReadAllText(Path.Combine(dir, "SettingsPage.xaml"));
        Assert.Contains("IsChecked=\"{Binding UiStyleIsClassic, Mode=TwoWay}\"", page);
        Assert.Contains("IsChecked=\"{Binding UiStyleIsNew, Mode=TwoWay}\"", page);
        Assert.Contains("<ui:UiStylePreview Kind=\"classic\"/>", page);
        Assert.Contains("<ui:UiStylePreview Kind=\"new\"/>", page);
        Assert.DoesNotContain("SettingsVM.UiStyleChoices", page);      // не выпадающий список среди остальных
        var comp = File.ReadAllText(Path.Combine(dir, "Theme", "Classic", "Components.xaml"));
        Assert.Contains("x:Key=\"ChoiceCard\" TargetType=\"RadioButton\"", comp);
        Assert.Contains("TargetType=\"{x:Type ui:UiStylePreview}\"", comp);
    }
}
