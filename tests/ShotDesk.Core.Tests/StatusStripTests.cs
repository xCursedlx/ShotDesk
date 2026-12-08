using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 2.3: в новом стиле дежурство и баллы — полосой над кадрами, левая колонка — только дерево папок.</summary>
public class StatusStripTests
{
    static string App(string f) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), f));

    [Fact]
    public void Left_column_cards_are_classic_only()
    {
        var x = App("MainWindow.xaml");
        var duty = x[x.IndexOf("x:Name=\"DutyCardBtn\"", StringComparison.Ordinal)..];
        Assert.Contains("Visibility=\"{Binding IsClassicStyle, Converter={StaticResource BoolToVis}}\"", duty[..400]);
        Assert.Contains("Visibility=\"{Binding ShowPointsInColumn, Converter={StaticResource BoolToVis}}\"", x);
        Assert.DoesNotContain("Visibility=\"{Binding ShowPointsBlock, Converter", x);
    }

    [Fact]
    public void Strip_sits_above_the_thumbnails_in_new_style()
    {
        var x = App("MainWindow.xaml");
        var strip = x.IndexOf("<Grid x:Name=\"StatusStrip\"", StringComparison.Ordinal);
        var header = x.IndexOf("<Grid x:Name=\"ThumbHeader\"", StringComparison.Ordinal);
        Assert.True(strip > 0 && strip < header, "полоса должна стоять над заголовком сетки кадров");
        Assert.Contains("Visibility=\"{Binding IsNewStyle, Converter={StaticResource BoolToVis}}\"", x[strip..header]);
        Assert.Contains("ContentTemplate=\"{DynamicResource DutyStripTemplate}\"", x[strip..header]);
        Assert.Contains("ContentTemplate=\"{DynamicResource PointsStripTemplate}\"", x[strip..header]);

        var n = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "New", "Components.xaml"));
        Assert.Contains("x:Key=\"DutyStripTemplate\"", n);
        Assert.Contains("x:Key=\"PointsStripTemplate\"", n);
        Assert.Contains("Command=\"{Binding OpenDutyCommand}\"", n);
        Assert.Contains("Command=\"{Binding OpenReportCommand}\"", n);
    }

    [Fact]
    public void Idle_duty_card_opens_the_shown_duty_and_does_not_repeat_the_header_button()
    {
        var n = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "New", "Components.xaml"));
        var a = n.IndexOf("x:Key=\"DutyStripTemplate\"", StringComparison.Ordinal);
        var t = n[a..n.IndexOf("x:Key=\"PointsStripTemplate\"", StringComparison.Ordinal)];
        Assert.DoesNotContain("IsEnabled=", t);
        Assert.Contains("{Binding DutyCard.IdleDetail}", t);
        Assert.DoesNotContain("NewDutyCommand", t);
        Assert.Contains("Visibility=\"{Binding DutyCard.HasDuty, Converter={StaticResource StripBoolToVis}}\"", t);
    }

    [Fact]
    public void Duty_fraction_follows_the_arc()
    {
        var src = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "..", "ShotDesk.ViewModels", "DutyCardVM.cs"));
        Assert.Contains("Fraction = Math.Clamp(frac, 0, 1);", src);
    }

    [Fact]
    public void Points_strip_lists_what_is_missing_for_the_norm()
    {
        var n = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "Theme", "New", "Components.xaml"));
        var t = n[n.IndexOf("x:Key=\"PointsStripTemplate\"", StringComparison.Ordinal)..];
        Assert.Contains("ItemsSource=\"{Binding PointsMissing}\"", t);
        Assert.DoesNotContain("MaxHeight=\"26\"", t);
        Assert.Contains("Visibility=\"{Binding HasPointsMissing, Converter={StaticResource StripBoolToVis}}\"", t);
        Assert.Contains("{Binding Short, Mode=OneWay}", t);

        var src = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "..", "ShotDesk.ViewModels", "MainViewModel.Points.cs"));
        Assert.Contains("nameof(HasPointsMissing)", src);
        Assert.DoesNotContain("HasPointsMissing => PointsExpanded", src);
        Assert.Contains("foreach (var c in p.AllPending) PointsMissing.Add(", src);
    }

    [Fact]
    public void Points_row_short_name_cuts_at_colon_or_bracket()
    {
        Assert.Equal("Рация", new ShotDesk.ViewModels.PointsRowVM("Рация: человек в отчётах (2 отчёта по 3)", "0 из 6").Short);
        Assert.Equal("Работа отдела", new ShotDesk.ViewModels.PointsRowVM("Работа отдела (баллы)", "50 из 350").Short);
        Assert.Equal("Брифинг", new ShotDesk.ViewModels.PointsRowVM("Брифинг", "").Short);
    }
}
