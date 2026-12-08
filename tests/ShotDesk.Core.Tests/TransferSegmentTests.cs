using System.Text.RegularExpressions;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Переключатель «куда переносим» в узкой панели: без полосы прокрутки.</summary>
public class TransferSegmentTests
{
    static string App(string rel) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), rel));

    [Fact]
    public void Mode_switch_never_scrolls_and_labels_match_the_pill()
    {
        var xaml = App("MainWindow.xaml");
        var list = Regex.Match(xaml, @"<ListBox x:Name=""TrModeList""[^>]*>").Value;
        Assert.Contains(@"ScrollViewer.HorizontalScrollBarVisibility=""Disabled""", list);

        // подписи под плашкой и поверх неё должны стоять точно друг на друге, и поля у них узкие: панель всего 340
        Assert.Contains(@"<TextBlock x:Name=""Tx"" Margin=""2,8"" HorizontalAlignment=""Center""", App(Path.Combine("Theme", "Classic", "Controls.xaml")));
        Assert.Contains(@"<TextBlock Margin=""2,8"" HorizontalAlignment=""Center"" Text=""{Binding Label}""", xaml);
    }
}
