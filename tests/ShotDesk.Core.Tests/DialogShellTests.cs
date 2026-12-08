using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 1.1: все короткие окна и формы собраны на общей оболочке DialogShell (заголовок, ×, кнопки справа внизу).</summary>
public class DialogShellTests
{
    static string App(string name) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), name));

    [Theory]
    [InlineData("ConfirmWindow.xaml")]
    [InlineData("PromptWindow.xaml")]
    [InlineData("FolderPickWindow.xaml")]
    [InlineData("CloseChoiceWindow.xaml")]
    [InlineData("FolderPickPage.xaml")]
    [InlineData("NewDutyPage.xaml")]
    [InlineData("NewBriefingPage.xaml")]
    [InlineData("NewHadEventPage.xaml")]
    public void Dialog_uses_shell_with_footer(string file)
    {
        var x = App(file);
        Assert.Contains("<ui:DialogShell", x);
        Assert.Contains("<ui:DialogShell.Footer>", x);
        Assert.DoesNotContain("Style=\"{StaticResource Card}\"", x);   // карточку рисует оболочка
        Assert.DoesNotContain("x:Name=\"TitleText\"", x);              // заголовок тоже
    }

    [Theory]
    [InlineData("NewDutyPage.xaml")]
    [InlineData("NewBriefingPage.xaml")]
    [InlineData("NewHadEventPage.xaml")]
    public void Form_close_button_does_the_same_as_cancel(string file)
    {
        var x = App(file);
        Assert.Contains("CloseCommand=\"{Binding CancelCommand}\"", x);
        Assert.Contains("ShowCard=\"False\"", x);                       // карточку даёт главное окно
        Assert.DoesNotContain("Content=\"Отмена\"", x);                  // отмену делают × и Esc
        Assert.Contains("<KeyBinding Key=\"Escape\" Command=\"{Binding CancelCommand}\"/>", x);
    }

    [Theory]
    [InlineData("HadWorkPage.xaml")]
    [InlineData("CloudPage.xaml")]
    [InlineData("PsedChecksPage.xaml")]
    [InlineData("DutyPage.xaml")]
    [InlineData("ReportPage.xaml")]
    [InlineData("SchedulePage.xaml")]
    [InlineData("CameraDiagPage.xaml")]
    [InlineData("ReviewPage.xaml")]
    public void Section_pages_close_with_the_same_cross(string file)
    {
        var x = App(file);
        Assert.Contains("Style=\"{StaticResource CloseButton}\"", x);
        Assert.DoesNotContain("Content=\"✕\" Margin=\"10,0,0,0\" VerticalAlignment=\"Center\"", x);
    }

    [Theory]
    [InlineData("ConfirmWindow.xaml")]
    [InlineData("PromptWindow.xaml")]
    [InlineData("FolderPickWindow.xaml")]
    [InlineData("CloseChoiceWindow.xaml")]
    public void Separate_windows_look_like_in_app_dialogs(string file)
    {
        var x = App(file);
        Assert.Contains("WindowStyle=\"None\"", x);                     // без рамки Windows: один ×, как у диалогов внутри окна
        Assert.Contains("Floating=\"True\"", x);
        Assert.DoesNotContain("ShowClose=\"False\"", x);
    }

    [Fact]
    public void Overlays_keep_keyboard_focus_inside()
    {
        var x = App("MainWindow.xaml");
        foreach (var name in new[] { "PageCard", "DialogCard", "FormCard" })
        {
            var at = x.IndexOf("x:Name=\"" + name + "\"", StringComparison.Ordinal);
            var tag = x[at..x.IndexOf('>', at)];
            Assert.Contains("KeyboardNavigation.TabNavigation=\"Cycle\"", tag);
            Assert.Contains("KeyboardNavigation.DirectionalNavigation=\"Contained\"", tag);
        }
        Assert.Contains("host.IsKeyboardFocusWithin", App("MainWindow.xaml.cs"));   // фокус переводится внутрь, если он ещё снаружи
    }

    [Theory]
    [InlineData("ReportPage.xaml")]
    [InlineData("SchedulePage.xaml")]
    [InlineData("ReviewPage.xaml")]
    public void No_text_close_button_next_to_the_cross(string file) => Assert.DoesNotContain("Content=\"Закрыть\"", App(file));

    [Fact]
    public void Review_hides_navigation_when_nothing_to_review()
    {
        var x = App("ReviewPage.xaml");
        Assert.Contains("<UniformGrid Columns=\"2\" Visibility=\"{Binding HasItems", x);
        Assert.Contains("Content=\"Отменить\" Command=\"{Binding UndoCommand}\" Visibility=\"{Binding CanUndo", x);
    }

    [Fact]
    public void Components_do_not_base_on_styles_from_neighbour_dictionaries()
    {
        // при загрузке Components.xaml не видит Controls.xaml: BasedOn/StaticResource на его стили уронят программу при старте
        var x = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "Classic", "Components.xaml"));
        Assert.DoesNotContain("BasedOn=", x);
    }

    [Fact]
    public void Shell_template_has_close_button_named_for_screen_reader()
    {
        var x = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "Classic", "Components.xaml"));
        Assert.Contains("x:Name=\"PART_Close\"", x);
        Assert.Contains("Style=\"{StaticResource CloseButton}\"", x);
        Assert.Contains("<Setter Property=\"AutomationProperties.Name\" Value=\"Закрыть\"/>", x);
        Assert.Contains("<Setter Property=\"ToolTip\" Value=\"Закрыть (Esc)\"/>", x);
        Assert.Contains("Source=\"/ShotDesk;component/Theme/Tokens/Shape.xaml\"", x);
        var cs = App(Path.Combine("Controls", "DialogShell.cs"));
        Assert.Contains("GetTemplateChild(\"PART_Close\")", cs);
        Assert.Contains("CloseRequestedEvent", cs);
    }
}
