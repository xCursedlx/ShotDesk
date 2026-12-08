using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 5.2: у страниц разделов одна шапка, одна ширина колонки и понятные пустые состояния.</summary>
public class SectionPagesTests : IDisposable
{
    static string App(string name) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), name));

    [Fact]
    public void Section_cross_is_hidden_only_in_the_new_style()
    {
        Assert.Contains("x:Key=\"SectionCloseVisibility\">Visible<", App(Path.Combine("Theme", "Tokens", "Shape.xaml")));
        Assert.Contains("x:Key=\"SectionCloseVisibility\">Collapsed<", App(Path.Combine("Theme", "New", "Tokens.xaml")));
    }

    [Fact]
    public void Report_left_column_scrolls_as_a_whole()
    {
        var xaml = App("ReportPage.xaml");
        Assert.DoesNotContain("CounterScroll", xaml);              // вложенной прокрутки списка счётчиков нет
        Assert.DoesNotContain("FitCounters", App("ReportPage.xaml.cs"));
    }
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_sec_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly ScheduleStore _store;
    static readonly DateTime Now = DateTime.Parse("2026-10-25 15:00:00");

    public SectionPagesTests()
    {
        Directory.CreateDirectory(_root);
        _s = new Settings { RootFolder = _root };
        _store = new ScheduleStore(Path.Combine(_root, "s.json"), _s);
    }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Theory]
    [InlineData("SchedulePage.xaml")]
    [InlineData("HadWorkPage.xaml")]
    [InlineData("ReportPage.xaml")]
    [InlineData("CloudPage.xaml")]
    [InlineData("PsedChecksPage.xaml")]
    public void Section_pages_share_header_and_width(string file)
    {
        var x = App(file);
        Assert.Contains("Style=\"{StaticResource PageTitle}\"", x);
        Assert.Contains("MaxWidth=\"{StaticResource PageContentWidth}\"", x);
        Assert.Contains("MinHeight=\"{StaticResource PageHeadHeight}\"", x);
        Assert.Contains("Margin=\"{StaticResource PageCloseGap}\"", x);
        Assert.Contains("Visibility=\"{StaticResource SectionCloseVisibility}\"", x);
    }

    [Theory]
    [InlineData("SchedulePage.xaml")]
    [InlineData("HadWorkPage.xaml")]
    [InlineData("CloudPage.xaml")]
    [InlineData("PsedChecksPage.xaml")]
    public void Scrollbar_stays_next_to_the_column(string file) =>
        Assert.Contains("Style=\"{StaticResource PageScroll}\"", App(file));

    ScheduleVM Schedule() => new(_s, _store, new AppState(), () => Now);

    [Fact]
    public void Empty_schedule_is_one_message()
    {
        var vm = Schedule();
        Assert.True(vm.IsBlank);
        Assert.False(vm.HasAny);
        Assert.Equal("На этой неделе пусто", vm.BlankTitle);
        Assert.DoesNotContain("Прошлые недели", vm.BlankText);
        vm.OnlyThisWeek = false;
        Assert.Equal("Расписание пусто", vm.BlankTitle);
    }

    [Fact]
    public void Blank_week_points_to_older_records()
    {
        _store.AddDuty(DateTime.Parse("2026-10-05 12:00:00"), DateTime.Parse("2026-10-05 13:00:00"));
        var vm = Schedule();
        Assert.True(vm.IsBlank);
        Assert.Contains("Прошлые недели", vm.BlankText);
        vm.OnlyThisWeek = false;
        Assert.False(vm.IsBlank);
        Assert.True(vm.HasAny);
    }
}
