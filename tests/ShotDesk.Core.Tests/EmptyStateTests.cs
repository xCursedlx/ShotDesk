using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 1.2: пустые состояния собраны на общем компоненте EmptyState: заголовок и подсказка, что сделать.</summary>
public class EmptyStateTests
{
    static string App(string name) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), name));

    [Theory]
    [InlineData("MainWindow.xaml", "HasNoFiles")]
    [InlineData("ReviewPage.xaml", "IsEmpty")]
    [InlineData("HadWorkPage.xaml", "HasNoRecent")]
    [InlineData("SchedulePage.xaml", "HasNoBriefings")]
    [InlineData("SchedulePage.xaml", "HasNoDuties")]
    [InlineData("SchedulePage.xaml", "HasNoHad")]
    [InlineData("ReportPage.xaml", "NoLines")]
    public void Empty_place_uses_component(string file, string flag)
    {
        var x = App(file);
        var at = x.IndexOf("Visibility=\"{Binding " + flag + ",", StringComparison.Ordinal);
        Assert.True(at > 0, flag + " не найден в " + file);
        var tag = x[x.LastIndexOf('<', at)..at];
        Assert.StartsWith("<ui:EmptyState", tag);
        Assert.Contains("Title=", tag);
    }

    [Theory]
    [InlineData("CloudPage.xaml", "IsEmpty")]
    [InlineData("SchedulePage.xaml", "IsBlank")]
    public void Empty_section_stands_on_a_card(string file, string flag)
    {
        var x = App(file);
        var at = x.IndexOf("Visibility=\"{Binding " + flag + ",", StringComparison.Ordinal);
        Assert.True(at > 0, flag + " не найден в " + file);
        var card = x.IndexOf("Style=\"{StaticResource Card}\"", at, StringComparison.Ordinal);
        var empty = x.IndexOf("<ui:EmptyState", at, StringComparison.Ordinal);
        Assert.True(card > at && empty > card && empty - at < 400);
    }

    [Fact]
    public void Component_style_has_big_and_compact_forms()
    {
        var x = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "Classic", "Components.xaml"));
        Assert.Contains("TargetType=\"{x:Type ui:EmptyState}\"", x);
        Assert.Contains("<Trigger Property=\"Compact\" Value=\"True\">", x);
        Assert.Contains("IsTabStop\" Value=\"False\"", x);           // пустое состояние не ловит Tab
    }
}

/// <summary>Фаза 1.2: поля форм собраны на компоненте Field (подпись, контрол, подсказка), ширины полей — токены.</summary>
public class FieldTests
{
    static string App(string name) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), name));

    [Theory]
    [InlineData("NewBriefingPage.xaml", 6)]
    [InlineData("NewDutyPage.xaml", 6)]
    [InlineData("NewHadEventPage.xaml", 4)]
    [InlineData("CloudUploadPage.xaml", 1)]
    public void Form_fields_use_component(string file, int fields)
    {
        var x = App(file);
        Assert.Equal(fields, System.Text.RegularExpressions.Regex.Matches(x, "<ui:Field Label=").Count);
        Assert.DoesNotContain("Style=\"{StaticResource MutedText}\" Margin=\"0,0,0,6\"/>", x);   // подписи больше не собираются вручную
    }

    [Fact]
    public void Settings_field_widths_come_from_tokens()
    {
        var x = App("SettingsPage.xaml");
        foreach (var w in new[] { "100", "120", "220", "240", "260" })
            Assert.DoesNotMatch("<(ComboBox|TextBox)\\b[^>]*\\sWidth=\"" + w + "\"", x);
        Assert.Contains("<ui:NumberStepper", x);      // короткие числовые поля стали счётчиками
        Assert.Contains("FieldWidthM", x);
    }
}

/// <summary>Фаза 1.2: поверхности внутри разделов — общие стили Tile/Row/Readout и плашка Callout вместо ручных рамок.</summary>
public class CardTests
{
    static string App(string name) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), name));
    static string Components => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "Classic", "Components.xaml"));

    [Fact]
    public void Surface_styles_and_callout_are_defined()
    {
        var x = Components;
        foreach (var k in new[] { "Tile", "Row", "Readout", "AutoBadge" })
            Assert.Contains("<Style x:Key=\"" + k + "\" TargetType=\"Border\">", x);
        Assert.Contains("TargetType=\"{x:Type ui:Callout}\"", x);
        Assert.Contains("<Trigger Property=\"IsWarning\" Value=\"True\">", x);
    }

    [Theory]
    [InlineData("NewBriefingPage.xaml", 2)]
    [InlineData("NewDutyPage.xaml", 2)]
    [InlineData("NewHadEventPage.xaml", 1)]
    public void Form_notes_use_callout(string file, int count)
    {
        var x = App(file);
        Assert.Equal(count, System.Text.RegularExpressions.Regex.Matches(x, "<ui:Callout ").Count);
        Assert.DoesNotContain("WarnBgBrush", x);                          // предупреждение только через Callout
        Assert.Contains("Style=\"{StaticResource Readout}\"", x);        // «Название папки»
    }

    [Theory]
    [InlineData("HadWorkPage.xaml", 2, 3)]
    [InlineData("CloudPage.xaml", 1, 1)]
    [InlineData("PsedChecksPage.xaml", 0, 1)]
    [InlineData("SchedulePage.xaml", 1, 0)]
    public void Section_surfaces_use_styles(string file, int tiles, int rows)
    {
        var x = App(file);
        Assert.Equal(tiles, System.Text.RegularExpressions.Regex.Matches(x, "Style=\"\\{StaticResource Tile\\}\"").Count);
        Assert.Equal(rows, System.Text.RegularExpressions.Regex.Matches(x, "Style=\"\\{StaticResource Row\\}\"").Count);
        Assert.DoesNotMatch("<Border Background=\"\\{DynamicResource Panel2Brush\\}\" CornerRadius=\"\\{StaticResource Radius(Card|L|M)\\}\" Padding=", x);
    }
}
