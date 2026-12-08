using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ShotDesk.Core;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>
/// Окно заметок: книжное, живёт отдельно от главного (остаётся открытым, когда ShotDesk убран в трей).
/// Список и редактор сменяют друг друга сдвигом; всё сохраняется само.
/// </summary>
public partial class NotesWindow : Window
{
    readonly NotesVM _vm;
    readonly string _statePath;
    readonly NotesUiState _state;
    readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly DispatcherTimer _boundsTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    bool _loading, _loadFailed, _dirty, _fixing, _exiting, _placed, _hiding;
    int _undoShownFor = -1;

    public NotesWindow(NotesVM vm, string statePath)
    {
        InitializeComponent();
        _vm = vm;
        _statePath = statePath;
        _state = NotesUiState.Load(statePath);
        DataContext = vm;
        Root.RenderTransform = new ScaleTransform(1, 1);

        _loading = true;
        Editor.Document = NotesEditor.NewDocument();
        _loading = false;

        vm.EditorOpening += OnEditorOpening;
        vm.EditorClosing += FlushContent;
        vm.UndoFailed += ShowInfo;
        vm.Saved += PulseSaved;
        vm.PropertyChanged += OnVmChanged;
        DataObject.AddPastingHandler(Editor, OnPasting);
        DataObject.AddCopyingHandler(Editor, OnCopying);
        _expandTimer.Tick += (_, _) =>
        {
            _expandTimer.Stop();
            if (_expandFolder is { Collapsed: true } f) _vm.SetCollapsed(f, false);   // подержали заметку над свёрнутой папкой — раскрываем
        };

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); FlushContent(); _vm.FlushTitle(); };
        _boundsTimer.Tick += (_, _) => { _boundsTimer.Stop(); SaveBounds(); };
        _undoTimer.Tick += (_, _) => { _undoTimer.Stop(); _vm.HideUndo(_undoShownFor); };

        SizeChanged += (_, _) => { if (!_animating) ApplyLimits(); QueueBounds(); };
        LocationChanged += (_, _) => QueueBounds();
        Deactivated += (_, _) =>
        {
            FlushContent();
            _vm.FlushTitle();
            // шторку задвигаем, когда с заметок ушли (не сразу: меню и диалоги ненадолго забирают фокус)
            if (_peek) Dispatcher.BeginInvoke(new Action(async () =>
            {
                await Task.Delay(350);
                if (!IsActive && !IsKeyboardFocusWithin && OwnedWindows.Count == 0) ClosePeek();
            }));
        };
        PreviewKeyDown += Window_PreviewKeyDown;
        PreviewMouseDown += CommitRenameOnOutsideClick;
        Deactivated += (_, _) => { if (_vm.EditingFolder is { } f && !IsKeyboardFocusWithin) _vm.EndRename(f, commit: true); };
        ThemeManager.Changed += OnThemeChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closed += (_, _) => { ThemeManager.Changed -= OnThemeChanged; Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; };
        UpdateTitleHint();
    }

    // ───────────── показ и скрытие ─────────────

    /// <summary>Показывает окно (на сохранённом месте; при первом открытии — рядом с главным окном).</summary>
    public void ShowAnimated(Window? main, bool activate = true)
    {
        if (_absorbing) CompleteMorphNow();   // позвали, пока втягивалось: сначала спрятать до конца, потом показать заново
        _hiding = false;
        _hiddenWithMain = false;
        AttachMain(main);
        if (!_placed)
        {
            RectD? m = main is { IsVisible: true, WindowState: WindowState.Normal } ? new RectD(main.Left, main.Top, main.ActualWidth, main.ActualHeight) : null;
            var r = NotesLayout.Restore(_state.Bounds, WindowFit.WorkAreas(), m);
            Left = r.X; Top = r.Y; Width = r.W; Height = r.H;
            _placed = true;
        }
        bool wasVisible = IsVisible;
        if (!wasVisible) { ResetRoot(); RestoreDock(); }   // было пристыковано — сразу на место у главного окна
        if (!wasVisible && _dock == DockSide.None && !OnScreen()) PlaceFresh(main);   // монитор отключили, пока окно было спрятано
        ShowActivated = activate;   // вместе с главным окном — без перехвата фокуса
        Show();
        ShowActivated = true;
        SettleRestoredDock();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (activate) Activate();
        if (!wasVisible && !EmergeShow()) AnimateRoot(show: true, then: null);   // пристыкованные выходят из шва главного окна
        _state.Open = true;
        _state.Save(_statePath);
    }

    bool OnScreen()
    {
        double w = ActualWidth > 0 ? ActualWidth : Width, h = ActualHeight > 0 ? ActualHeight : Height;
        return NotesLayout.IsOnScreen(new RectD(Left, Top, w, h), WindowFit.WorkAreas());
    }

    /// <summary>Ставит окно заново: рядом с главным (на его мониторе) или у правого края основного монитора; стыковка сбрасывается.</summary>
    void PlaceFresh(Window? main)
    {
        if (_dock != DockSide.None) Undock();
        _state.Dock = DockSide.None; _state.Strip = false; _pendingRedock = DockSide.None;
        RectD? m = main is { IsVisible: true, WindowState: WindowState.Normal } ? new RectD(main.Left, main.Top, main.ActualWidth, main.ActualHeight) : null;
        var r = NotesLayout.FirstPlacement(m, WindowFit.WorkAreas());
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        Left = r.X; Top = r.Y; Width = r.W; Height = r.H;
        _placed = true;
        _state.Bounds = new WindowBounds(r);
        _state.Save(_statePath);
    }

    /// <summary>
    /// Резервная кнопка «Сбросить положение заметок»: с любого места (за краем, на другом мониторе, в полоске) окно возвращается
    /// к главному окну и примагничивается с обычной анимацией — с той стороны, где есть место.
    /// </summary>
    public void BringBack(Window? main)
    {
        AttachMain(main);
        if (_dock != DockSide.None) Undock();
        if (!IsVisible || !OnScreen()) PlaceFresh(main);      // сначала на экран, потом летит к главному окну
        if (!IsVisible) { ResetRoot(); ShowActivated = true; Show(); }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _state.Open = true;
        if (!MainUsable)
        {
            // главное окно в трее: заметки встанут рядом и прилипнут, когда оно появится
            _pendingRedock = DockSide.Right;
            _state.Dock = DockSide.Right;
            _state.Save(_statePath);
            Activate();
            return;
        }
        var m = MainRect();
        var wa = WorkAreaFor(m);
        var side = m.Right + 6 + PortraitW <= wa.Right ? DockSide.Right
                 : m.X - 6 - PortraitW >= wa.X ? DockSide.Left
                 : DockSide.Right;                                // места нет ни с одной стороны: полоска у правого края
        DockTo(side);
        Activate();
    }

    /// <summary>Мониторы изменились (отключили, сменили разрешение): если окно осталось за краем — возвращаем.</summary>
    void OnDisplaySettingsChanged(object? s, EventArgs e) =>
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            await Task.Delay(900);                                   // пусть Windows закончит перестройку экранов
            if (IsVisible && _dock == DockSide.None && !_userMove && !OnScreen()) BringBack(_main);
        }));

    public void Toggle(Window? main)
    {
        if (IsVisible && _stripShown && !_hiding && WindowState != WindowState.Minimized) { ExpandStrip(); return; }   // полоска — развернуть
        if (IsVisible && IsActive && WindowState != WindowState.Minimized) HideAnimated();
        else ShowAnimated(main);
    }

    /// <summary>Кнопка на главном окне: заметки видны — спрятать, нет (скрыты или свёрнуты) — показать.</summary>
    public void ToggleFromMain(Window? main)
    {
        if (IsVisible && !_hiding && WindowState != WindowState.Minimized) HideAnimated();
        else ShowAnimated(main);
    }

    public void HideAnimated()
    {
        if (!IsVisible || _hiding) return;
        _hiding = true;
        FlushContent();
        _vm.FlushTitle();
        SaveBounds();
        _state.Open = false;
        _state.Save(_statePath);
        // пристыкованные — втягиваются в главное окно, как при переносе
        if (AbsorbHide(() => _hiding = false)) return;
        AnimateRoot(show: false, then: () =>
        {
            if (!_hiding) return;   // пока гасло, окно снова позвали
            Hide();
            _hiding = false;
            ResetRoot();
        });
    }

    /// <summary>Перед выходом из программы: всё сохранить; окно откроется при следующем запуске, если было открыто.</summary>
    public void PrepareExit()
    {
        _exiting = true;
        FlushContent();
        _vm.FlushTitle();
        if (IsVisible) SaveBounds();
        SaveDockState();   // учитывает и стыковку, ждущую главное окно
        _state.Save(_statePath);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;   // крестик прячет окно, заметки остаются в трее
            HideAnimated();
            return;
        }
        FlushContent();
        base.OnClosing(e);
    }

    /// <summary>
    /// Содержимое — снова видимым и в натуральную величину. Затухание при скрытии держит прозрачность 0 до следующей
    /// анимации; показ через «выход из шва» (пристыкованные) её не запускает — без сброса окно появлялось пустым.
    /// </summary>
    void ResetRoot()
    {
        Root.BeginAnimation(OpacityProperty, null);
        Root.Opacity = 1;
        if (Root.RenderTransform is ScaleTransform st)
        {
            st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            st.ScaleX = 1; st.ScaleY = 1;
        }
    }

    void AnimateRoot(bool show, Action? then)
    {
        var st = new ScaleTransform(1, 1);
        Root.RenderTransform = st;
        if (!Motion.Enabled)
        {
            Root.BeginAnimation(OpacityProperty, null);
            Root.Opacity = 1;
            then?.Invoke();
            return;
        }
        var d = Ms(show ? 190 : 120);
        IEasingFunction ease = show ? new CubicEase { EasingMode = EasingMode.EaseOut } : new CubicEase { EasingMode = EasingMode.EaseIn };
        double from = show ? 0.97 : 1, to = show ? 1 : 0.98;
        var fade = new DoubleAnimation(show ? 0 : 1, show ? 1 : 0, d) { EasingFunction = ease };
        if (then != null) fade.Completed += (_, _) => then();
        Root.BeginAnimation(OpacityProperty, fade);
        st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(from, to, d) { EasingFunction = ease });
        st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(from, to, d) { EasingFunction = ease });
    }

    static Duration Ms(double ms) => TimeSpan.FromMilliseconds(Math.Max(1, ms * Motion.Factor));

    void QueueBounds()
    {
        if (!IsLoaded || !IsVisible) return;
        _boundsTimer.Stop();
        _boundsTimer.Start();
    }

    void SaveBounds()
    {
        if (!_placed || _dock != DockSide.None || _animating || _strip || _wide) return;   // у пристыкованного место задаёт главное окно
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.Width <= 0 || r.Height <= 0 || double.IsInfinity(r.Width)) return;
        _state.Bounds = new WindowBounds(new RectD(r.X, r.Y, r.Width, r.Height));
        _state.PortraitWidth = r.Width;
        _state.PortraitHeight = r.Height;
        _state.Save(_statePath);
    }

    void OnThemeChanged(bool _) => Dispatcher.BeginInvoke(new Action(() =>
    {
        // отмеченные пункты чек-листа красятся цветом темы — перекрашиваем, не считая это правкой
        _loading = true;
        try { NotesEditor.RestyleChecklist(Editor.Document, animate: false); }
        finally { _loading = false; }
    }), DispatcherPriority.Background);

    // ───────────── клавиши окна ─────────────

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox { Name: "RenameBox" }) return;
        var mods = Keyboard.Modifiers;
        if (e.Key == Key.Escape)
        {
            if (BackupsOpen) { HideBackups(); e.Handled = true; }
            else if (_vm.IsEditorOpen) { GoBack(); e.Handled = true; }
            else if (_vm.IsSearching) { _vm.Query = ""; e.Handled = true; }
            else { HideAnimated(); e.Handled = true; }
            return;
        }
        if (mods == ModifierKeys.Control && e.Key == Key.N) { HideBackups(); NewNote(null); e.Handled = true; return; }
        if (mods == ModifierKeys.Control && e.Key == Key.F)
        {
            HideBackups();
            if (_vm.IsEditorOpen) GoBack();
            Dispatcher.BeginInvoke(new Action(() => { SearchBox.Focus(); SearchBox.SelectAll(); }), DispatcherPriority.Input);
            e.Handled = true;
        }
    }

    // ───────────── список ─────────────

    void NewNote(string? folderId)
    {
        if (_vm.IsEditorOpen) GoBack();
        _vm.NewNote(folderId);
    }

    void NewNote_Click(object sender, RoutedEventArgs e) => NewNote(null);

    void NewFolder_Click(object sender, RoutedEventArgs e) => _vm.NewFolderCommand.Execute(null);

    void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm.Hits.FirstOrDefault() is { } h) { _vm.Open(h.Row.Id); e.Handled = true; }
    }

    void Row_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && IsVisible) Motion.FadeInNow(fe, dy: 6, ms: 180);
    }

    void Row_Click(object sender, RoutedEventArgs e)
    {
        if (DateTime.Now < _noClickUntil) return;   // кнопку отпустили после перетаскивания — это не щелчок
        if (sender is FrameworkElement { DataContext: NoteRowVM r }) _vm.Open(r.Id);
    }

    void Hit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NoteHitVM h }) _vm.Open(h.Row.Id);
    }

    void RowPin_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;   // иначе щелчок дойдёт до строки и откроет заметку
        if (sender is not FrameworkElement { DataContext: NoteRowVM r } fe) return;
        AnimateOut(RowOf(fe), () => _vm.TogglePin(r.Id));
    }

    void RowMore_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: NoteRowVM r } fe) return;
        var menu = NewMenu(fe);
        FillRowMenu(menu, r, RowOf(fe));
        menu.IsOpen = true;
    }

    void Row_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: NoteRowVM r, ContextMenu: { } menu } fe) return;
        menu.Items.Clear();
        menu.PlacementTarget = fe;
        FillRowMenu(menu, r, fe);
    }

    void FillRowMenu(ContextMenu menu, NoteRowVM r, FrameworkElement row)
    {
        menu.Items.Add(Item("Открыть", () => _vm.Open(r.Id)));
        menu.Items.Add(Item(r.Pinned ? "Открепить" : "Закрепить", () => AnimateOut(row, () => _vm.TogglePin(r.Id))));
        menu.Items.Add(Item("Копировать для Discord", () => CopyNoteForDiscord(r.Id)));
        menu.Items.Add(Item("Переместить в папку…", () => ShowMoveMenu(row, r.Id)));
        menu.Items.Add(Item("Удалить", () => AnimateOut(row, () => _vm.Delete(r.Id)), danger: true));
    }

    void ShowMoveMenu(FrameworkElement anchor, string noteId)
    {
        var current = _vm.Store.Get(noteId)?.FolderId;
        var menu = NewMenu(anchor);
        foreach (var t in _vm.MoveTargets)
        {
            var target = t;
            var it = Item((t.FolderId == current ? "✓  " : "") + t.Name, () =>
            {
                if (target.FolderId == current) return;
                if (_vm.Current?.Id == noteId) _vm.MoveTo(noteId, target.FolderId);
                else AnimateOut(anchor, () => _vm.MoveTo(noteId, target.FolderId));
            });
            menu.Items.Add(it);
        }
        // первое меню ещё закрывается — открываем следующее после него
        Dispatcher.BeginInvoke(new Action(() => menu.IsOpen = true), DispatcherPriority.Input);
    }

    ContextMenu NewMenu(FrameworkElement anchor) => new()
    {
        Style = (Style)FindResource("ThemedMenu"),
        PlacementTarget = anchor,
        Placement = PlacementMode.Bottom,
    };

    MenuItem Item(string text, Action run, bool danger = false)
    {
        var it = new MenuItem { Header = text, Style = (Style)FindResource("ThemedMenuItem") };
        if (danger) it.SetResourceReference(ForegroundProperty, "ErrBrush");
        it.Click += (_, _) => run();
        return it;
    }

    /// <summary>Строка заметки, внутри которой нажата кнопка.</summary>
    static FrameworkElement RowOf(FrameworkElement inner)
    {
        DependencyObject? d = VisualTreeHelper.GetParent(inner);
        while (d != null)
        {
            if (d is Button b && b.DataContext is NoteRowVM && b != inner) return b;
            d = VisualTreeHelper.GetParent(d);
        }
        return inner;
    }

    /// <summary>Строка гаснет и схлопывается по высоте, затем выполняется действие (удаление, закреп, перенос).</summary>
    static void AnimateOut(FrameworkElement el, Action then)
    {
        if (!Motion.Enabled || !el.IsLoaded || el.ActualHeight <= 0) { then(); return; }
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var h = new DoubleAnimation(el.ActualHeight, 0, Ms(190)) { EasingFunction = ease };
        bool done = false;
        h.Completed += (_, _) =>
        {
            if (done) return;
            done = true;
            try { then(); }
            finally
            {
                // если строка осталась (действие ничего не убрало) — вернуть её как была
                el.BeginAnimation(HeightProperty, null);
                el.BeginAnimation(OpacityProperty, null);
                el.Height = double.NaN;
                el.Opacity = 1;
            }
        };
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, Ms(130)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
        el.BeginAnimation(HeightProperty, h);
    }

    // ───────────── папки ─────────────

    void FolderHead_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: NoteFolderVM f } || f.IsEditing) return;
        if (e.OriginalSource is DependencyObject src && FindParent<TextBox>(src) != null) return;
        _vm.SetCollapsed(f, !f.Collapsed);
    }

    void FolderNewNote_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: NoteFolderVM f }) NewNote(f.Id);
    }

    void FolderMore_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: NoteFolderVM f } fe) return;
        var menu = NewMenu(fe);
        FillFolderMenu(menu, f, fe);
        menu.IsOpen = true;
    }

    void Folder_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: NoteFolderVM f, ContextMenu: { } menu } fe) return;
        if (f.IsEditing) { e.Handled = true; return; }
        menu.Items.Clear();
        menu.PlacementTarget = fe;
        FillFolderMenu(menu, f, fe);
    }

    void FillFolderMenu(ContextMenu menu, NoteFolderVM f, FrameworkElement anchor)
    {
        menu.Items.Add(Item("Новая заметка в папке", () => NewNote(f.Id)));
        menu.Items.Add(Item("Переименовать", () => _vm.BeginRename(f)));
        menu.Items.Add(Item("Экспорт папки…", () => ExportFolder(f.Id)));
        menu.Items.Add(Item("Удалить папку", () => AnimateOut(FolderBlock(anchor) ?? anchor, () => _vm.DeleteFolder(f.Id)), danger: true));
    }

    /// <summary>Весь блок папки (заголовок и её заметки) — корень шаблона папки.</summary>
    static FrameworkElement? FolderBlock(DependencyObject inner)
    {
        DependencyObject? d = inner;
        FrameworkElement? last = null;
        while (d != null)
        {
            if (d is ContentPresenter cp && cp.Content is NoteFolderVM) return last ?? cp;
            if (d is FrameworkElement fe) last = fe;
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    void RenameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox tb) FocusRename(tb);
    }

    // новая папка: поле имени появляется уже видимым, ещё до того как строка встала в список, — ловим и загрузку
    void RenameBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true } tb) FocusRename(tb);
    }

    /// <summary>Курсор в поле имени папки, имя выделено: можно сразу печатать. Строка ещё анимируется — пробуем ещё раз чуть позже.</summary>
    void FocusRename(TextBox tb, int attempt = 0)
    {
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (!tb.IsVisible || tb.DataContext is not NoteFolderVM { IsEditing: true }) return;
            if (!IsActive) Activate();
            tb.Focus();
            Keyboard.Focus(tb);
            tb.SelectAll();
            tb.BringIntoView();
            if (!tb.IsKeyboardFocused && attempt < 3)
            {
                await Task.Delay(60);
                FocusRename(tb, attempt + 1);
            }
        }), DispatcherPriority.ContextIdle);
    }

    /// <summary>Щелчок мимо поля имени папки — имя сохраняется (даже если поле так и не получило фокус).</summary>
    void CommitRenameOnOutsideClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.EditingFolder is not { } f) return;
        if (FindParent<TextBox>(e.OriginalSource as DependencyObject) is { Name: "RenameBox" }) return;
        _vm.EndRename(f, commit: true);
    }

    void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: NoteFolderVM f }) return;
        if (e.Key == Key.Enter) { _vm.EndRename(f, commit: true); e.Handled = true; }
        else if (e.Key == Key.Escape) { _vm.EndRename(f, commit: false); e.Handled = true; }
    }

    void RenameBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NoteFolderVM f }) _vm.EndRename(f, commit: true);
    }

    static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    // ───────────── отмена удаления ─────────────

    void Undo_Click(object sender, RoutedEventArgs e) => _vm.UndoCommand.Execute(null);

    void ShowToast()
    {
        _undoShownFor = _vm.UndoToken;
        _undoTimer.Stop();
        _undoTimer.Start();
        bool already = UndoToast.Visibility == Visibility.Visible && UndoToast.Opacity > 0.5;
        UndoToast.Visibility = Visibility.Visible;
        if (already)
        {
            // новое сообщение поверх старого: лёгкий «кивок» вместо повторного выезда
            var s = new ScaleTransform(1, 1);
            UndoToast.RenderTransformOrigin = new Point(0.5, 0.5);
            UndoToast.RenderTransform = s;
            if (Motion.Enabled)
            {
                var a = new DoubleAnimation(0.96, 1, Ms(200)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
                s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
                s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
            return;
        }
        Motion.FadeInNow(UndoToast, dy: 18, ms: 220);
    }

    void HideToast()
    {
        _undoTimer.Stop();
        if (UndoToast.Visibility != Visibility.Visible) return;
        if (!Motion.Enabled) { UndoToast.Visibility = Visibility.Collapsed; return; }
        var move = new TranslateTransform();
        UndoToast.RenderTransform = move;
        var fade = new DoubleAnimation(UndoToast.Opacity, 0, Ms(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) =>
        {
            if (_vm.HasUndo) return;   // за это время появилось новое сообщение
            UndoToast.Visibility = Visibility.Collapsed;
            UndoToast.BeginAnimation(OpacityProperty, null);
            UndoToast.Opacity = 1;
        };
        UndoToast.BeginAnimation(OpacityProperty, fade);
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 12, Ms(160)));
    }

    // ───────────── переходы список ↔ редактор ─────────────

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(NotesVM.IsEditorOpen): SwitchScreen(_vm.IsEditorOpen); break;
            case nameof(NotesVM.CurrentPinned): UpdatePin(animate: true); break;
            case nameof(NotesVM.UndoToken): if (_vm.HasUndo) ShowToast(); break;
            case nameof(NotesVM.HasUndo): if (!_vm.HasUndo) HideToast(); break;
            case nameof(NotesVM.EditorTitle): UpdateTitleHint(); break;
        }
    }

    void SwitchScreen(bool editor)
    {
        if (_wide)
        {
            // горизонтальное окно: список всегда слева, справа — заметка или подсказка
            ListScreen.Visibility = Visibility.Visible;
            EditorScreen.Visibility = editor ? Visibility.Visible : Visibility.Collapsed;
            EditorPlaceholder.Visibility = editor ? Visibility.Collapsed : Visibility.Visible;
            if (IsVisible) Motion.FadeInNow(editor ? EditorScreen : EditorPlaceholder, dy: editor ? 0 : 4, ms: 170, dx: editor ? 8 : 0);
            FocusAfterSwitch(editor);
            return;
        }
        var show = editor ? EditorScreen : ListScreen;
        var hide = editor ? ListScreen : EditorScreen;
        double dir = editor ? 1 : -1;
        show.Visibility = Visibility.Visible;
        if (!Motion.Enabled || !IsVisible)
        {
            hide.Visibility = Visibility.Collapsed;
            foreach (var g in new[] { show, hide }) { g.BeginAnimation(OpacityProperty, null); g.Opacity = 1; g.RenderTransform = null; }
            FocusAfterSwitch(editor);
            return;
        }
        var inEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var outEase = new CubicEase { EasingMode = EasingMode.EaseIn };
        var ts = new TranslateTransform(36 * dir, 0);
        show.RenderTransform = ts;
        show.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(230)) { EasingFunction = inEase });
        ts.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(36 * dir, 0, Ms(230)) { EasingFunction = inEase });

        var th = new TranslateTransform();
        hide.RenderTransform = th;
        var fade = new DoubleAnimation(1, 0, Ms(150)) { EasingFunction = outEase };
        fade.Completed += (_, _) =>
        {
            if (_vm.IsEditorOpen != editor) return;   // за это время переключились обратно
            hide.Visibility = Visibility.Collapsed;
            hide.BeginAnimation(OpacityProperty, null);
            hide.Opacity = 1;
            hide.RenderTransform = null;
        };
        hide.BeginAnimation(OpacityProperty, fade);
        th.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -20 * dir, Ms(150)) { EasingFunction = outEase });
        FocusAfterSwitch(editor);
    }

    void FocusAfterSwitch(bool editor) => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (!editor) { ListScroll.Focus(); return; }
        if (_vm.IsNewNote) { TitleBox.Focus(); return; }
        Editor.Focus();
        Editor.CaretPosition = Editor.Document.ContentEnd;
    }), DispatcherPriority.Input);

    void GoBack()
    {
        if (!_vm.IsEditorOpen) return;
        bool empty = !_loadFailed && NotesEditor.IsEmpty(Editor.Document);
        _vm.CloseEditor(empty);
    }

    void Back_Click(object sender, RoutedEventArgs e) => GoBack();

    void UpdatePin(bool animate)
    {
        if (_vm.CurrentPinned) PinBtn.SetResourceReference(ForegroundProperty, "AccentBrush");
        else PinBtn.ClearValue(ForegroundProperty);
        PinBtn.ToolTip = _vm.CurrentPinned ? "Открепить" : "Закрепить";
        if (!animate || !Motion.Enabled) return;
        var s = new ScaleTransform(1, 1);
        PinIcon.RenderTransformOrigin = new Point(0.5, 0.5);
        PinIcon.RenderTransform = s;
        var a = new DoubleAnimation(0.6, 1, Ms(260)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 } };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    void EditorPin_Click(object sender, RoutedEventArgs e) => _vm.TogglePinCurrentCommand.Execute(null);

    void EditorMore_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Current is not { } cur || sender is not FrameworkElement fe) return;
        var menu = NewMenu(fe);
        menu.Placement = PlacementMode.Bottom;
        menu.Items.Add(Item("Копировать для Discord", () => CopyForDiscord(wholeNote: true)));
        menu.Items.Add(Item("Переместить в папку…", () => ShowMoveMenu(fe, cur.Id)));
        menu.Items.Add(Item("Удалить заметку", () => _vm.DeleteCurrentCommand.Execute(null), danger: true));
        menu.IsOpen = true;
    }

    // ───────────── редактор ─────────────

    void OnEditorOpening(NoteMeta n)
    {
        _saveTimer.Stop();
        _loading = true;
        _loadFailed = false;
        LoadError.Visibility = Visibility.Collapsed;
        Editor.IsReadOnly = false;
        var doc = NotesEditor.NewDocument();
        try
        {
            var bytes = _vm.Store.ReadContent(n.Id);
            if (bytes == null && _vm.Store.HasContent(n.Id)) throw new System.IO.IOException("файл содержимого занят или недоступен");
            NotesEditor.Load(doc, bytes);
        }
        catch (Exception ex)
        {
            AppLog.Write($"Заметки: не открыто содержимое {n.Id}: {ex.Message}");
            _loadFailed = true;
            Editor.IsReadOnly = true;
            LoadErrorText.Text = "Не удалось открыть текст заметки, поэтому она открыта только для чтения и не будет перезаписана. " +
                                 "Попробуйте открыть её ещё раз или восстановите из резервной копии.";
            LoadError.Visibility = Visibility.Visible;
            doc = NotesEditor.NewDocument();
        }
        Editor.Document = doc;
        Editor.IsUndoEnabled = false;   // история правок — только этой заметки
        Editor.IsUndoEnabled = true;
        _dirty = false;
        _loading = false;
        UpdateTitleHint();
        UpdatePin(animate: false);
        UpdateToolbar();
        Editor.ScrollToHome();
    }

    void MarkDirty()
    {
        if (_loading || _loadFailed || !_vm.IsEditorOpen) return;
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Сохраняет несохранённое содержимое открытой заметки (по таймеру, при уходе, при закрытии).</summary>
    void FlushContent()
    {
        if (!_dirty || _loadFailed || _vm.Current == null) return;
        _saveTimer.Stop();
        _dirty = false;
        try
        {
            var bytes = NotesEditor.Save(Editor.Document);
            _vm.SaveContent(bytes, NotesEditor.PlainText(Editor.Document));
        }
        catch (Exception ex)
        {
            _dirty = true;
            AppLog.Write("Заметки: не сохранено: " + ex.Message);
            LoadErrorText.Text = "Не удалось сохранить заметку: " + ex.Message + ". Повторю при следующей правке.";
            LoadError.Visibility = Visibility.Visible;
        }
    }

    void PulseSaved()
    {
        if (LoadError.Visibility == Visibility.Visible && !_loadFailed) LoadError.Visibility = Visibility.Collapsed;
        if (!Motion.Enabled) return;
        var k = new DoubleAnimationUsingKeyFrames();
        k.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160))));
        k.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1100))));
        k.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1500))));
        SavedMark.BeginAnimation(OpacityProperty, k);
    }

    void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        if (!_fixing)
        {
            _fixing = true;
            try { NotesEditor.SplitTypedIntoBox(Editor); }
            finally { _fixing = false; }
        }
        MarkDirty();
    }

    void Editor_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || _fixing) return;
        _fixing = true;
        try { NotesEditor.KeepCaretAfterBox(Editor); }
        finally { _fixing = false; }
        UpdateToolbar();
    }

    void UpdateToolbar()
    {
        BoldBtn.IsChecked = NotesEditor.IsBold(Editor);
        ItalicBtn.IsChecked = NotesEditor.IsItalic(Editor);
        UnderlineBtn.IsChecked = NotesEditor.IsUnderline(Editor);
        StrikeBtn.IsChecked = NotesEditor.IsStrike(Editor);
        var h = NotesEditor.HeadingLevel(Editor);
        H1Btn.IsChecked = h == 1;
        H2Btn.IsChecked = h == 2;
        var list = (Editor.Selection.Start.Paragraph?.Parent as ListItem)?.List;
        BulletsBtn.IsChecked = list != null && list.MarkerStyle is not (TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin or TextMarkerStyle.UpperLatin or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman);
        NumbersBtn.IsChecked = list != null && !BulletsBtn.IsChecked.Value;
        CheckBtn.IsChecked = NotesEditor.InChecklist(Editor);
        ImageBtn.IsChecked = false;
    }

    void Format(Action a)
    {
        if (_loadFailed) { UpdateToolbar(); return; }
        a();
        Editor.Focus();
        MarkDirty();
        UpdateToolbar();
    }

    void Bold_Click(object sender, RoutedEventArgs e) => Format(() => EditingCommands.ToggleBold.Execute(null, Editor));
    void Italic_Click(object sender, RoutedEventArgs e) => Format(() => EditingCommands.ToggleItalic.Execute(null, Editor));
    void Underline_Click(object sender, RoutedEventArgs e) => Format(() => EditingCommands.ToggleUnderline.Execute(null, Editor));
    void Strike_Click(object sender, RoutedEventArgs e) => Format(() => NotesEditor.ToggleStrike(Editor));
    void H1_Click(object sender, RoutedEventArgs e) => Format(() => NotesEditor.ToggleHeading(Editor, 1));
    void H2_Click(object sender, RoutedEventArgs e) => Format(() => NotesEditor.ToggleHeading(Editor, 2));
    void Bullets_Click(object sender, RoutedEventArgs e) => Format(() => EditingCommands.ToggleBullets.Execute(null, Editor));
    void Numbers_Click(object sender, RoutedEventArgs e) => Format(() => EditingCommands.ToggleNumbering.Execute(null, Editor));
    void Check_Click(object sender, RoutedEventArgs e) => Format(() => { _fixing = true; try { NotesEditor.ToggleChecklist(Editor); } finally { _fixing = false; } });

    void Image_Click(object sender, RoutedEventArgs e)
    {
        ImageBtn.IsChecked = false;
        if (_loadFailed) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Добавить картинку",
            Filter = "Картинки|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|Все файлы|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames) InsertImageFile(f);
        Editor.Focus();
    }

    void InsertImageFile(string path)
    {
        var bmp = NotesEditor.LoadFile(path);
        if (bmp == null)
        {
            LoadErrorText.Text = "Не удалось открыть картинку " + System.IO.Path.GetFileName(path) + ".";
            LoadError.Visibility = Visibility.Visible;
            return;
        }
        NotesEditor.InsertImage(Editor, bmp);
        MarkDirty();
    }

    void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_loadFailed) return;
        var mods = Keyboard.Modifiers;
        if ((e.Key == Key.Enter || e.Key == Key.Back) && mods == ModifierKeys.None)
        {
            _fixing = true;
            try { if (NotesEditor.HandleKey(Editor, e.Key)) { e.Handled = true; MarkDirty(); UpdateToolbar(); } }
            finally { _fixing = false; }
            return;
        }
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.C)
        {
            CopyForDiscord();
            e.Handled = true;
            return;
        }
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            Action? a = e.Key switch
            {
                Key.D7 or Key.NumPad7 => () => EditingCommands.ToggleNumbering.Execute(null, Editor),
                Key.D8 or Key.NumPad8 => () => EditingCommands.ToggleBullets.Execute(null, Editor),
                Key.D9 or Key.NumPad9 => () => { _fixing = true; try { NotesEditor.ToggleChecklist(Editor); } finally { _fixing = false; } },
                Key.X => () => NotesEditor.ToggleStrike(Editor),
                _ => null,
            };
            if (a != null) { Format(a); e.Handled = true; }
            return;
        }
        if (mods == ModifierKeys.Control)
        {
            Action? a = e.Key switch
            {
                Key.D1 or Key.NumPad1 => () => NotesEditor.ToggleHeading(Editor, 1),
                Key.D2 or Key.NumPad2 => () => NotesEditor.ToggleHeading(Editor, 2),
                Key.D0 or Key.NumPad0 => () => NotesEditor.ToggleHeading(Editor, 0),
                _ => null,
            };
            if (a != null) { Format(a); e.Handled = true; }
        }
    }

    void Editor_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_loadFailed || e.ClickCount > 1) return;
        _fixing = true;
        try
        {
            if (NotesEditor.TryToggleAt(Editor, e.GetPosition(Editor))) { e.Handled = true; MarkDirty(); }
        }
        finally { _fixing = false; }
    }

    void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (_loadFailed) { e.CancelCommand(); return; }
        var data = e.DataObject;
        bool hasText = data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text);
        if (!hasText && NotesEditor.HasImage(data))
        {
            e.CancelCommand();
            var bmp = NotesEditor.FromClipboard(data);
            if (bmp != null) { NotesEditor.InsertImage(Editor, bmp); MarkDirty(); }
            return;
        }
        // своё форматирование (из другой заметки) сохраняем, чужое (браузер, Word) — только текст:
        // иначе приезжают чужие шрифты и цвета, нечитаемые в тёмной теме
        if (data.GetDataPresent(DataFormats.XamlPackage)) e.FormatToApply = DataFormats.XamlPackage;
        else if (data.GetDataPresent(DataFormats.Xaml)) e.FormatToApply = DataFormats.Xaml;
        else if (hasText) e.FormatToApply = DataFormats.UnicodeText;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _fixing = true;
            try { NotesEditor.Sanitize(Editor.Document); }
            finally { _fixing = false; }
            MarkDirty();
        }), DispatcherPriority.Background);
    }

    void Editor_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!_loadFailed && NotesEditor.HasImage(e.Data)) { e.Effects = DragDropEffects.Copy; e.Handled = true; }
    }

    void Editor_PreviewDrop(object sender, DragEventArgs e)
    {
        if (_loadFailed || !e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var images = files.Where(f => NotesEditor.ImageExtensions.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())).ToList();
        if (images.Count == 0) return;
        e.Handled = true;
        var pos = Editor.GetPositionFromPoint(e.GetPosition(Editor), true);
        if (pos != null) Editor.CaretPosition = pos;
        foreach (var f in images) InsertImageFile(f);
        Activate();
        Editor.Focus();
    }

    // ───────────── заголовок ─────────────

    void UpdateTitleHint() => TitleHint.Visibility = string.IsNullOrEmpty(TitleBox.Text) ? Visibility.Visible : Visibility.Collapsed;

    void TitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateTitleHint();
        if (_loading) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    void TitleBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => _vm.FlushTitle();

    void TitleBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Down)
        {
            e.Handled = true;
            _vm.FlushTitle();
            Editor.Focus();
            Editor.CaretPosition = Editor.Document.ContentStart;
        }
    }
}


