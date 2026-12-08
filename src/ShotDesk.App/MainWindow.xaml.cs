using System.Windows;
using System.Windows.Input;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        WindowFit.ToWorkArea(this);
        _modePill = new SlidePill(TrModeList, TrSegHost, TrPill, TrPillText);
        // окно фильтра выравнивается по правому краю кнопки и уходит влево, а не за край экрана; если и так не помещается, встаёт по левому
        // узкое окно: версия прячется, кнопки списка уходят на вторую строку, чтобы ничего не обрезалось
        SizeChanged += (_, _) => FitNarrow();
        ThumbArea.SizeChanged += (_, _) => FitNarrow();
        FilterPopup.CustomPopupPlacementCallback = (size, target, _) => CenterUnder(FilterPopup, size, target);
        MorePopup.CustomPopupPlacementCallback = (size, target, _) => CenterUnder(MorePopup, size, target);
        // «Ещё»: меню держится открытым (StaysOpen=True), закрываем сами: клик мимо, потеря фокуса окном.
        // Повторный клик по самой кнопке закрывает меню штатным переключением (при StaysOpen=False он закрывал и тут же открывал снова).
        PreviewMouseDown += (_, e) => { if (MorePopup.IsOpen && !InMoreMenu(e.OriginalSource as DependencyObject)) MoreToggle.IsChecked = false; };
        Deactivated += (_, _) => { if (MorePopup.IsOpen) MoreToggle.IsChecked = false; };
        FilterPopup.Opened += (_, _) => Motion.FadeInNow(FilterCard, dy: -6, ms: 170);
        // Покадровый обработчик подключается только пока список двигается: если держать его всегда, WPF перерисовывает окно
        // 60 раз в секунду даже в покое и зря грузит процессор и видеокарту.
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) { StopFrames(); ImageFileConverter.ReleaseMemory(); }
            else if (DataContext is MainViewModel shown) PrefetchThumbs(shown);
        };
        // панель, придержанная на время щелчка по кадру, открывается после отпускания кнопки (когда список уже отпустил мышь)
        AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) =>
        {
            if (_holdSide) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(ReleaseSidePanel));
        }), true);
        Deactivated += (_, _) => ReleaseSidePanel();
        // Рамку выделения ведёт область списка, а не сам ListBox: у ListBox при захвате мыши включается своя автопрокрутка,
        // которая при выходе курсора за край перескакивала к первому или последнему кадру.
        ThumbArea.PreviewMouseMove += (s, e) => { if (ThumbArea.IsMouseCaptured) Thumbs_MouseMove(s, e); };
        ThumbArea.PreviewMouseLeftButtonUp += (s, e) => { if (ThumbArea.IsMouseCaptured) Thumbs_Click(s, e); };
        ThumbArea.LostMouseCapture += Thumbs_LostCapture;
        // колесо во время рамки: мышь держит область списка, поэтому колесо приходит к ней, а не к списку
        ThumbArea.PreviewMouseWheel += (s, e) => { if (ThumbArea.IsMouseCaptured) Thumbs_Wheel(s, e); };
        // список сам прокручивается к выбранному кадру только при работе клавишами; во всех остальных случаях (рамка выделения, щелчки) он стоит на месте
        ThumbList.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
                ThumbGridPanel.AllowAutoScrollUntil = Environment.TickCount64 + 400;
        };
        ThumbList.AddHandler(System.Windows.Controls.ScrollViewer.ScrollChangedEvent,
            new System.Windows.Controls.ScrollChangedEventHandler((_, _) =>
            {
                _lastScrollTick = Environment.TickCount64; StartFrames();
                if (_marquee && _marqueeMoved && !_inMarqueeUpdate) UpdateMarquee(_marqueePoint);   // список прокрутили колесом под рамкой: она тянется за ним
            }));
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.PropertyChanged -= OnVmChanged;
            if (e.NewValue is MainViewModel nv) { nv.PropertyChanged += OnVmChanged; ApplySidePanel(nv.IsSidePanelVisible, false); }
        };
    }

    // ── страницы поверх окна: появление и исчезновение ──
    bool _pageShown, _pageDocked;
    bool _dialogOpen;
    Action? _dialogCancel;
    int _dialogToken;
    List<InputBinding>? _savedBindings;

    readonly SlidePill _modePill;
    TransferVM? _trWatch;
    bool _thumbFadePending;
    bool _sideShown = true;
    // панели закреплены: ширину мышью не изменить; в новом стиле панель уже (как в концепте), чтобы рядом помещалось на колонку кадров больше
    double SideWidth => TryFindResource("SidePanelWidth") is double w ? w : 372;

    /// <summary>Правая панель: пока кадр не выбран (или её спрятали стрелкой), её нет и миниатюрам достаётся вся ширина; при выборе она выезжает.</summary>
    void ApplySidePanel(bool visible, bool animate)
    {
        if (visible == _sideShown) return;
        _sideShown = visible;
        if (visible)
        {
            ThumbArea.Margin = new Thickness(0, 14, 0, 10);
            SideCol.Width = new GridLength(SideWidth);
            SplitCol.Width = new GridLength(12);
            SideCard.Visibility = Visibility.Visible;
            if (animate) Motion.FadeInNow(SideCard, dy: 0, ms: 230, dx: 32);
        }
        else
        {
            SideCard.Visibility = Visibility.Collapsed;
            ThumbArea.Margin = new Thickness(0, 14, 24, 10);       // без панели справа список не прижимается к краю окна
            SideCol.Width = new GridLength(0);
            SplitCol.Width = new GridLength(0);
        }
    }

    /// <summary>Загрузка папки: видоискатель «наводится на фокус» (рамка сжимается, по ней идёт линия развёртки, в центре мигает точка).</summary>
    void ApplyLoader(bool on)
    {
        ViewfinderScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, null);
        ViewfinderScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
        ScanShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        FocusDot.BeginAnimation(OpacityProperty, null);
        if (!on || !Motion.Enabled) return;
        double k = Motion.Factor;
        System.Windows.Media.Animation.DoubleAnimation Loop(double from, double to, double ms, bool sine) => new(from, to, TimeSpan.FromMilliseconds(ms * k))
        {
            AutoReverse = true,
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            EasingFunction = sine ? new System.Windows.Media.Animation.SineEase() : new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
        };
        ViewfinderScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, Loop(1.26, 1.0, 850, false));
        ViewfinderScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, Loop(1.26, 1.0, 850, false));
        ScanShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, Loop(0, 124 - 12 - 44, 600, true));   // по высоте рамки
        FocusDot.BeginAnimation(OpacityProperty, Loop(0.2, 1.0, 420, true));
    }

    // ── выделение нескольких кадров, перетаскивание наружу ──
    System.Windows.Point _dragStart;
    bool _pressedOnItem, _dragging;
    System.Windows.Controls.ListBoxItem? _deferSingle;

    static System.Windows.Controls.ListBoxItem? ItemOf(object? source)
    {
        var d = source as DependencyObject;
        while (d != null && d is not System.Windows.Controls.ListBoxItem)
            d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as System.Windows.Controls.ListBoxItem;
    }

    // Щелчок по кадру при закрытой панели: пока кнопка нажата, панель не выезжает. Иначе сетка перестраивается под курсором,
    // и список выделяет (как при протягивании) соседний кадр, оказавшийся на этом месте.
    bool _holdSide;
    object? _heldItem, _openedByClick;

    void ReleaseSidePanel()
    {
        if (!_holdSide) return;
        _holdSide = false;
        if (DataContext is not MainViewModel vm) return;
        vm.FreezeSidePanel(false, keepState: false);
        if (vm.IsSidePanelVisible) _openedByClick = _heldItem;
        _heldItem = null;
    }

    long _lastSelSync;
    void SyncSelection(bool force)
    {
        long now = Environment.TickCount64;
        if (!force && now - _lastSelSync < 90) return;
        _lastSelSync = now;
        (DataContext as MainViewModel)?.SetSelectedFiles(ThumbList.SelectedItems.OfType<ThumbVM>().ToList());
    }

    /// <summary>Карточка кадра под курсором: меню висит на ней, а обработчики — на самом списке (шаблон плитки живёт в теме).</summary>
    static System.Windows.Controls.ListBoxItem? ThumbItemAt(object? source)
    {
        for (var d = source as DependencyObject; d != null; d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.ListBoxItem item) return item;
        return null;
    }

    void Thumb_MenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        if (ThumbItemAt(e.OriginalSource) is not { } fe) return;   // не карточка (пустое место, полоса прокрутки): не трогаем
        PrepareThumbMenu(fe);
    }

    /// <summary>Shift+F10 и клавиша меню: открываем меню кадра сами. Подставленное в ContextMenuOpening WPF открывает
    /// только со второго-третьего нажатия, поэтому с клавиатуры меню вешается и открывается здесь же, у края карточки.</summary>
    void Thumbs_KeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool menuKey = key == Key.Apps || (key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift);
        if (!menuKey || ThumbMenuTarget() is not { } item) return;
        var menu = PrepareThumbMenu(item);
        menu.PlacementTarget = item;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
        menu.HorizontalOffset = 16;
        menu.VerticalOffset = 16;
        // после закрытия меню снова открывается у курсора мыши
        RoutedEventHandler? back = null;
        back = (_, _) =>
        {
            menu.Closed -= back;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.HorizontalOffset = 0;
            menu.VerticalOffset = 0;
        };
        menu.Closed += back;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>Карточка для меню с клавиатуры: та, что в фокусе, а если фокус на самом списке (группу выделили рамкой
    /// или щелчками с Ctrl) — карточка выделенного кадра; уехавшую за край прокручиваем в вид.</summary>
    System.Windows.Controls.ListBoxItem? ThumbMenuTarget()
    {
        if (ThumbItemAt(Keyboard.FocusedElement) is { } focused && focused.IsSelected) return focused;
        var thumb = ThumbList.SelectedItem ?? ThumbList.SelectedItems.OfType<object>().LastOrDefault();
        if (thumb == null) return ThumbItemAt(Keyboard.FocusedElement);
        if (ThumbList.ItemContainerGenerator.ContainerFromItem(thumb) is System.Windows.Controls.ListBoxItem item) return item;
        ThumbList.ScrollIntoView(thumb);
        ThumbList.UpdateLayout();
        return ThumbList.ItemContainerGenerator.ContainerFromItem(thumb) as System.Windows.Controls.ListBoxItem;
    }

    /// <summary>Вешает меню на карточку (если ещё нет) и прячет пункты для одного файла, когда щёлкнули по выделенной группе.</summary>
    System.Windows.Controls.ContextMenu PrepareThumbMenu(System.Windows.Controls.ListBoxItem fe)
    {
        if (fe.ContextMenu == null) fe.ContextMenu = (System.Windows.Controls.ContextMenu)FindResource("ThumbMenu");
        // для группы кадров остаются «Копировать картинку» и «Выложить в облако»: путь и проводник относятся к одному файлу
        if (fe is { ContextMenu: { } menu, DataContext: ThumbVM thumb } && DataContext is MainViewModel vm)
        {
            bool group = vm.SelectedFiles.Count > 1 && vm.SelectedFiles.Contains(thumb);
            foreach (var item in menu.Items.OfType<System.Windows.Controls.MenuItem>().Where(m => m.Tag as string == "single"))
                item.Visibility = group ? Visibility.Collapsed : Visibility.Visible;
        }
        return fe.ContextMenu;
    }

    void Thumbs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (_marquee && _marqueeMoved) return;                 // пока тянем рамку, модель обновляется пачкой (SyncSelection), а не на каждый кадр
        var list = ThumbList.SelectedItems.OfType<ThumbVM>().ToList();
        vm.SetSelectedFiles(list);
        if (list.Count > 1 && !vm.IsSidePanelFrozen) vm.ShowSelectionStatus(list.Count);
    }

    // ── рамка выделения: зажали левую кнопку на пустом месте и тянем, как в проводнике ──
    bool _marquee, _marqueeMoved, _marqueeCtrl, _pendingMarquee, _pressShift;
    System.Windows.Controls.ListBoxItem? _deferClick;
    double _marqueeStartY;
    List<ThumbVM> _marqueeBase = new();
    System.Windows.Controls.ScrollViewer? _thumbScroll;

    static bool InsideScrollBar(object? source)
    {
        var d = source as DependencyObject;
        while (d != null)
        {
            if (d is System.Windows.Controls.Primitives.ScrollBar) return true;
            d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    System.Windows.Controls.ScrollViewer? ThumbScroll()
    {
        if (_thumbScroll != null) return _thumbScroll;
        static System.Windows.Controls.ScrollViewer? Find(DependencyObject o)
        {
            for (int i = 0, n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i < n; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(o, i);
                if (c is System.Windows.Controls.ScrollViewer sv) return sv;
                if (Find(c) is { } r) return r;
            }
            return null;
        }
        return _thumbScroll = Find(ThumbList);
    }

    // --- плавная прокрутка колесом и счётчик FPS списка (Ctrl+Shift+F12 показывает и прячет счётчик) ---
    double _wheelTarget, _wheelCur; bool _wheelActive;
    long _lastScrollTick, _fpsStart; int _fpsFrames, _fpsWorst;
    TimeSpan _lastFrameTime;                      // время прошлого кадра по часам отрисовки WPF

    void PrefetchThumbs(MainViewModel vm) =>
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsVisible) return;                                         // в трее заготавливать незачем
            var paths = vm.Files.Select(t => t.Path).Take(1500).ToList();  // первые 240 держим в памяти, остальные готовим на диске
            if (paths.Count > 0) ImageFileConverter.Prefetch(paths, 480);
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    bool _framesOn;
    void StartFrames()
    {
        if (_framesOn) return;
        _framesOn = true; _lastFrameTime = TimeSpan.Zero;
        System.Windows.Media.CompositionTarget.Rendering += OnRenderingFrame;
    }
    void StopFrames()
    {
        if (!_framesOn) return;
        _framesOn = false; _wheelActive = false;
        System.Windows.Media.CompositionTarget.Rendering -= OnRenderingFrame;
    }

    void Thumbs_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (((Keyboard.Modifiers & ModifierKeys.Control) != 0 && !ThumbArea.IsMouseCaptured) || ThumbScroll() is not { } sv) return;
        e.Handled = true;
        if (!_wheelActive) { _wheelCur = sv.VerticalOffset; _wheelTarget = _wheelCur; }
        _wheelTarget = Math.Clamp(_wheelTarget - e.Delta * 1.1, 0, sv.ScrollableHeight);
        _wheelActive = true;
        StartFrames();
    }

    void OnRenderingFrame(object? sender, EventArgs e)
    {
        // Шаг прокрутки считается по времени кадра. Environment.TickCount64 здесь не годится: он меняется раз в ~16 мс,
        // и на мониторе с частотой выше 60 Гц список то стоял, то прыгал на двойной шаг.
        var time = ((System.Windows.Media.RenderingEventArgs)e).RenderingTime;
        if (time == _lastFrameTime) return;                              // на один кадр событие может прийти дважды
        double gap = _lastFrameTime == TimeSpan.Zero ? 0 : (time - _lastFrameTime).TotalMilliseconds;
        _lastFrameTime = time;
        double dt = gap > 0 ? Math.Min(0.05, gap / 1000.0) : 1.0 / 120;
        long now = Environment.TickCount64;
        if (_wheelActive && ThumbScroll() is { } sv)
        {
            _wheelCur += (_wheelTarget - _wheelCur) * (1 - Math.Exp(-dt * 13));
            if (Math.Abs(_wheelTarget - _wheelCur) < 0.4) { _wheelCur = _wheelTarget; _wheelActive = false; }
            sv.ScrollToVerticalOffset(_wheelCur);
        }
        // считаем кадры только пока список реально двигается
        if (now - _lastScrollTick < 150)
        {
            if (_fpsFrames == 0) { _fpsStart = now; _fpsWorst = 0; }
            _fpsFrames++; _fpsWorst = (int)Math.Max(_fpsWorst, Math.Round(gap));
            if (now - _fpsStart >= 400)
            {
                double fps = _fpsFrames * 1000.0 / Math.Max(1, now - _fpsStart);
                FpsText.Text = $"прокрутка: {fps:0} FPS · пауза до {_fpsWorst} мс · карточек {ThumbList.Items.Count}";
                _fpsFrames = 0;
            }
        }
        else
        {
            _fpsFrames = 0;
            if (!_wheelActive) StopFrames();                    // список встал: покадровый обработчик больше не нужен
        }
    }

    System.Windows.Point _marqueePoint;
    List<(ThumbVM, Rect)> _marqueeRects = new();
    readonly System.Diagnostics.Stopwatch _scrollClock = new();

    static ThumbGridPanel? FindThumbPanel(DependencyObject o)
    {
        for (int i = 0, n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i < n; i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(o, i);
            if (c is ThumbGridPanel p) return p;
            if (FindThumbPanel(c) is { } r) return r;
        }
        return null;
    }

    void CacheMarqueeRects()
    {
        // карточки создаются только для видимых строк, поэтому места считаем по сетке панели, а не по готовым карточкам
        _marqueeRects = new();
        var panel = FindThumbPanel(ThumbList);
        if (panel == null) return;
        var origin = panel.TransformToAncestor(ThumbList).Transform(new System.Windows.Point(0, 0));
        int i = 0;
        foreach (var it in ThumbList.Items.OfType<ThumbVM>())
        {
            var b = panel.ItemRect(i++);
            b.Inflate(-4, -4);                                // поля карточки
            b.Offset(origin.X, origin.Y + (ThumbScroll()?.VerticalOffset ?? 0));   // панель сдвинута прокруткой, возвращаем сдвиг
            _marqueeRects.Add((it, b));
        }
    }
    System.Windows.Threading.DispatcherTimer? _scrollTimer;

    /// <summary>Прокрутка у кромки идёт по таймеру, скорость зависит от глубины захода за край и от реального времени между тиками (60–800 px/с).</summary>
    void ScrollTimerTick(object? s, EventArgs e) => MarqueeScrollTick();

    void MarqueeScrollTick()
    {
        double dt = Math.Min(0.05, _scrollClock.Elapsed.TotalSeconds); _scrollClock.Restart();
        var sv = ThumbScroll();
        if (!_marquee || !_marqueeMoved || sv == null) return;
        const double zone = 16;
        double y = _marqueePoint.Y, h = ThumbList.ActualHeight, speed = 0;
        if (y < zone) speed = -(60 + Math.Min(1, (zone - y) / (zone * 3)) * 740);
        else if (y > h - zone) speed = 60 + Math.Min(1, (y - (h - zone)) / (zone * 3)) * 740;
        if (speed == 0) return;
        double before = sv.VerticalOffset;
        sv.ScrollToVerticalOffset(Math.Max(0, before + speed * dt));
        if (sv.VerticalOffset != before) UpdateMarquee(_marqueePoint);
    }

    bool _inMarqueeUpdate;
    void UpdateMarquee(System.Windows.Point p)
    {
        if (_inMarqueeUpdate) return;
        _inMarqueeUpdate = true;
        try { UpdateMarqueeCore(p); } finally { _inMarqueeUpdate = false; }
    }

    void UpdateMarqueeCore(System.Windows.Point p)
    {
        var sv = ThumbScroll();
        double off = sv?.VerticalOffset ?? 0;
        if (!_marqueeMoved)
        {
            if (Math.Abs(p.X - _dragStart.X) < 4 && Math.Abs(p.Y + off - _marqueeStartY) < 4) return;
            _marqueeMoved = true;
            (DataContext as MainViewModel)?.FreezeSidePanel(true);      // пока тянем рамку, панель справа не появляется и не прячется
        }
        _marqueePoint = p;
        var rect = new Rect(new System.Windows.Point(_dragStart.X, _marqueeStartY), new System.Windows.Point(p.X, p.Y + off));   // в координатах содержимого
        var shown = new Rect(rect.X, rect.Y - off, rect.Width, rect.Height);
        shown.Intersect(new Rect(0, 0, ThumbList.ActualWidth, ThumbList.ActualHeight));
        if (!shown.IsEmpty)
        {
            System.Windows.Controls.Canvas.SetLeft(MarqueeBox, shown.X); System.Windows.Controls.Canvas.SetTop(MarqueeBox, shown.Y);
            MarqueeBox.Width = shown.Width; MarqueeBox.Height = shown.Height;
            MarqueeBox.Visibility = Visibility.Visible;
        }

        var want = new HashSet<ThumbVM>(_marqueeBase);
        foreach (var (it, b) in _marqueeRects)                         // координаты кадров снимаются один раз в начале: при прокрутке их заново не считаем
            if (rect.IntersectsWith(b)) want.Add(it);
        // меняем только разницу: выбор не мигает, а панель справа не прячется на ходу
        foreach (var gone in ThumbList.SelectedItems.OfType<ThumbVM>().Where(t => !want.Contains(t)).ToList()) ThumbList.SelectedItems.Remove(gone);
        foreach (var add in want) if (!ThumbList.SelectedItems.Contains(add)) ThumbList.SelectedItems.Add(add);
        SyncSelection(false);
    }

    void EndMarquee(bool clickOnly)
    {
        if (!_marquee) return;
        _marquee = false;
        _scrollTimer?.Stop();
        ThumbGridPanel.SuppressAutoScroll = false;
        MarqueeBox.Visibility = Visibility.Collapsed;
        SyncSelection(true);
        if (ThumbArea.IsMouseCaptured) ThumbArea.ReleaseMouseCapture();
        var vm = DataContext as MainViewModel;
        if (_marqueeMoved)
        {
            vm?.FreezeSidePanel(false);
            if (vm != null && vm.SelectedFiles.Count > 1)
                vm.ShowSelectionStatus(vm.SelectedFiles.Count);
        }
        // щелчок по пустому месту (в том числе между кадрами) снимает выделение
        else if (clickOnly && !_marqueeCtrl) ThumbList.SelectedItems.Clear();
    }

    void BeginMarquee(bool ctrl)
    {
        _marquee = true; _marqueeMoved = false; _pendingMarquee = false; _deferClick = null; _wheelActive = false;
        ThumbGridPanel.SuppressAutoScroll = true;           // пока тянем рамку, список сам к выбранному кадру не прыгает
        _scrollTimer ??= new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
        _scrollTimer.Interval = TimeSpan.FromMilliseconds(16);
        _scrollTimer.Tick -= ScrollTimerTick; _scrollTimer.Tick += ScrollTimerTick; _scrollClock.Restart(); _scrollTimer.Start();
        CacheMarqueeRects();
        _marqueeCtrl = ctrl;
        _marqueeStartY = _dragStart.Y + (ThumbScroll()?.VerticalOffset ?? 0);
        _marqueeBase = ctrl ? ThumbList.SelectedItems.OfType<ThumbVM>().ToList() : new();
        ThumbList.Focus();
        ThumbArea.CaptureMouse();
    }

    void FitNarrow()
    {
        VersionLabel.Visibility = ActualWidth < 1100 ? Visibility.Collapsed : Visibility.Visible;
        bool two = ThumbArea.ActualWidth > 0 && ThumbArea.ActualWidth < 640;
        System.Windows.Controls.Grid.SetRow(ChipsBar, two ? 1 : 0); System.Windows.Controls.Grid.SetColumn(ChipsBar, two ? 0 : 1);
        System.Windows.Controls.Grid.SetColumnSpan(ChipsBar, two ? 3 : 2);
        ChipsBar.HorizontalAlignment = HorizontalAlignment.Right;
        ChipsBar.Margin = two ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0);
    }

    /// <summary>Меню по центру под кнопкой; у края окна сдвигается внутрь, чтобы не выходить за рамки.</summary>
    System.Windows.Controls.Primitives.CustomPopupPlacement[] CenterUnder(System.Windows.Controls.Primitives.Popup popup, System.Windows.Size size, System.Windows.Size target)
    {
        double x = (target.Width - size.Width) / 2;
        try
        {
            if (popup.PlacementTarget is System.Windows.FrameworkElement el)
            {
                double left = PointFromScreen(el.PointToScreen(new System.Windows.Point(0, 0))).X;   // положение кнопки в окне
                double min = 8 - left, max = ActualWidth - 8 - size.Width - left;
                if (max < min) max = min;
                x = Math.Min(Math.Max(x, min), max);
            }
        }
        catch { }
        return new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(new System.Windows.Point(x, target.Height), System.Windows.Controls.Primitives.PopupPrimaryAxis.None) };
    }

    void Thumbs_LostCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _pendingMarquee = false; _deferClick = null;
        if (_marquee) EndMarquee(false);
    }

    void Thumbs_MouseDown(object sender, MouseButtonEventArgs e)
    {
        ReleaseSidePanel();
        _dragStart = e.GetPosition(ThumbList); _dragging = false; _deferSingle = null;
        var item = ItemOf(e.OriginalSource);
        var opened = _openedByClick; _openedByClick = null;
        // Второй щелчок двойного щелчка: панель уже открылась и кадры переехали, под курсором может быть другой.
        // Выбор не меняем, и двойной щелчок открывает тот кадр, по которому щёлкнули первым.
        if (e.ClickCount == 2 && opened != null && !InsideScrollBar(e.OriginalSource) && !ReferenceEquals(item?.DataContext, opened)
            && DataContext is MainViewModel current && ReferenceEquals(current.SelectedFile, opened))
        {
            _pressedOnItem = false; e.Handled = true;
            return;
        }
        _pressedOnItem = item != null;
        if (item == null && !InsideScrollBar(e.OriginalSource))
        {
            BeginMarquee((Keyboard.Modifiers & ModifierKeys.Control) != 0);
            e.Handled = true;
            return;
        }
        // С кадра рамка начинается только с зажатым Shift (новое выделение) или Ctrl (добавление к уже выделенным);
        // без клавиш нажатие на кадр выбирает его, а протягивание переносит файлы наружу.
        // Щелчок с Shift или Ctrl без протягивания работает как обычно: диапазон или добавление по одному.
        _pressShift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        _marqueeCtrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (item != null && (_pressShift || _marqueeCtrl))
        {
            _pendingMarquee = true; _deferClick = item;
            _marqueeStartY = _dragStart.Y + (ThumbScroll()?.VerticalOffset ?? 0);
            ThumbList.Focus(); ThumbArea.CaptureMouse();
            e.Handled = true;                              // выделение списка пока не трогаем: панель справа не должна дёргаться
            return;
        }
        // щелчок по выделенному кадру в группе: выделение не схлопываем сразу, иначе нечего было бы перетаскивать
        if (item != null && item.IsSelected && ThumbList.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            _deferSingle = item; e.Handled = true; ThumbList.Focus();
            return;
        }
        // обычный щелчок по кадру при закрытой панели (сам выбор делает список сразу после этого обработчика)
        if (item != null && Keyboard.Modifiers == ModifierKeys.None && DataContext is MainViewModel { IsSidePanelVisible: false } vm)
        {
            _holdSide = true; _heldItem = item.DataContext;
            vm.FreezeSidePanel(true);
        }
    }

    void Thumbs_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_holdSide && e.LeftButton != MouseButtonState.Pressed) ReleaseSidePanel();     // отпускание прошло мимо окна
        if (_pendingMarquee && e.LeftButton == MouseButtonState.Pressed)
        {
            var q = e.GetPosition(ThumbList);
            if (Math.Abs(q.X - _dragStart.X) >= 6 || Math.Abs(q.Y - _dragStart.Y) >= 6) BeginMarquee(_marqueeCtrl);
        }
        if (_marquee)
        {
            if (e.LeftButton != MouseButtonState.Pressed) EndMarquee(false); else UpdateMarquee(e.GetPosition(ThumbList));
            e.Handled = true;                                           // встроенное выделение списка при протягивании не вмешивается
            return;
        }
        if (_pendingMarquee) return;
        if (e.LeftButton != MouseButtonState.Pressed || _dragging || !_pressedOnItem || DataContext is not MainViewModel vm) return;
        var p = e.GetPosition(ThumbList);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var paths = vm.SelectedFiles.Select(t => t.Path).Where(System.IO.File.Exists).ToArray();
        if (paths.Length == 0) return;
        _dragging = true; _deferSingle = null;
        try
        {
            var data = new System.Windows.DataObject();
            var files = new System.Collections.Specialized.StringCollection();
            files.AddRange(paths);
            data.SetFileDropList(files);
            System.Windows.DragDrop.DoDragDrop(ThumbList, data, System.Windows.DragDropEffects.Copy);
        }
        catch (Exception ex) { ShotDesk.Core.AppLog.Write("Перетаскивание кадров: " + ex.Message); }
        finally { _dragging = false; ReleaseSidePanel(); }         // после переноса отпускание кнопки до окна не доходит
    }

    /// <summary>Отпустили кнопку: если щёлкнули по кадру из группы, выделяется только он; щелчок по уже выбранному кадру возвращает спрятанную панель.</summary>
    void Thumbs_Click(object sender, MouseButtonEventArgs e)
    {
        _pendingMarquee = false;
        if (_marquee) { EndMarquee(true); return; }
        if (_deferClick is { } clicked)
        {
            // Shift или Ctrl без протягивания: диапазон или добавление по одному, как в проводнике
            _deferClick = null;
            if (ThumbArea.IsMouseCaptured) ThumbArea.ReleaseMouseCapture();
            var data = clicked.DataContext;
            if (_pressShift)
            {
                int a = ThumbList.SelectedIndex >= 0 ? ThumbList.SelectedIndex : ThumbList.Items.IndexOf(data);
                int b = ThumbList.Items.IndexOf(data);
                if (!_marqueeCtrl) ThumbList.SelectedItems.Clear();
                for (int i = Math.Min(a, b); i <= Math.Max(a, b) && i >= 0; i++)
                    if (!ThumbList.SelectedItems.Contains(ThumbList.Items[i])) ThumbList.SelectedItems.Add(ThumbList.Items[i]);
            }
            else if (ThumbList.SelectedItems.Contains(data)) ThumbList.SelectedItems.Remove(data);
            else ThumbList.SelectedItems.Add(data);
            return;
        }
        if (_deferSingle is { } pending)
        {
            _deferSingle = null;
            if (ItemOf(e.OriginalSource) == pending) ThumbList.SelectedItem = pending.DataContext;
            return;
        }
        if (DataContext is not MainViewModel vm || vm.SelectedFile == null) return;
        if (ItemOf(e.OriginalSource) is { DataContext: ThumbVM t } && ReferenceEquals(t, vm.SelectedFile)) vm.RevealSidePanel();
    }

    /// <summary>Ctrl+C при нескольких выделенных кадрах: в буфер ложатся файлы (вставляются в проводник, чат, окно загрузки).</summary>
    void CopyFiles(MainViewModel vm)
    {
        try
        {
            var files = new System.Collections.Specialized.StringCollection();
            foreach (var t in vm.SelectedFiles) if (System.IO.File.Exists(t.Path)) files.Add(t.Path);
            var data = new System.Windows.DataObject();
            data.SetFileDropList(files);
            System.Windows.Clipboard.SetDataObject(data, true);
            vm.ShowStatus($"Скопировано файлов: {files.Count}. Вставьте их в окно загрузки или в папку.");
        }
        catch { vm.ShowStatus("Не удалось скопировать: буфер занят другим приложением."); }
    }

    void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm) return;
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.CurrentPage): ShowPage(vm, vm.CurrentPage); break;
            case nameof(MainViewModel.Transfer): OnTransferSwitched(vm); break;
            // другой скриншот: свойства и картинка справа проявляются заново
            case nameof(MainViewModel.SelectedFile): if (_sideShown && !vm.IsSidePanelFrozen) Motion.FadeInNow(vm.IsNewStyle ? InspectorHost : PreviewBody, dy: 4, ms: 140); break;
            case nameof(MainViewModel.FilesBusy):
                ApplyLoader(vm.FilesBusy);
                if (!vm.FilesBusy) PrefetchThumbs(vm);
                break;
            case nameof(MainViewModel.IsSidePanelVisible): ApplySidePanel(vm.IsSidePanelVisible, true); break;
            // другая папка: сетка миниатюр проявляется, когда список уже загружен (Refresh той же папки не мигает)
            case nameof(MainViewModel.FolderTitle): _thumbFadePending = true; break;
            case nameof(MainViewModel.CountText):
                if (_thumbFadePending && vm.CountText is { Length: > 0 } c && c != "Загрузка…")
                {
                    _thumbFadePending = false;
                    Motion.FadeInNow(ThumbList, dy: 8, ms: 190);
                }
                break;
            case nameof(MainViewModel.StatusText): Motion.FadeInNow(StatusLine, dy: 3, ms: 150); break;
        }
    }

    /// <summary>Правая панель: свойства кадра и перенос выезжают друг на друга; у переноса плашка «Куда» встаёт под выбранный пункт.</summary>
    void OnTransferSwitched(MainViewModel vm)
    {
        bool wasOpen = _trWatch != null;
        if (_trWatch != null) { _trWatch.PropertyChanged -= OnTransferVmChanged; _trWatch = null; }
        if (vm.Transfer is { } tr)
        {
            _trWatch = tr;
            tr.PropertyChanged += OnTransferVmChanged;
            // перенос уже был открыт, а в списке выбрали другой кадр: панель остаётся на месте и лишь проявляется заново
            if (wasOpen) Motion.FadeInNow(TransferPanel, dy: 4, ms: 150);
            else Motion.FadeInNow(TransferPanel, dy: 0, ms: 210, dx: 24);
            Dispatcher.BeginInvoke(new Action(() => _modePill.Place(false)), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        else Motion.FadeInNow(PreviewPanel, dy: 0, ms: 210, dx: -24);
    }

    // «Куда» переключили: меняется состав полей, новый блок проявляется
    void OnTransferVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TransferVM.Target) || sender is not TransferVM t) return;
        UIElement block = t.Target switch { TransferTarget.Briefing => TrBriefingRow, TransferTarget.Duty => TrDutyRow, _ => TrActionFields };
        Motion.FadeInNow(block, dy: 6, ms: 180);
    }

    static System.Windows.Media.Animation.DoubleAnimation Anim(double from, double to, double ms, bool easeOut = true) => new(from, to, TimeSpan.FromMilliseconds(Math.Max(1, ms)))
    {
        EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = easeOut ? System.Windows.Media.Animation.EasingMode.EaseOut : System.Windows.Media.Animation.EasingMode.EaseIn },
    };

    /// <summary>Пока страница открыта, сочетания клавиш главного окна (Del, Ctrl+Z, F5…) отключены: иначе они трогали бы скриншоты за страницей.</summary>
    void SuspendWindowKeys(bool suspend)
    {
        if (suspend && _savedBindings == null)
        {
            _savedBindings = InputBindings.Cast<InputBinding>().ToList();
            InputBindings.Clear();
        }
        else if (!suspend && _savedBindings != null)
        {
            foreach (var bnd in _savedBindings) InputBindings.Add(bnd);
            _savedBindings = null;
        }
    }

    /// <summary>Показать небольшую карточку-вопрос поверх всего окна (затемнение и анимация, как у страниц).</summary>
    public void ShowInlineDialog(System.Windows.Controls.UserControl content, Action cancel)
    {
        var vm = DataContext as MainViewModel;
        bool animate = vm?.AnimationsEnabled ?? false; double k = vm?.AnimationScale ?? 1;
        _dialogToken++; _dialogOpen = true; _dialogCancel = cancel;
        DialogContent.Content = content;
        DialogScrim.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(Math.Max((byte)0x66, vm?.DimAlpha ?? (byte)0x99), 0, 0, 0));
        DialogHost.Visibility = Visibility.Visible; DialogHost.IsHitTestVisible = true;
        SuspendWindowKeys(true);
        DialogScrim.BeginAnimation(OpacityProperty, null); DialogCard.BeginAnimation(OpacityProperty, null);
        DialogScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, null);
        DialogScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
        DialogScrim.Opacity = 1; DialogCard.Opacity = 1; DialogScale.ScaleX = 1; DialogScale.ScaleY = 1;
        if (!animate) return;
        DialogScrim.BeginAnimation(OpacityProperty, Anim(0, 1, 170 * k));
        DialogCard.BeginAnimation(OpacityProperty, Anim(0, 1, 190 * k));
        DialogScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, Anim(0.95, 1, 230 * k));
        DialogScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, Anim(0.95, 1, 230 * k));
    }

    /// <summary>Убрать карточку-вопрос (с анимацией закрытия).</summary>
    public void HideInlineDialog()
    {
        var vm = DataContext as MainViewModel;
        bool animate = vm?.AnimationsEnabled ?? false; double k = vm?.AnimationScale ?? 1;
        var token = ++_dialogToken; _dialogOpen = false; _dialogCancel = null;
        DialogHost.IsHitTestVisible = false;
        void Finish()
        {
            if (token != _dialogToken) return;               // за это время показали новый вопрос
            DialogHost.Visibility = Visibility.Collapsed;
            DialogContent.Content = null;
            if (DataContext is MainViewModel v && !v.IsPageOpen) SuspendWindowKeys(false);
        }
        if (!animate) { Finish(); return; }
        var fade = Anim(1, 0, 130 * k, easeOut: false);
        fade.Completed += (_, _) => Finish();
        DialogScrim.BeginAnimation(OpacityProperty, Anim(1, 0, 150 * k, easeOut: false));
        DialogScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, Anim(1, 0.97, 140 * k, easeOut: false));
        DialogScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, Anim(1, 0.97, 140 * k, easeOut: false));
        DialogCard.BeginAnimation(OpacityProperty, fade);
    }

    void DialogScrim_Click(object sender, MouseButtonEventArgs e) => _dialogCancel?.Invoke();

    void ResetPageVisuals()
    {
        PageScrim.BeginAnimation(OpacityProperty, null);
        PageCard.BeginAnimation(OpacityProperty, null);
        PageScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, null);
        PageScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
        PageScrim.Opacity = 1; PageCard.Opacity = 1; PageScale.ScaleX = 1; PageScale.ScaleY = 1;
    }

    /// <summary>Слой форм нового стиля: форма поверх раздела-страницы, раздел в месте страниц не трогаем.</summary>
    void ShowForm(MainViewModel vm, object form)
    {
        bool animate = vm.AnimationsEnabled;
        double k = vm.AnimationScale;
        bool swap = FormHost.Visibility == Visibility.Visible && !ReferenceEquals(FormContent.Content, form);
        FormContent.Content = form;
        // ширина — снимком на момент открытия: при закрытии модель уже вернула ширину раздела, и гаснущая карточка не должна растягиваться
        FormCard.MaxWidth = vm.PageMaxWidth;
        FormScrim.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(vm.DimAlpha, 0, 0, 0));
        FocusInto(FormContent);
        if (FormHost.Visibility == Visibility.Visible) { if (swap) Motion.FadeIn(FormContent, animate, k, dy: 8, ms: 170); return; }
        FormHost.Visibility = Visibility.Visible;
        FormHost.IsHitTestVisible = true;
        FormScrim.BeginAnimation(OpacityProperty, null); FormCard.BeginAnimation(OpacityProperty, null);
        FormScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, null);
        FormScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
        FormScrim.Opacity = 1; FormCard.Opacity = 1; FormScale.ScaleX = 1; FormScale.ScaleY = 1;
        if (!animate) return;
        FormScrim.BeginAnimation(OpacityProperty, Anim(0, 1, 180 * k));
        FormCard.BeginAnimation(OpacityProperty, Anim(0, 1, 200 * k));
        FormScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, Anim(0.95, 1, 240 * k));
        FormScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, Anim(0.95, 1, 240 * k));
    }

    void HideForm(MainViewModel vm)
    {
        if (FormHost.Visibility != Visibility.Visible) return;
        FormHost.IsHitTestVisible = false;
        void Finish() { FormHost.Visibility = Visibility.Collapsed; FormContent.Content = null; FocusInto(PageContent); }
        if (!vm.AnimationsEnabled) { Finish(); return; }
        var fade = Anim(1, 0, 130 * vm.AnimationScale, easeOut: false);
        fade.Completed += (_, _) => { if (!FormHost.IsHitTestVisible) Finish(); };   // за это время могли открыть новую форму
        FormScrim.BeginAnimation(OpacityProperty, Anim(1, 0, 150 * vm.AnimationScale, easeOut: false));
        FormCard.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Фокус внутрь страницы или формы: иначе её клавиши (Esc, Enter) не срабатывают, а Tab идёт по окну под ней.</summary>
    void FocusInto(System.Windows.Controls.ContentControl host) =>
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (host.Content == null || host.IsKeyboardFocusWithin) return;
            host.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }), System.Windows.Threading.DispatcherPriority.Input);

    void ShowPage(MainViewModel vm, object? page)
    {
        bool animate = vm.AnimationsEnabled;
        double k = vm.AnimationScale;
        // форма поверх раздела нового стиля — в своём слое; раздел остаётся в месте страниц
        if (page != null && vm.FormOverSection) { ShowForm(vm, page); return; }
        HideForm(vm);
        if (page != null)
        {
            bool swap = _pageShown && !ReferenceEquals(PageContent.Content, page);
            PageContent.Content = page;
            PageHost.IsHitTestVisible = true;
            SuspendWindowKeys(true);
            // раздел-страница нового стиля — часть окна: без затемнения, появляется лёгким сдвигом, а не «всплывает» карточкой
            bool docked = vm.HostDocked;
            _pageDocked = docked;
            PageScrim.Background = docked ? System.Windows.Media.Brushes.Transparent
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(vm.DimAlpha, 0, 0, 0));
            if (_pageShown)                                // страница сменилась на другую: окно уже открыто
            {
                if (swap) { Motion.FadeIn(PageContent, animate, k, dy: 8, ms: 170); FocusInto(PageContent); }   // Esc и Enter — у новой страницы
                return;
            }
            _pageShown = true;
            PageHost.Visibility = Visibility.Visible;
            // фокус внутрь страницы: иначе Tab начинает обход с главного окна под ней, а Esc формы не срабатывает
            // (в PageContent лежит модель страницы, а не элемент, — фокус переводим обходом)
            FocusInto(PageContent);
            if (!animate) { ResetPageVisuals(); return; }
            if (docked)
            {
                ResetPageVisuals();
                Motion.FadeIn(PageContent, animate, k, dy: 10, ms: 180);   // у карточки свой масштаб (PageScale) — двигаем содержимое
                return;
            }
            PageScrim.BeginAnimation(OpacityProperty, Anim(0, 1, 180 * k));
            PageCard.BeginAnimation(OpacityProperty, Anim(0, 1, 200 * k));
            PageScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, Anim(0.95, 1, 240 * k));
            PageScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, Anim(0.95, 1, 240 * k));
            return;
        }
        if (!_pageShown) return;
        _pageShown = false;
        void Finish()
        {
            if (_pageShown) return;                        // за это время открыли другую страницу
            PageHost.Visibility = Visibility.Collapsed;
            PageContent.Content = null;
            SuspendWindowKeys(false);
            Focus();
        }
        PageHost.IsHitTestVisible = false;                 // пока страница гаснет, щелчки не принимаются
        if (!animate) { Finish(); return; }
        var fadeCard = Anim(1, 0, 130 * k, easeOut: false);
        fadeCard.Completed += (_, _) => Finish();
        if (_pageDocked) { PageCard.BeginAnimation(OpacityProperty, fadeCard); return; }   // страница-раздел просто гаснет, без сжатия
        PageScrim.BeginAnimation(OpacityProperty, Anim(1, 0, 150 * k, easeOut: false));
        PageScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, Anim(1, 0.97, 140 * k, easeOut: false));
        PageScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, Anim(1, 0.97, 140 * k, easeOut: false));
        PageCard.BeginAnimation(OpacityProperty, fadeCard);
    }

    /// <summary>
    /// Клавиши окна: при открытой панели переноса Enter подтверждает, Esc закрывает;
    /// в списке скриншотов Enter открывает кадр. Del, F5 и сочетания с Ctrl заданы в XAML.
    /// </summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (DataContext is not MainViewModel vm || e.Handled) return;
        if (e.Key == Key.Escape && MorePopup.IsOpen) { MoreToggle.IsChecked = false; e.Handled = true; return; }   // Esc закрывает «Ещё»
        if (e.Key == Key.F12 && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))   // Ctrl+Shift+F занято новой папкой
        {
            FpsBox.Visibility = FpsBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            e.Handled = true; return;
        }
        if (_dialogOpen) return;                             // открыт вопрос поверх окна: клавиши разбирает он
        if (vm.IsPageOpen) return;                           // страница поверх окна сама разбирает клавиши

        if (vm.Transfer is { } tr)
        {
            if (e.Key == Key.Escape) { tr.CancelCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Enter && Keyboard.FocusedElement is not System.Windows.Controls.ComboBox { IsDropDownOpen: true })
            {
                if (tr.ApplyCommand.CanExecute(null)) tr.ApplyCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control
            && Keyboard.FocusedElement is not System.Windows.Controls.TextBox && vm.SelectedFile != null)
        {
            if (vm.SelectedFiles.Count > 1) CopyFiles(vm); else CopyImage(vm.SelectedFile, vm);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && ThumbList.IsKeyboardFocusWithin && vm.SelectedFile != null)
        {
            vm.OpenFileCommand.Execute(null);
            e.Handled = true;
        }
    }

    void Scrim_Click(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.ClosePage();
    }

    // ── кадры: копирование и проводник ──
    static ThumbVM? ThumbOfMenuItem(object sender) =>
        ((sender as System.Windows.Controls.MenuItem)?.Parent as System.Windows.Controls.ContextMenu)?.PlacementTarget is System.Windows.FrameworkElement fe ? fe.DataContext as ThumbVM : null;

    void Thumb_RightDown(object sender, MouseButtonEventArgs e)
    {
        // меню подставляем здесь, до того как WPF начнёт его открывать: подставленное в ContextMenuOpening открывается только со второго щелчка
        if (ThumbItemAt(e.OriginalSource) is not { } card) return;   // щелчок мимо карточек — список ведёт себя как обычно
        if (card.ContextMenu == null) card.ContextMenu = (System.Windows.Controls.ContextMenu)FindResource("ThumbMenu");
        // Выделение не меняем: пункты меню берут кадр, по которому щёлкнули (а если он в выделенной группе — всю группу).
        // Так не перерисовывается панель справа и карточка не дёргается; пока меню открыто, кадр подсвечен.
        // ListBoxItem сам выделяет элемент по нажатию правой кнопки — гасим это; меню открывается по отпусканию и не страдает.
        e.Handled = true;
    }

    /// <summary>Кладёт в буфер и саму картинку, и файл: вставляется и в чат, и в проводник.</summary>
    void CopyImage(ThumbVM t, MainViewModel vm)
    {
        try
        {
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(t.Path);
            bmp.EndInit();
            bmp.Freeze();
            var data = new System.Windows.DataObject();
            data.SetImage(bmp);
            var files = new System.Collections.Specialized.StringCollection { t.Path };
            data.SetFileDropList(files);
            System.Windows.Clipboard.SetDataObject(data, true);
            vm.ShowStatus("Картинка скопирована в буфер: " + t.FileName);
        }
        catch { vm.ShowStatus("Не удалось скопировать: буфер занят другим приложением."); }
    }

    /// <summary>Кадры, к которым относится меню: вся выделенная группа, если щёлкнули по её кадру, иначе только он.</summary>
    static IReadOnlyList<ThumbVM> GroupOf(ThumbVM t, MainViewModel vm) =>
        vm.SelectedFiles.Count > 1 && vm.SelectedFiles.Contains(t) ? vm.SelectedFiles : new[] { t };

    void Thumb_CopyImage(object sender, RoutedEventArgs e)
    {
        if (ThumbOfMenuItem(sender) is not { } t || DataContext is not MainViewModel vm) return;
        if (GroupOf(t, vm).Count > 1) CopyFiles(vm); else CopyImage(t, vm);   // группа: в буфер ложатся файлы, как при Ctrl+C
    }

    void Thumb_ShowInExplorer(object sender, RoutedEventArgs e)
    {
        if (ThumbOfMenuItem(sender) is not { } t) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{t.Path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { ShotDesk.Core.AppLog.Write("Проводник (кадр): " + ex.Message); }
    }

    /// <summary>Выложить в облако выбранные кадры; если щёлкнули по кадру вне выделения, то только его.</summary>
    void Thumb_UploadCloud(object sender, RoutedEventArgs e)
    {
        if (ThumbOfMenuItem(sender) is not { } t || DataContext is not MainViewModel vm) return;
        var sel = vm.SelectedFiles;
        vm.OpenCloudUpload(sel.Count > 1 && sel.Contains(t) ? sel : new[] { t });
    }

    void Thumb_CopyPath(object sender, RoutedEventArgs e)
    {
        if (ThumbOfMenuItem(sender) is { } t && DataContext is MainViewModel vm)
            try { System.Windows.Clipboard.SetText(t.Path); } catch { vm.ShowStatus("Не удалось скопировать путь: буфер занят другим приложением."); }
    }

    // ── контекстное меню папки в дереве ──
    static TreeRowVM? RowOf(object sender) => (sender as System.Windows.FrameworkElement)?.DataContext as TreeRowVM;

    static TreeRowVM? RowOfMenuItem(object sender) =>
        ((sender as System.Windows.Controls.MenuItem)?.Parent as System.Windows.Controls.ContextMenu)?.PlacementTarget is FrameworkElement fe ? fe.DataContext as TreeRowVM : null;

    // Правая кнопка сначала выделяет строку, чтобы было видно, к какой папке относится меню.
    void TreeRow_RightDown(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(sender) is { } row && DataContext is MainViewModel vm) vm.SelectedRow = row;
    }

    // Строка «Все на проверку» не папка: меню для неё не показываем.
    void TreeRow_MenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        if (RowOf(sender) is not { Kind: RowKind.Folder }) e.Handled = true;
    }

    void TreeRow_OpenInExplorer(object sender, RoutedEventArgs e)
    {
        if (RowOfMenuItem(sender) is not { Kind: RowKind.Folder } row) return;
        try
        {
            if (System.IO.Directory.Exists(row.Path))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{row.Path}\"") { UseShellExecute = true });
            else
                Dialogs.Info("Папка не найдена на диске", row.Path);
        }
        catch (Exception ex) { ShotDesk.Core.AppLog.Write("Проводник (папка): " + ex.Message); }
    }

    void TreeRow_CopyPath(object sender, RoutedEventArgs e)
    {
        if (RowOfMenuItem(sender) is not { Kind: RowKind.Folder } row) return;
        try { System.Windows.Clipboard.SetText(row.Path); }
        catch { if (DataContext is MainViewModel vm) vm.ShowStatus("Не удалось скопировать путь: буфер занят другим приложением."); }
    }

    void TreeRow_UploadCloud(object sender, RoutedEventArgs e)
    {
        if (RowOfMenuItem(sender) is { Kind: RowKind.Folder } row && DataContext is MainViewModel vm) vm.OpenCloudUpload(row);
    }

    void TreeRow_Delete(object sender, RoutedEventArgs e)
    {
        if (RowOfMenuItem(sender) is { Kind: RowKind.Folder } row && DataContext is MainViewModel vm) vm.DeleteFolderRow(row);
    }

    // ── перетаскивание: кадр на папку в дереве переносит его; папку из дерева можно утащить наружу (копия в проводник и т.п.) ──
    System.Windows.Point _treeDragStart;
    TreeRowVM? _treeDragRow;
    System.Windows.Controls.Panel? _dropHighlight;

    void TreeRow_LeftDown(object sender, MouseButtonEventArgs e)
    {
        _treeDragStart = e.GetPosition(this);
        _treeDragRow = RowOf(sender) is { Kind: RowKind.Folder } r ? r : null;
    }

    void TreeRow_Move(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _treeDragRow == null) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _treeDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(p.Y - _treeDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var row = _treeDragRow; _treeDragRow = null;
        if (!System.IO.Directory.Exists(row.Path)) return;
        try
        {
            var data = new System.Windows.DataObject();
            var files = new System.Collections.Specialized.StringCollection { row.Path };
            data.SetFileDropList(files);
            System.Windows.DragDrop.DoDragDrop((System.Windows.DependencyObject)sender, data, System.Windows.DragDropEffects.Copy);
        }
        catch (Exception ex) { ShotDesk.Core.AppLog.Write("Перетаскивание папки: " + ex.Message); }
    }

    static string[] DroppedFiles(System.Windows.IDataObject d) =>
        d.GetDataPresent(System.Windows.DataFormats.FileDrop) && d.GetData(System.Windows.DataFormats.FileDrop) is string[] a
            ? a.Where(System.IO.File.Exists).ToArray() : Array.Empty<string>();

    void TreeRow_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        var ok = RowOf(sender) is { Kind: RowKind.Folder } && DroppedFiles(e.Data).Length > 0;
        e.Effects = ok ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;   // источник разрешает только Copy; перенос выполняем сами в Drop
        if (ok && sender is System.Windows.Controls.Panel panel && !ReferenceEquals(panel, _dropHighlight))
        {
            ClearDropHighlight();
            _dropHighlight = panel;
            panel.Background = (System.Windows.Media.Brush)FindResource("PeachBrush");
        }
        e.Handled = true;
    }

    void TreeRow_DragLeave(object sender, System.Windows.DragEventArgs e) => ClearDropHighlight();

    void ClearDropHighlight()
    {
        if (_dropHighlight != null) _dropHighlight.Background = System.Windows.Media.Brushes.Transparent;
        _dropHighlight = null;
    }

    void TreeRow_Drop(object sender, System.Windows.DragEventArgs e)
    {
        ClearDropHighlight();
        if (RowOf(sender) is { Kind: RowKind.Folder } row && DataContext is MainViewModel vm)
        {
            var files = DroppedFiles(e.Data);
            if (files.Length > 0) vm.MoveFilesToRow(files, row);
        }
        e.Handled = true;
    }

    /// <summary>Элемент относится к кнопке «Ещё» или к её меню (у меню своё окно, поэтому идём и по визуальному, и по логическому дереву).</summary>
    bool InMoreMenu(DependencyObject? d)
    {
        while (d != null)
        {
            if (ReferenceEquals(d, MoreToggle) || ReferenceEquals(d, MorePopup)) return true;
            d = (d is System.Windows.Media.Visual || d is System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : null)
                ?? LogicalTreeHelper.GetParent(d);
        }
        return false;
    }
    void More_Click(object sender, RoutedEventArgs e) => MoreToggle.IsChecked = false;

    /// <summary>Кнопка порядка открывает свой список под собой по обычному щелчку.</summary>
    void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { ContextMenu: { } menu } b) return;
        menu.PlacementTarget = b;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void SortItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.MenuItem { Tag: string tag } && DataContext is MainViewModel vm
            && Enum.TryParse<ShotDesk.Core.ThumbSort>(tag, out var mode))
            vm.ThumbSortMode = mode;
    }

    void Thumbs_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.SelectedFile != null)
            vm.OpenFileCommand.Execute(null);
    }

    void Notes_Click(object sender, RoutedEventArgs e) => (Application.Current as App)?.ToggleNotesFromMain();
    void Notes_RightClick(object sender, MouseButtonEventArgs e) { (Application.Current as App)?.BringNotesBack(); e.Handled = true; }
}
