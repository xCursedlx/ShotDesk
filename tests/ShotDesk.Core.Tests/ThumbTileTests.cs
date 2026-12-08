using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Фаза 3.1: плитка кадра — шаблон в теме (у каждого стиля свой), меню и правая кнопка на списке.</summary>
public class ThumbTileTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_tile_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public ThumbTileTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static string App(string rel) => File.ReadAllText(Path.Combine(ThemeSource.AppDir(), rel));

    ThumbVM Make(string rel)
    {
        var f = Path.Combine(_s.RootFolder, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, new byte[] { 1 });
        return new ThumbVM(f, ShotMetaReader.Read(_s.RootFolder, f, _s), _s);
    }

    [Fact]
    public void Tile_lines_split_action_from_place_and_day()
    {
        var t = Make(Path.Combine("12.10_18.10", _s.BriefingFolder, "Сбор_14.10_17-00", "2026-10-14_17-05-00_ПМП_Город.png"));
        Assert.Equal("ПМП", t.Title);
        Assert.Equal("ПМП", t.Line1);
        Assert.Equal("17:05", t.ClockText);
        Assert.StartsWith(_s.PlaceNames[Place.City] + " · ", t.Line2);
        Assert.EndsWith("14.10", t.Line2);
        Assert.Equal("ПМП · Город", t.Caption);   // классическая подпись не изменилась
    }

    [Fact]
    public void Unlabelled_tile_shows_day_on_first_line()
    {
        var t = Make(Path.Combine("Документы", "scan.png"));
        Assert.Equal("", t.Title);
        Assert.Equal(t.DayText, t.Line1);
        Assert.Equal("", t.Line2);
    }

    [Fact]
    public void Both_styles_define_the_tile_and_window_uses_it_from_theme()
    {
        var w = App("MainWindow.xaml");
        var list = w[w.IndexOf("<ListBox x:Name=\"ThumbList\"", StringComparison.Ordinal)..];
        list = list[..list.IndexOf("</ListBox>", StringComparison.Ordinal)];
        Assert.Contains("ItemTemplate=\"{StaticResource ThumbTileTemplate}\"", list);
        Assert.Contains("PreviewMouseRightButtonDown=\"Thumb_RightDown\"", list);
        Assert.Contains("ContextMenuOpening=\"Thumb_MenuOpening\"", list);
        Assert.DoesNotContain("<ListBox.ItemTemplate>", list);

        var classic = App(Path.Combine("Theme", "Classic", "Components.xaml"));
        var fresh = App(Path.Combine("Theme", "New", "Components.xaml"));
        foreach (var t in new[] { classic, fresh })
        {
            Assert.Contains("x:Key=\"ThumbTileTemplate\"", t);
            Assert.Contains("{Binding ContextMenu.IsOpen, RelativeSource={RelativeSource AncestorType=ListBoxItem}}", t);
            Assert.DoesNotContain("Thumb_", t);   // в словаре темы обработчиков быть не может
        }
        Assert.Contains("{Binding ClockText}", fresh);
        // свойства Typography уводят TextBlock с быстрого пути разметки: на каждой плитке это заметно при прокрутке
        Assert.DoesNotContain("{Binding ClockText}\" Typography", fresh);
        Assert.Contains("{Binding Line1}", fresh);
        Assert.Contains("{Binding Line2}", fresh);
        Assert.Contains("ConverterParameter=12", fresh);
        Assert.Contains("x:Key=\"ThumbItemStyle\"", App(Path.Combine("Theme", "New", "Controls.xaml")));

        var cs = App("MainWindow.xaml.cs");
        Assert.Contains("ThumbItemAt(e.OriginalSource)", cs);
        // меню с клавиатуры открываем сами, сразу: иначе WPF показывает его только со второго-третьего нажатия
        Assert.Contains("PreviewKeyDown=\"Thumbs_KeyDown\"", list);
        Assert.Contains("key == Key.Apps || (key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)", cs);
        Assert.Contains("menu.IsOpen = true;", cs);
        Assert.Contains("ThumbList.SelectedItems.OfType<object>().LastOrDefault()", cs);   // группа, выделенная рамкой: фокус на самом списке
    }

    // ---- фаза 3.2: заголовки групп в сетке ----

    [Fact]
    public void Group_labels_match_the_sort_key()
    {
        var t = Make(Path.Combine("12.10_18.10", "2026-10-14_17-05-00_ПМП_Город.png"));
        Assert.Equal(t.DayText.ToUpperInvariant(), t.GroupLabel(ThumbGroups.Day).ToUpperInvariant());
        Assert.Equal(t.GroupLabel(ThumbGroups.Day), t.GroupLabel(ThumbGroups.Day).ToUpper(System.Globalization.CultureInfo.GetCultureInfo("ru-RU")));
        Assert.Equal(_s.PlaceNames[Place.City], t.GroupLabel(ThumbGroups.Place));
        Assert.Equal("", t.GroupLabel(ThumbGroups.None));

        var bare = Make(Path.Combine("Документы", "scan.png"));
        Assert.Equal("Без действия", bare.GroupLabel(ThumbGroups.Action));
        Assert.Equal("Место не определено", bare.GroupLabel(ThumbGroups.Place));
    }

    [Fact]
    public void Grid_panel_draws_group_headers_and_window_binds_mode()
    {
        var w = App("MainWindow.xaml");
        Assert.Contains("GroupMode=\"{Binding DataContext.ThumbGroupMode, RelativeSource={RelativeSource AncestorType=ListBox}}\"", w);
        var p = App("ThumbGridPanel.cs");
        Assert.Contains("GroupLabel(mode)", p);
        Assert.Contains("protected override void OnRender(DrawingContext dc)", p);
        Assert.Contains("s.RowsTop + (local / _cols) * _rowH", p);   // карточки ниже заголовка своей группы
        Assert.Contains("_groupsDirty = true;", p);
    }

    [Fact]
    public void Department_and_duty_frames_get_own_action_group_not_no_action()
    {
        var had = Make(Path.Combine("30.11_06.12", "Прогулы 06.12 15-20", "2026-12-06_15-29-00_Прогулы-Место_Палето-Бэй.png"));
        if (had.Meta.Kind == ShotKind.Had)
        {
            Assert.Null(had.Meta.Action);
            Assert.NotEqual("Без действия", had.GroupLabel(ThumbGroups.Action));
            Assert.DoesNotContain(" · ", had.GroupLabel(ThumbGroups.Action));
        }
        var f = Make(Path.Combine("x", "a.png")).Path;
        var review = new ThumbVM(f, new ShotMeta(f, ShotKind.Review, null, null, null, null, null, null, null), _s);
        Assert.Equal("Без действия", review.GroupLabel(ThumbGroups.Action));
    }

    [Fact]
    public void Action_sort_keeps_each_group_together()
    {
        var a = Make(Path.Combine("30.11_06.12", "2026-12-06_15-00-00_ПМП_Город.png"));
        var plain = Make(Path.Combine("Документы", "scan.png"));
        var duty = Make(Path.Combine("30.11_06.12", _s.DutyFolder, "Дежурство_06.12_14-00", "2026-12-06_14-05-00_Город.png"));
        var sorted = MainViewModel.SortThumbs(new[] { plain, duty, a }, ThumbSort.Action, _s).ToList();
        Assert.Same(a, sorted[0]);                 // действие — первым
        Assert.Same(plain, sorted[^1]);            // без действия — в конце
    }


    [Fact]
    public void Sort_button_orders_list_and_groups_follow_it()
    {
        // группы с заголовками в обоих стилях
        Assert.Equal(ThumbGroups.Day, ThumbGroups.For(ThumbSort.Time));
        Assert.Equal(ThumbGroups.Action, ThumbGroups.For(ThumbSort.Action));
        Assert.Equal(ThumbGroups.Action, ThumbGroups.For(ThumbSort.ActionRecent));
        Assert.Equal(ThumbGroups.Place, ThumbGroups.For(ThumbSort.Place));
        Assert.Contains("Tag=\"ActionRecent\"", App("MainWindow.xaml"));

        var w = App("MainWindow.xaml");
        Assert.Contains("x:Name=\"SortButton\"", w);
        Assert.Contains("{Binding ThumbSortText}", w);
        foreach (var tag in new[] { "Time", "Action", "Place" }) Assert.Contains("Tag=\"" + tag + "\"", w);
        Assert.Contains("vm.ThumbSortMode = mode;", App("MainWindow.xaml.cs"));

        var vm = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "..", "ShotDesk.ViewModels", "MainViewModel.Files.cs"));
        Assert.Contains("ThumbSort _thumbSort = ThumbSort.Time;", vm);                       // каждый запуск — «Сначала новые»
        Assert.Contains("SortThumbs(items.Take(FileLimit), _thumbSort, _s)", vm);           // самые новые кадры, затем выбранный порядок
        Assert.DoesNotContain("_s.ThumbSort = value", vm);                                   // выбор не сохраняется в настройки
    }

    [Fact]
    public void New_style_side_panel_and_tiles_are_sized_for_one_more_column()
    {
        Assert.Contains("MinItemWidth=\"{DynamicResource ThumbMinWidth}\"", App("MainWindow.xaml"));
        var shape = App(Path.Combine("Theme", "Tokens", "Shape.xaml"));
        // отдельный словарь, подключаемый последним: повторное подключение Shape.xaml из других словарей его не перекроет
        var fresh = App(Path.Combine("Theme", "New", "Tokens.xaml"));
        Assert.Contains("x:Key=\"SidePanelWidth\">372<", shape);
        Assert.Contains("x:Key=\"SidePanelWidth\">340<", fresh);
        Assert.Contains("x:Key=\"ThumbMinWidth\">215<", fresh);
        foreach (var part in new[] { "Controls.xaml", "Components.xaml" })
            Assert.DoesNotContain("x:Key=\"SidePanelWidth\"", App(Path.Combine("Theme", "New", part)));
        // всё, что переопределяет новый стиль, существует и в классических токенах (опечатка в имени ничего бы не перекрыла)
        foreach (System.Text.RegularExpressions.Match key in System.Text.RegularExpressions.Regex.Matches(fresh, "x:Key=\"([^\"]+)\""))
            Assert.Contains(key.Value, shape);
        // сначала загружаются все словари нового стиля, потом подменяются; токены — в конец
        var loader = App("UiStyleLoader.cs");
        var load = loader.IndexOf("tokens = Load(file);", StringComparison.Ordinal);
        var swap = loader.IndexOf("foreach (var (i, d) in swap) parts[i] = d;", StringComparison.Ordinal);
        Assert.True(load > 0 && swap > load);
        Assert.True(loader.IndexOf("parts.Add(tokens);", StringComparison.Ordinal) > swap);
        Assert.Contains("TryFindResource(\"SidePanelWidth\")", App("MainWindow.xaml.cs"));
    }

    [Fact]
    public void Grid_keeps_anchor_frame_in_place_when_columns_change()
    {
        var p = App("ThumbGridPanel.cs");
        Assert.Contains("anchor = AnchorIndex();", p);
        Assert.Contains("Selector { SelectedIndex: >= 0 } sel", p);   // якорь — выбранный кадр, если он виден
        Assert.Contains("if (r.Bottom - off > _viewH) off = r.Bottom - _viewH;", p);
        Assert.Contains("if (anchor >= 0) _offset = AnchorOffset(anchor, anchorScreen, extent);", p);   // место — до создания карточек
    }

    [Fact]
    public void Row_height_does_not_shrink_from_a_freshly_created_card()
    {
        // ползунок «упирался в середину»: новая карточка при первом измерении ниже, и строка сжималась
        var p = App("ThumbGridPanel.cs");
        Assert.Contains("(!_rowKnown || h > _rowH)", p);
        Assert.Contains("_rowKnown = false; _rowWidth = itemWidth;", p);
    }

    [Fact]
    public void Newest_first_by_actions_keeps_time_order_and_splits_runs()
    {
        var a1 = Make(Path.Combine("30.11_06.12", "2026-12-06_12-00-00_ПМП_Город.png"));
        var b1 = Make(Path.Combine("30.11_06.12", "2026-12-06_11-00-00_Таблетка_Город.png"));
        var a2 = Make(Path.Combine("30.11_06.12", "2026-12-06_10-00-00_ПМП_Город.png"));
        var sorted = MainViewModel.SortThumbs(new[] { a2, a1, b1 }, ThumbSort.ActionRecent, _s).ToList();
        Assert.Equal(new[] { a1, b1, a2 }, sorted);                      // строго по времени, как «Сначала новые»
        // подряд идущие кадры одного действия — одна группа: ПМП, Таблетка, снова ПМП (три заголовка, а не два)
        var labels = sorted.Select(t => t.GroupLabel(ThumbGroups.Action)).ToList();
        Assert.NotEqual(labels[0], labels[1]);
        Assert.Equal(labels[0], labels[2]);
    }

    // ---- фаза 3.3: панель кадра нового стиля ----

    [Fact]
    public void Inspector_cells_say_found_in_words()
    {
        Assert.Equal("есть", MainViewModel.StateOf("Камера ✓"));
        Assert.Equal("нет", MainViewModel.StateOf("Плашка —"));
        Assert.Equal("не понять", MainViewModel.StateOf("Телефон ?"));
        Assert.Equal("…", MainViewModel.StateOf("…"));
        Assert.Equal("", MainViewModel.StateOf(""));
    }

    [Fact]
    public void New_style_side_panel_uses_inspector_template()
    {
        var w = App("MainWindow.xaml");
        Assert.Contains("ContentTemplate=\"{DynamicResource InspectorTemplate}\"", w);
        Assert.Contains("x:Name=\"PreviewBody\" Margin=\"28,16,16,16\" Visibility=\"{Binding IsClassicStyle", w);   // классика — без изменений
        var n = App(Path.Combine("Theme", "New", "Components.xaml"));
        var t = n[n.IndexOf("x:Key=\"InspectorTemplate\"", StringComparison.Ordinal)..];
        foreach (var b in new[] { "OpenTransferCommand", "MoveToHadCommand", "MoveToBriefingCommand", "MoveToDutyCommand", "MoveToFolderCommand", "ReturnToReviewCommand", "DeleteCommand" })
            Assert.Contains("Command=\"{Binding " + b + "}\"", t);
        foreach (var k in new[] { "Tag=\"Ctrl+M\"", "Tag=\"Ctrl+Shift+M\"", "Tag=\"Ctrl+Shift+P\"", "Tag=\"Del\"" }) Assert.Contains(k, t);
        Assert.Contains("{Binding CameraState}", t);
        Assert.Contains("{Binding SelectionSubText}", t);
        // служебные строки «по папке», «по времени МСК» — в подсказке, а не в панели; моноширинного шрифта нет
        Assert.Contains("ToolTip=\"{Binding WhyText}\"", t);
        Assert.DoesNotContain("{Binding ActionText}", t);
        Assert.DoesNotContain("{Binding ShiftText}", t);
        Assert.DoesNotContain("Cascadia", n);
        Assert.Contains("{Binding DeleteLabel}", t);
    }

    [Fact]
    public void Department_event_picker_has_its_own_title()
    {
        // «В событие отдела» открывало выбор с заголовком «В какое дежурство перенести?»
        var d = App("Dialogs.cs");
        Assert.Contains("В какое событие отдела перенести?", d);
        Assert.Contains("vm.PickHadEvent = Dialogs.PickHadEvent;", App("App.xaml.cs"));
        foreach (var f in new[] { "MainViewModel.cs", "ReviewVM.cs" })
        {
            var src = File.ReadAllText(Path.Combine(ThemeSource.AppDir(), "..", "ShotDesk.ViewModels", f));
            Assert.Contains("HadChoice.Choose(_mover, PickHadEvent ?? PickDuty, out var msg)", src);
        }
    }
}