public partial class NotesWindow
{
    // ───────────── перетаскивание заметок ─────────────

    const string DragFormat = "ShotDesk.Note";
    Point _dragStart;
    NoteRowVM? _dragRow;
    FrameworkElement? _dragEl;
    DateTime _noClickUntil;
    DropLineAdorner? _dropLine;
    readonly DispatcherTimer _expandTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    NoteFolderVM? _expandFolder;
    Border? _hotHead;

    void Row_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragRow = (sender as FrameworkElement)?.DataContext as NoteRowVM;
        _dragEl = sender as FrameworkElement;
        _dragStart = e.GetPosition(this);
    }

    void Row_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragRow == null || _dragEl == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var row = _dragRow; var el = _dragEl;
        _dragRow = null; _dragEl = null;
        Mouse.Capture(null);   // кнопка держит мышь с момента нажатия — отпускаем, иначе перетаскивание не начнётся

        // строка-«призрак»: остаётся на месте полупрозрачной, пока её несут
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0.4, Ms(120)));
        try { DragDrop.DoDragDrop(el, new DataObject(DragFormat, row.Id), DragDropEffects.Move); }
        catch (Exception ex) { AppLog.Write("Заметки: перетаскивание прервано: " + ex.Message); }
        finally
        {
            ClearDropFeedback();
            _noClickUntil = DateTime.Now.AddMilliseconds(300);
            if (el.IsLoaded) el.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(160)));
        }
    }

    static string? DraggedId(DragEventArgs e) => e.Data.GetDataPresent(DragFormat) ? e.Data.GetData(DragFormat) as string : null;

    void Row_DragOver(object sender, DragEventArgs e)
    {
        if (DraggedId(e) is not { } id || sender is not FrameworkElement { DataContext: NoteRowVM target } fe) return;
        e.Handled = true;
        if (target.Id == id) { e.Effects = DragDropEffects.None; ClearDropFeedback(); return; }
        e.Effects = DragDropEffects.Move;
        bool after = e.GetPosition(fe).Y > fe.ActualHeight / 2;
        ShowDropLine(fe, after);
        UnhotHead();
    }

    void Row_DragLeave(object sender, DragEventArgs e)
    {
        if (_dropLine != null && ReferenceEquals(_dropLine.AdornedElement, sender)) ClearDropFeedback();
    }

    void Row_Drop(object sender, DragEventArgs e)
    {
        if (DraggedId(e) is not { } id || sender is not FrameworkElement { DataContext: NoteRowVM target } fe) return;
        e.Handled = true;
        bool after = e.GetPosition(fe).Y > fe.ActualHeight / 2;
        ClearDropFeedback();
        _vm.DropOnRow(id, target.Id, after);
    }

    void FolderHead_DragOver(object sender, DragEventArgs e)
    {
        if (DraggedId(e) == null || sender is not Border { DataContext: NoteFolderVM f } head) return;
        e.Handled = true;
        e.Effects = DragDropEffects.Move;
        RemoveDropLine();
        if (_hotHead != head)
        {
            UnhotHead();
            _hotHead = head;
            head.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
            _expandFolder = f;
            _expandTimer.Stop();
            if (f.Collapsed) _expandTimer.Start();
        }
    }

    void FolderHead_DragLeave(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(sender, _hotHead)) UnhotHead();
    }

    void FolderHead_Drop(object sender, DragEventArgs e)
    {
        if (DraggedId(e) is not { } id || sender is not FrameworkElement { DataContext: NoteFolderVM f }) return;
        e.Handled = true;
        ClearDropFeedback();
        _vm.DropOnFolder(id, f.Id);
    }

    void ListEnd_DragOver(object sender, DragEventArgs e)
    {
        if (DraggedId(e) == null) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        ClearDropFeedback();
    }

    void ListEnd_Drop(object sender, DragEventArgs e)
    {
        if (DraggedId(e) is not { } id) return;
        e.Handled = true;
        ClearDropFeedback();
        _vm.DropAtEnd(id);
    }

    /// <summary>Заметку несут к краю списка — список сам прокручивается.</summary>
    void ListScroll_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (DraggedId(e) == null) return;
        var y = e.GetPosition(ListScroll).Y;
        const double zone = 40;
        if (y < zone) ListScroll.ScrollToVerticalOffset(ListScroll.VerticalOffset - (zone - y) / 3);
        else if (y > ListScroll.ActualHeight - zone) ListScroll.ScrollToVerticalOffset(ListScroll.VerticalOffset + (y - (ListScroll.ActualHeight - zone)) / 3);
    }

    void ShowDropLine(FrameworkElement el, bool after)
    {
        if (_dropLine != null && ReferenceEquals(_dropLine.AdornedElement, el) && _dropLine.After == after) return;
        RemoveDropLine();
        if (AdornerLayer.GetAdornerLayer(el) is not { } layer) return;
        var brush = TryFindResource("AccentBrush") as Brush ?? Brushes.SeaGreen;
        _dropLine = new DropLineAdorner(el, after, brush);
        layer.Add(_dropLine);
        if (Motion.Enabled) _dropLine.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(110)));
    }

    void RemoveDropLine()
    {
        if (_dropLine == null) return;
        AdornerLayer.GetAdornerLayer(_dropLine.AdornedElement)?.Remove(_dropLine);
        _dropLine = null;
    }

    void UnhotHead()
    {
        _expandTimer.Stop();
        _expandFolder = null;
        _hotHead?.ClearValue(Border.BackgroundProperty);
        _hotHead = null;
    }

    void ClearDropFeedback()
    {
        RemoveDropLine();
        UnhotHead();
    }

    // ───────────── копирование с картинками ─────────────

    void OnCopying(object sender, DataObjectCopyingEventArgs e)
    {
        if (e.IsDragDrop) return;
        DiscordClipboard.Cancel();   // обычное копирование заменяет цепочку «для Discord»
        try { NotesEditor.AugmentCopy(Editor, e.DataObject); }
        catch (Exception ex) { AppLog.Write("Заметки: копирование картинок не удалось: " + ex.Message); }
    }


    // ───────────── копирование для Discord ─────────────

    void ShowTextMenu()
    {
        var menu = NewMenu(Editor);
        menu.Placement = PlacementMode.MousePoint;
        bool sel = !Editor.Selection.IsEmpty;
        var discord = Item(sel ? "Копировать для Discord   Ctrl+Shift+C" : "Копировать заметку для Discord", () => CopyForDiscord());
        discord.ToolTip = "Сначала вставится текст, затем картинки по одной. Для этого ShotDesk до 5 минут следит за Ctrl+V.";
        menu.Items.Add(discord);
        if (sel) menu.Items.Add(Item("Копировать   Ctrl+C", () => ApplicationCommands.Copy.Execute(null, Editor)));
        if (sel && !_loadFailed) menu.Items.Add(Item("Вырезать   Ctrl+X", () => ApplicationCommands.Cut.Execute(null, Editor)));
        if (!_loadFailed) menu.Items.Add(Item("Вставить   Ctrl+V", () => ApplicationCommands.Paste.Execute(null, Editor)));
        menu.Items.Add(Item("Выделить всё   Ctrl+A", () => Editor.SelectAll()));
        menu.IsOpen = true;
    }

    /// <summary>Выделенное (или всю заметку) — в буфер для Discord: сначала текст, затем по очереди картинки.</summary>
    void CopyForDiscord(bool wholeNote = false)
    {
        var doc = Editor.Document;
        bool all = wholeNote || Editor.Selection.IsEmpty;
        var start = all ? doc.ContentStart : Editor.Selection.Start;
        var end = all ? doc.ContentEnd : Editor.Selection.End;
        CopyDocForDiscord(doc, start, end);
    }

    void CopyNoteForDiscord(string id)
    {
        var n = _vm.Store.Get(id);
        if (n == null) return;
        if (_vm.Current?.Id == id) { CopyForDiscord(wholeNote: true); return; }
        var doc = NotesEditor.NewDocument();
        try { NotesEditor.Load(doc, _vm.Store.ReadContent(id)); }
        catch (Exception ex) { ShowInfo("Не удалось прочитать заметку: " + ex.Message); return; }
        CopyDocForDiscord(doc, doc.ContentStart, doc.ContentEnd);
    }

    /// <summary>Только текст заметки (без её названия) и картинки.</summary>
    void CopyDocForDiscord(FlowDocument doc, TextPointer start, TextPointer end)
    {
        try
        {
            var text = NotesEditor.ToDiscord(doc, start, end);
            var images = NotesEditor.Bitmaps(NotesEditor.ImagesIn(doc, start, end));
            int steps = DiscordClipboard.Start(text, images, ShowInfo);
            bool hasText = !string.IsNullOrWhiteSpace(text);
            string msg = steps == 0 ? "Нечего копировать: здесь нет ни текста, ни картинок."
                : images.Count == 0 ? "Скопировано для Discord: вставьте Ctrl+V."
                : !hasText ? (images.Count == 1 ? "Картинка в буфере: вставьте Ctrl+V." : $"В буфере первая из {images.Count} картинок: вставляйте Ctrl+V по одной, следующая подставится сама.")
                : images.Count == 1 ? "Скопировано для Discord: Ctrl+V — текст, затем ещё раз Ctrl+V — картинка."
                : $"Скопировано для Discord: Ctrl+V — текст, затем Ctrl+V ещё {images.Count} раза — картинки по одной.";
            if (text.Length > 2000) msg += " Текст длиннее 2000 знаков — Discord может не принять его одним сообщением.";
            ShowInfo(msg);
        }
        catch (Exception ex)
        {
            AppLog.Write("Копирование для Discord: " + ex);
            ShowInfo("Не удалось скопировать: " + ex.Message);
        }
    }

    readonly DispatcherTimer _infoTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    bool _infoHooked;

    /// <summary>Короткое сообщение внизу окна; само гаснет через 6 секунд.</summary>
    void ShowInfo(string text)
    {
        if (!_infoHooked)
        {
            _infoHooked = true;
            _infoTimer.Tick += (_, _) =>
            {
                _infoTimer.Stop();
                if (!Motion.Enabled) { InfoToast.Visibility = Visibility.Collapsed; return; }
                var fade = new DoubleAnimation(1, 0, Ms(180));
                fade.Completed += (_, _) => { if (!_infoTimer.IsEnabled) { InfoToast.Visibility = Visibility.Collapsed; InfoToast.BeginAnimation(OpacityProperty, null); InfoToast.Opacity = 1; } };
                InfoToast.BeginAnimation(OpacityProperty, fade);
            };
        }
        InfoText.Text = text;
        _infoTimer.Stop();
        _infoTimer.Start();
        InfoToast.BeginAnimation(OpacityProperty, null);
        InfoToast.Opacity = 1;
        bool was = InfoToast.Visibility == Visibility.Visible;
        InfoToast.Visibility = Visibility.Visible;
        if (!was) Motion.FadeInNow(InfoToast, dy: 14, ms: 220);
        // одновременно с «Отменить» — поднимаем сообщение над ним
        InfoToast.Margin = UndoToast.Visibility == Visibility.Visible ? new Thickness(14, 0, 14, 64) : new Thickness(14, 0, 14, 16);
    }

    /// <summary>Правый щелчок по картинке: копировать, сохранить, удалить.</summary>
    void Editor_PreviewRightUp(object sender, MouseButtonEventArgs e)
    {
        if (NotesEditor.ImageAt(Editor, e.GetPosition(Editor)) is not { } img)
        {
            e.Handled = true;
            ShowTextMenu();
            return;
        }
        e.Handled = true;
        var menu = NewMenu(img);
        menu.Placement = PlacementMode.MousePoint;
        menu.Items.Add(Item("Копировать картинку", () =>
        {
            try { NotesEditor.CopyImage(img); }
            catch (Exception ex) { Dialogs.Info("Не удалось скопировать", ex.Message); }
        }));
        menu.Items.Add(Item("Сохранить картинку как…", () => SaveImage(img)));
        if (!_loadFailed)
            menu.Items.Add(Item("Удалить картинку", () => { if (NotesEditor.RemoveImage(img)) MarkDirty(); }, danger: true));
        menu.IsOpen = true;
    }

    void SaveImage(Image img)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Сохранить картинку",
            FileName = (string.IsNullOrWhiteSpace(_vm.EditorTitle) ? "Картинка" : string.Concat(_vm.EditorTitle.Split(System.IO.Path.GetInvalidFileNameChars()))) + ".png",
            Filter = "PNG (*.png)|*.png",
        };
        if (dlg.ShowDialog(this) != true) return;
        try { System.IO.File.WriteAllBytes(dlg.FileName, NotesEditor.Png(img)); }
        catch (Exception ex) { Dialogs.Info("Не удалось сохранить", ex.Message); }
    }
}

