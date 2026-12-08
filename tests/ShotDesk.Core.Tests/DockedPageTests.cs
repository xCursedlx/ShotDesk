using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 4: в новом стиле разделы с рейки открываются страницей в окне, формы — карточкой поверх.</summary>
public class DockedPageTests
{
    static string App(string rel) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), rel));
    static string Vm(string rel) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "..", "ShotDesk.ViewModels", rel));

    [Fact]
    public void Only_rail_sections_dock_and_only_in_new_style()
    {
        var vm = Vm("MainViewModel.cs");
        Assert.Contains("public bool PageDocked => IsNewStyle && SectionOf(_page) != SectionFrames;", vm);
        Assert.Contains("nameof(PageDocked)", vm);                 // меняется вместе с разделом
        // формы не считаются разделами: SectionOf отдаёт для них «Кадры»
        Assert.Contains("_ => SectionFrames,", vm);
    }

    [Fact]
    public void Docked_page_sits_between_top_bar_and_status_without_scrim()
    {
        var w = App("MainWindow.xaml");
        var host = w[w.IndexOf("<Grid x:Name=\"PageHost\"", StringComparison.Ordinal)..];
        host = host[..host.IndexOf("<Border x:Name=\"PageScrim\"", StringComparison.Ordinal)];
        Assert.DoesNotContain("Grid.RowSpan=\"3\"", host);          // строка задаётся стилем, иначе триггер не перекроет
        Assert.Contains("<DataTrigger Binding=\"{Binding HostDocked}\" Value=\"True\">", host);
        Assert.Contains("<Setter Property=\"Grid.Row\" Value=\"1\"/>", host);
        Assert.Contains("<Setter Property=\"Margin\" Value=\"{StaticResource PageDockMargin}\"/>", w);

        var cs = App("MainWindow.xaml.cs");
        Assert.Contains("PageScrim.Background = docked ? System.Windows.Media.Brushes.Transparent", cs);
        Assert.Contains("Motion.FadeIn(PageContent, animate, k, dy: 10, ms: 180);", cs);
    }

    [Fact]
    public void Form_over_section_keeps_section_and_returns_to_it()
    {
        var vm = Vm("MainViewModel.cs");
        // «+ Дежурство» в разделе: форма вкладывается, рейка остаётся на разделе, после формы — снова раздел
        Assert.Contains("SectionOf(_page) != SectionFrames && SectionOf(page) == SectionFrames)", vm);
        Assert.Contains("public string Section => SectionOf(FormOverSection ? _returnTo : _page);", vm);
        Assert.Contains("_pageKeepOnScrim = _returnKeep;", vm);          // настройки под формой сохраняют защиту от потери данных

        var w = App("MainWindow.xaml");
        Assert.Contains("x:Name=\"FormHost\"", w);
        Assert.Contains("x:Name=\"FormContent\"", w);
        var cs = App("MainWindow.xaml.cs");
        Assert.Contains("if (page != null && vm.FormOverSection) { ShowForm(vm, page); return; }", cs);
    }

    [Fact]
    public void Swapped_page_and_form_get_keyboard_focus_for_esc()
    {
        var cs = App("MainWindow.xaml.cs");
        Assert.Contains("FocusInto(FormContent);", cs);
        Assert.Contains("FocusInto(PageContent); }   // Esc и Enter — у новой страницы", cs);
        foreach (var f in new[] { "NewBriefingPage.xaml", "NewDutyPage.xaml", "NewHadEventPage.xaml" })
            Assert.Contains("<KeyBinding Key=\"Escape\" Command=\"{Binding CancelCommand}\"/>", App(f));
    }

    [Fact]
    public void Form_card_keeps_its_width_while_fading_out()
    {
        Assert.Contains("FormCard.MaxWidth = vm.PageMaxWidth;", App("MainWindow.xaml.cs"));
        Assert.DoesNotContain("MaxWidth=\"{Binding PageMaxWidth}\" Margin=\"{StaticResource FormCardMargin}\"", App("MainWindow.xaml"));
    }

    [Fact]
    public void First_opened_page_gets_focus_in_both_styles()
    {
        var cs = App("MainWindow.xaml.cs");
        Assert.DoesNotContain("PageContent.Content is UIElement el", cs);   // там лежит модель, а не элемент: фокус не ставился
        Assert.Contains("FocusInto(PageContent);", cs);
    }

    [Fact]
    public void Schedule_refreshes_after_form_and_unchanged_settings_do_not_ask()
    {
        var vm = Vm("MainViewModel.cs");
        Assert.Contains("if (back is ScheduleVM sched) sched.Refresh();", vm);
        Assert.Contains("bool PageHasUnsaved => _pageKeepOnScrim && !(_page is SettingsVM { HasChanges: false });", vm);
        Assert.Contains("public bool HasChanges", Vm("SettingsVM.cs"));
    }

    [Fact]
    public void Settings_report_changes_only_when_something_was_edited()
    {
        var dir = Path.Combine(Path.GetTempPath(), "shotdesk_dirty_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { RootFolder = Path.Combine(dir, "root"), Rank = 7 };
            var vm = new ShotDesk.ViewModels.SettingsVM(s, Path.Combine(dir, "settings.json"), null);
            Assert.False(vm.HasChanges);                         // открыли и ничего не трогали — вопроса не будет
            vm.WeeklyPointsGoal = s.WeeklyPointsGoal + 100;
            Assert.True(vm.HasChanges);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void New_style_status_bar_keeps_buttons_only_for_duty_and_camera()
    {
        var w = App("MainWindow.xaml");
        var bar = w[w.IndexOf("<!-- Строка состояния", StringComparison.Ordinal)..];
        bar = bar[..bar.IndexOf("x:Name=\"StatusLine\"", StringComparison.Ordinal)];
        // брифинг и облако — только состояние в новом стиле
        Assert.Contains("<TextBlock Text=\"{Binding BriefingStatus}\" Style=\"{StaticResource StatusText}\"", bar);
        Assert.Contains("<TextBlock Text=\"{Binding CloudInfoText}\" Style=\"{StaticResource StatusText}\"", bar);   // только название облака
        Assert.Contains("Visibility=\"{Binding ShowCloudChip, Converter={StaticResource BoolToVis}}\"", bar);
        // дежурство и бодикамера — кнопки в обоих стилях
        Assert.Contains("Command=\"{Binding OpenDutyCommand}\"", bar);
        Assert.Contains("Command=\"{Binding OpenCameraDiagCommand}\"", bar);
        var cloud = Vm("MainViewModel.Cloud.cs");
        Assert.Contains("public bool ShowCloudChip => CloudAvailable && IsClassicStyle;", cloud);
        Assert.Contains("public bool ShowCloudText => CloudAvailable && IsNewStyle;", cloud);
    }
}
