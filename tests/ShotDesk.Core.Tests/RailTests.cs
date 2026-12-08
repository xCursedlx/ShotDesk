using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 2.2: каркас нового стиля — боковая панель разделов вместо кнопок в шапке, страницы справа от неё.</summary>
public class RailTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-rail-" + Guid.NewGuid().ToString("N"));
    public RailTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static string Main => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "MainWindow.xaml"));

    [Fact]
    public void Page_maps_to_rail_section()
    {
        Assert.Equal(MainViewModel.SectionFrames, MainViewModel.SectionOf(null));
        Assert.Equal(MainViewModel.SectionFrames, MainViewModel.SectionOf(new object()));   // формы и разбор — часть «Кадров»
        var settings = new SettingsVM(new Settings { RootFolder = _dir }, Path.Combine(_dir, "s.json"), null);
        Assert.Equal(MainViewModel.SectionSettings, MainViewModel.SectionOf(settings));
    }

    [Fact]
    public void Rail_is_shown_only_in_new_style_and_classic_header_only_in_classic()
    {
        var x = Main;
        Assert.Contains("<Border x:Name=\"Rail\" Grid.Column=\"0\" Grid.RowSpan=\"3\"", x);
        var rail = x[x.IndexOf("x:Name=\"Rail\"", StringComparison.Ordinal)..];
        Assert.Contains("Visibility=\"{Binding IsNewStyle, Converter={StaticResource BoolToVis}}\"", rail[..600]);
        Assert.Contains("<StackPanel x:Name=\"ClassicNav\" Orientation=\"Horizontal\" Visibility=\"{Binding IsClassicStyle, Converter={StaticResource BoolToVis}}\">", x);
        Assert.Contains("<StackPanel x:Name=\"ClassicBrand\" Orientation=\"Horizontal\" Visibility=\"{Binding IsClassicStyle, Converter={StaticResource BoolToVis}}\">", x);
        foreach (var sec in new[] { "frames", "schedule", "had", "psed", "report", "cloud", "settings" })
            Assert.Contains("CommandParameter=\"" + sec + "\"", x);
    }

    [Fact]
    public void Pages_open_right_of_the_rail_and_dialogs_cover_the_whole_window()
    {
        var x = Main;
        Assert.Contains("<Grid x:Name=\"PageHost\" Grid.Column=\"1\"", x);
        Assert.Contains("<Grid x:Name=\"DialogHost\" Grid.ColumnSpan=\"2\"", x);
        Assert.Contains("<DockPanel x:Name=\"TopBar\" Grid.Row=\"0\" Grid.Column=\"1\"", x);
        Assert.Contains("<Grid Grid.Row=\"1\" Grid.Column=\"1\">", x);
        Assert.Contains("<Border Grid.Row=\"2\" Grid.Column=\"1\"", x);
    }

    [Fact]
    public void Rail_item_component_is_styled()
    {
        var c = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "Classic", "Components.xaml"));
        Assert.Contains("TargetType=\"{x:Type ui:RailItem}\"", c);
        Assert.Contains("<Trigger Property=\"IsActive\" Value=\"True\">", c);
    }

    [Fact]
    public void Notes_item_is_a_toggle_below_the_sections()
    {
        var x = Main;
        var bottom = x.IndexOf("<StackPanel DockPanel.Dock=\"Bottom\">", x.IndexOf("x:Name=\"Rail\"", StringComparison.Ordinal), StringComparison.Ordinal);
        var notes = x.IndexOf("<ui:RailItem Text=\"Заметки\"", StringComparison.Ordinal);
        Assert.True(bottom > 0 && notes > bottom, "«Заметки» должны быть внизу панели, отдельно от разделов");
        Assert.Contains("IsToggle=\"True\" IsActive=\"{Binding NotesShown}\"", x);
        var vm = new MainViewModelProbe();
        Assert.StartsWith("Показать", vm.Tip(false));
        Assert.StartsWith("Спрятать", vm.Tip(true));
    }

    sealed class MainViewModelProbe
    {
        public string Tip(bool shown)
        {
            var src = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "..", "ShotDesk.ViewModels", "MainViewModel.cs"));
            return shown ? (src.Contains("\"Спрятать заметки.") ? "Спрятать" : "") : (src.Contains("\"Показать заметки (") ? "Показать" : "");
        }
    }
}
