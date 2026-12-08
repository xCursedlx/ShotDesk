using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using ShotDesk.Core;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

public partial class SettingsPage : UserControl
{
    readonly UIElement[] _sections;

    public SettingsPage()
    {
        InitializeComponent();
        _sections = new UIElement[] { Sec0, Sec1, Sec2, Sec3, Sec4, Sec5, Sec6, Sec7 };
        // стрелки вверх и вниз по пунктам меню открывают раздел (только стрелки; Tab ходит по странице как обычно)
        var navs = new[] { Nav0, Nav1, Nav2, Nav3, Nav4, Nav5, Nav6, Nav7 };
        foreach (var nav in navs)
            nav.PreviewKeyDown += (s, e) =>
            {
                if (e.Key is not (Key.Up or Key.Down) || s is not RadioButton cur) return;
                var i = Array.IndexOf(navs, cur) + (e.Key == Key.Down ? 1 : -1);
                if (i < 0 || i >= navs.Length) { e.Handled = true; return; }
                navs[i].IsChecked = true; navs[i].Focus(); e.Handled = true;
            };
        // «Отменить / Сохранить» появляются, когда есть изменения. Сверка дорогая (настройки целиком в JSON и обратно),
        // поэтому она идёт только после действий на странице, а пока их нет — не идёт совсем
        _check.Tick += (_, _) => { _check.Stop(); Vm?.RefreshDirty(TypingBox()?.IsDirty == true); };
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) CheckSoon(); else _check.Stop(); };
        // нажатия, ввод, выбор и возврат фокуса после диалога; прокрутка колесом и полосой сверку не запускает
        RoutedEventHandler touched = (_, e) => { if (e.OriginalSource is not ScrollBar) CheckSoon(); };
        foreach (var ev in new RoutedEvent[]
        {
            Mouse.PreviewMouseUpEvent, Keyboard.PreviewKeyUpEvent, Keyboard.GotKeyboardFocusEvent, Keyboard.LostKeyboardFocusEvent,
            TextBoxBase.TextChangedEvent, Selector.SelectionChangedEvent, RangeBase.ValueChangedEvent,
            ToggleButton.CheckedEvent, ToggleButton.UncheckedEvent,
        })
            AddHandler(ev, touched, true);
        // полоса сохранения плавно выезжает и уезжает: следим за страницей (после «Отменить» она новая)
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is SettingsVM was) was.PropertyChanged -= Vm_PropertyChanged;
            if (e.NewValue is SettingsVM now) now.PropertyChanged += Vm_PropertyChanged;
            SyncSaveBar();
            CheckSoon();
        };
        // после «Отменить» страница получает свежие значения: остаёмся в том же разделе
        DataContextChanged += (_, _) => { if (Vm is { } vm && vm.Section >= 0 && vm.Section < navs.Length) navs[vm.Section].IsChecked = true; };
        // Ctrl+S берёт и то, что ещё набирается в поле
        PreviewKeyDown += (_, e) => { if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) TypingBox()?.UpdateSource(); };
        // страница лежит поверх главного окна: ни Tab, ни стрелки не должны уводить фокус на то, что под ней
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Contained);
        // F6 из любого места страницы возвращает фокус в меню разделов (на выбранный пункт), не надо идти Shift+Tab через все поля
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.F6) return;
            (Array.Find(navs, n => n.IsChecked == true) ?? Nav0).Focus();
            e.Handled = true;
        };
        // страница показана: фокус на меню разделов (стрелки сразу работают здесь, Ctrl+S тоже)
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Dispatcher.BeginInvoke(new Action(() => { if (!(Array.Find(navs, n => n.IsChecked == true) ?? Nav0).Focus()) Focus(); }), System.Windows.Threading.DispatcherPriority.Input); };
    }

    SettingsVM? Vm => DataContext as SettingsVM;

    readonly System.Windows.Threading.DispatcherTimer _check = new() { Interval = TimeSpan.FromMilliseconds(250) };

    /// <summary>Сверить изменения чуть позже: несколько действий подряд — одна сверка.</summary>
    void CheckSoon()
    {
        if (IsVisible && !_check.IsEnabled) _check.Start();
    }

    bool _barShown;
    int _barRun;   // номер последнего запуска: опоздавшее окончание исчезновения не должно спрятать новую полосу

    void Vm_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsVM.HasBar) or nameof(SettingsVM.IsDirty)) SyncSaveBar();
        else CheckSoon();   // значение поменяла сама страница: выбранная папка, назначенная клавиша
    }

    void SyncSaveBar()
    {
        var vm = Vm;
        var show = vm is { HasBar: true };
        // кнопки прячем только внутри остающейся полосы: иначе уезжала бы пустая
        if (show) SaveButtons.Visibility = vm!.IsDirty ? Visibility.Visible : Visibility.Collapsed;
        if (show == _barShown) return;
        _barShown = show;
        var run = ++_barRun;
        var animate = IsVisible && vm is { AnimationsEnabled: true };
        var scale = Motion.Scale(vm?.AnimationSpeed ?? 1);
        SaveBar.IsHitTestVisible = show;
        if (show)
        {
            SaveBar.RenderTransform = null;
            SaveBar.Visibility = Visibility.Visible;
            Motion.FadeIn(SaveBar, animate, scale, dy: 16, ms: 200);
        }
        else
            Motion.FadeOut(SaveBar, animate, scale, () => { if (run == _barRun) SaveBar.Visibility = Visibility.Collapsed; }, dy: 16, ms: 220);
    }

    /// <summary>Привязка поля, в котором сейчас стоит курсор (значение уходит в настройки только когда из поля вышли).</summary>
    static System.Windows.Data.BindingExpression? TypingBox() =>
        Keyboard.FocusedElement is TextBox box ? box.GetBindingExpression(TextBox.TextProperty) : null;

    void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (_sections == null) return;   // Checked приходит ещё во время InitializeComponent
        if (sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var index)) return;
        if (Vm is { } page) page.Section = index;
        Body.ScrollToTop();
        for (int i = 0; i < _sections.Length; i++)
            _sections[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        if (index >= 0 && index < _sections.Length && Vm is { } vm)
            Motion.FadeIn(_sections[index], vm.AnimationsEnabled, Motion.Scale(vm.AnimationSpeed));
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var dlg = new OpenFolderDialog { Title = "Папка для скриншотов", InitialDirectory = vm.RootFolder };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) vm.RootFolder = dlg.FolderName;
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var dlg = new SaveFileDialog { Title = "Сохранить настройки", FileName = "shotdesk_settings.json", Filter = "Настройки ShotDesk (*.json)|*.json" };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) vm.ExportTo(dlg.FileName);
    }

    void Import_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var dlg = new OpenFileDialog { Title = "Загрузить настройки", Filter = "Настройки ShotDesk (*.json)|*.json" };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) vm.ImportFrom(dlg.FileName);
    }

    void TestSound_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (sender is not Button { DataContext: SoundRowVM row } btn || row.Selected.Value is not { } id) return;
        SoundBank.Play(id, vm.SoundVolume);
        AnimatePlay(btn, SoundSynth.Seconds(id));
    }

    // Кнопка «послушать»: пока играет мелодия, вместо ▶ пляшет эквалайзер.
    readonly Dictionary<Button, System.Windows.Threading.DispatcherTimer> _playTimers = new();

    void AnimatePlay(Button btn, double seconds)
    {
        if (btn.Content is not Grid { Children.Count: 2 } grid || grid.Children[0] is not UIElement glyph || grid.Children[1] is not StackPanel bars) return;
        // Трансформации из шаблона заморожены и не анимируются: у каждой полоски ставим свою, незамороженную.
        void Reset()
        {
            foreach (var b in bars.Children.OfType<Border>()) b.RenderTransform = new ScaleTransform(1, 0.2);
        }
        void Stop()
        {
            Reset();
            bars.Visibility = Visibility.Collapsed;
            glyph.Visibility = Visibility.Visible;
        }
        if (_playTimers.Remove(btn, out var old)) old.Stop();
        Reset();
        glyph.Visibility = Visibility.Collapsed;
        bars.Visibility = Visibility.Visible;
        int i = 0;
        foreach (var b in bars.Children.OfType<Border>())
        {
            if (b.RenderTransform is ScaleTransform st)
                st.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0.2, 1.0, TimeSpan.FromMilliseconds(180 + 70 * i))
                { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
            i++;
        }
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => { timer.Stop(); _playTimers.Remove(btn); Stop(); };
        _playTimers[btn] = timer;
        timer.Start();
    }

    void ClearStepPrev_Click(object sender, RoutedEventArgs e) => Vm?.SetStepKey(-1, "");
    void ClearStepNext_Click(object sender, RoutedEventArgs e) => Vm?.SetStepKey(1, "");
    void ClearPlaceKey_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && sender is Button { Tag: string tag } && Enum.TryParse<Place>(tag, out var place)) vm.SetHotkey(place, "");
    }

    void ClearNotesKey_Click(object sender, RoutedEventArgs e) { if (Vm != null) Vm.NotesHotkey = ""; }
    void ClearHudKey_Click(object sender, RoutedEventArgs e) { if (Vm != null) Vm.HudHotkey = ""; }

    void Hotkey_KeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || sender is not TextBox { Tag: string tag }) return;
        e.Handled = true;   // не даём полю напечатать символ
        var combo = HotkeyCapture.FromKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        if (combo == null) return;   // нажаты только модификаторы или неподдерживаемая клавиша
        if (tag == "HadPrev") vm.SetStepKey(-1, combo);
        else if (tag == "HadNext") vm.SetStepKey(1, combo);
        else if (tag == "Notes") vm.NotesHotkey = combo;
        else if (tag == "Hud") vm.HudHotkey = combo;
        else if (Enum.TryParse<Place>(tag, out var place)) vm.SetHotkey(place, combo);
    }
}
