using System.Text.RegularExpressions;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 1.3: значки — один набор контуров 24×24 (Theme/Icons.xaml) и компоненты LineIcon/IconText,
/// вместо текстовых символов (✕ ✎ ▾ ▶ ←) и вставок Viewbox/Canvas/Path в каждом окне.</summary>
public class IconTests
{
    static IEnumerable<string> Pages() =>
        Directory.GetFiles(ThemeSource.AppDir(), "*.xaml")
                 .Where(f => Path.GetFileName(f) is not "NotesWindow.xaml");   // у заметок свой набор NIcon

    [Fact]
    public void Components_and_glyphs_are_defined()
    {
        var c = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "Classic", "Components.xaml"));
        Assert.Contains("TargetType=\"{x:Type ui:LineIcon}\"", c);
        Assert.Contains("TargetType=\"{x:Type ui:IconText}\"", c);
        var i = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "Icons.xaml"));
        foreach (var k in new[] { "IconClose", "IconEdit", "IconChevronDown", "IconChevronUp", "IconChevronLeft", "IconChevronRight",
                                  "IconArrowLeft", "IconArrowRight", "IconPlay", "IconFilter", "IconNotes" })
            Assert.Contains("x:Key=\"" + k + "\"", i);
    }

    [Fact]
    public void Pages_do_not_draw_icons_with_text_symbols()
    {
        // символ-значок в начале или в конце подписи; стрелка внутри фразы («папке → «Выложить…») — это текст
        var bad = new Regex("(Content|Text)=\"\\s*([✕✎▾▴▸▶◀←→]|&#x25F7;)|(Content|Text)=\"[^\"]*[✕✎▾▴▸▶◀←→]\\s*\"");
        foreach (var f in Pages())
        {
            var m = bad.Match(File.ReadAllText(f));
            Assert.False(m.Success, Path.GetFileName(f) + ": " + m.Value);
        }
    }

    [Fact]
    public void Pages_do_not_inline_viewbox_icons()
    {
        foreach (var f in Pages())
            Assert.DoesNotContain("<Canvas Width=\"24\" Height=\"24\"><Path", File.ReadAllText(f));
    }

    [Fact]
    public void Icon_only_buttons_have_a_name_for_screen_readers()
    {
        var btn = new Regex("<Button\\b([^>]*)>\\s*<ui:LineIcon\\b", RegexOptions.Singleline);
        foreach (var f in Pages())
            foreach (Match m in btn.Matches(File.ReadAllText(f)))
                Assert.True(m.Groups[1].Value.Contains("AutomationProperties.Name="), Path.GetFileName(f) + ": " + m.Groups[1].Value.Trim());
    }
}
