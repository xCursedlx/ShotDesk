using System.Text.RegularExpressions;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 1.4: меню и подсказки в одном стиле — пункт с колонкой для сочетания клавиш, разделитель,
/// красный пункт удаления, «Ещё» собрано из тех же пунктов, подсказки в цветах темы вместо системных.</summary>
public class MenuTests
{
    static string App(string name) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), name));
    static string Controls => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "Classic", "Controls.xaml"));

    [Fact]
    public void Menu_styles_are_defined()
    {
        var c = Controls;
        foreach (var k in new[] { "ThemedMenu", "ThemedMenuItem", "DangerMenuItem", "MenuSeparator", "MenuPanel", "MenuButton" })
            Assert.Contains("x:Key=\"" + k + "\"", c);
        Assert.Contains("Text=\"{TemplateBinding InputGestureText}\"", c);      // сочетание клавиш — отдельной колонкой
        Assert.Contains("<Trigger Property=\"IsEnabled\" Value=\"False\">", c);
    }

    [Fact]
    public void Tooltips_use_theme_style()
    {
        var c = Controls;
        Assert.Contains("<Style TargetType=\"ToolTip\">", c);
        Assert.Contains("<Setter Property=\"HasDropShadow\" Value=\"False\"/>", c);
    }

    [Fact]
    public void Main_window_menus_follow_the_style()
    {
        var x = App("MainWindow.xaml");
        Assert.DoesNotContain("·  Ctrl", x);                                         // сочетание не вписано в название пункта
        Assert.Contains("InputGestureText=\"Ctrl+C\"", x);
        Assert.Contains("<MenuItem Header=\"Удалить папку…\" Style=\"{StaticResource DangerMenuItem}\"", x);
        var i = x.IndexOf("x:Name=\"MorePopup\"", StringComparison.Ordinal);
        var popup = x[i..x.IndexOf("</Popup>", i, StringComparison.Ordinal)];
        Assert.Contains("Style=\"{StaticResource MenuPanel}\"", popup);
        Assert.Equal(4, Regex.Matches(popup, "Style=\"\\{StaticResource MenuButton\\}\"").Count);
        Assert.DoesNotContain("PillButton", popup);
    }

    [Fact]
    public void Frame_menu_is_attached_before_the_first_right_click_opens()
    {
        // меню кадра создаётся лениво; подставленное только в ContextMenuOpening открывалось со второго щелчка
        var cs = App("MainWindow.xaml.cs");
        var i = cs.IndexOf("void Thumb_RightDown", StringComparison.Ordinal);
        var body = cs[i..cs.IndexOf("void CopyImage", i, StringComparison.Ordinal)];
        Assert.Contains("FindResource(\"ThumbMenu\")", body);
        Assert.Contains("e.Handled = true;", body);                       // правый щелчок не меняет выделение
        Assert.DoesNotContain("vm.SelectedFile = t", body);
    }
}