/// <summary>Линия «сюда встанет заметка» над или под строкой: кружок слева и полоска цвета акцента.</summary>
sealed class DropLineAdorner : Adorner
{
    readonly Brush _brush;
    public bool After { get; }

    public DropLineAdorner(UIElement el, bool after, Brush brush) : base(el)
    {
        After = after;
        _brush = brush;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = AdornedElement.RenderSize;
        double y = After ? size.Height + 1 : -1;
        var pen = new Pen(_brush, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawEllipse(Brushes.Transparent, pen, new Point(9, y), 3, 3);
        dc.DrawLine(pen, new Point(12, y), new Point(Math.Max(12, size.Width - 8), y));
    }
}

/// <summary>Раскрытие и сворачивание блока по высоте (содержимое папки).</summary>
public static class Reveal
{
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.RegisterAttached(
        "IsOpen", typeof(bool), typeof(Reveal), new PropertyMetadata(true, OnChanged));

    public static bool GetIsOpen(DependencyObject d) => (bool)d.GetValue(IsOpenProperty);
    public static void SetIsOpen(DependencyObject d, bool v) => d.SetValue(IsOpenProperty, v);

    static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;
        bool open = (bool)e.NewValue;
        el.BeginAnimation(FrameworkElement.HeightProperty, null);
        el.BeginAnimation(UIElement.OpacityProperty, null);
        if (!el.IsLoaded || !Motion.Enabled)
        {
            el.Height = double.NaN;
            el.Opacity = 1;
            el.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        var d1 = TimeSpan.FromMilliseconds(Math.Max(1, 210 * Motion.Factor));
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        if (open)
        {
            el.Visibility = Visibility.Visible;
            el.Height = double.NaN;
            double width = (VisualTreeHelper.GetParent(el) as FrameworkElement)?.ActualWidth ?? 300;
            el.Measure(new Size(width, double.PositiveInfinity));
            double target = el.DesiredSize.Height;
            var a = new DoubleAnimation(0, target, d1) { EasingFunction = ease };
            a.Completed += (_, _) =>
            {
                if (!GetIsOpen(el)) return;
                el.BeginAnimation(FrameworkElement.HeightProperty, null);
                el.Height = double.NaN;   // дальше высота снова по содержимому
            };
            el.BeginAnimation(FrameworkElement.HeightProperty, a);
            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d1) { EasingFunction = ease });
        }
        else
        {
            var a = new DoubleAnimation(el.ActualHeight, 0, d1) { EasingFunction = ease };
            a.Completed += (_, _) =>
            {
                if (GetIsOpen(el)) return;
                el.Visibility = Visibility.Collapsed;
                el.BeginAnimation(FrameworkElement.HeightProperty, null);
                el.BeginAnimation(UIElement.OpacityProperty, null);
                el.Height = double.NaN;
                el.Opacity = 1;
            };
            el.BeginAnimation(FrameworkElement.HeightProperty, a);
            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(d1.TotalMilliseconds * 0.7)));
        }
    }
}

/// <summary>true → скрыто, false → видно.</summary>
public sealed class InverseBoolToVisibility : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
