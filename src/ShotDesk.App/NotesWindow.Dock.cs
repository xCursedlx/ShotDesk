using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>
/// Магнит: окно заметок прилипает к любой стороне главного окна и ездит вместе с ним.
/// Слева и справа — книжное, вровень с главным; сверху и снизу — горизонтальное (список и заметка рядом).
/// Нет места — «втягивается» в главное окно и выходит с другой стороны; пристыкованное сворачивается в полоску.
/// </summary>
public partial class NotesWindow
{
    Window? _main;
    IntPtr _hwnd, _mainHwnd;
    DockSide _dock;          // сторона, которую выбрал пользователь
    DockSide _side;          // где окно стоит сейчас (после переноса — противоположная)
    bool _strip, _wide, _animating, _mainMoving;
    bool _userMove, _userSize, _released, _override;
    bool _hiddenWithMain;
    POINT _startCursor, _grab, _dragSize;
    RECT _startRect, _mainInset;
    DockSide _candidate;
    DockSide _justTorn;     // сторона, от которой только что оторвали: магнит её не ловит, пока окно не отведут подальше
    MagnetFx? _fx;
    EventHandler? _frame;
    WindowChrome? _normalChrome;
    bool _autoStrip;        // свёрнуты сами: развёрнутым не хватает места
    bool _stripShown;       // сейчас видна полоска
    bool _peek;             // «шторка»: свёрнутые из-за места заметки выдвинуты поверх главного окна
    bool _pending;

    MagnetFx Fx
    {
        get
        {
            _fx ??= new MagnetFx();
            _fx.MainHwnd = _mainHwnd;
            return _fx;
        }
    }

    double PortraitW => Math.Max(NotesLayout.MinWidth, _state.PortraitWidth > 0 ? _state.PortraitWidth : (_state.Bounds?.Width > 0 ? _state.Bounds.Width : NotesLayout.DefaultWidth));
    double PortraitH => _state.PortraitHeight > 0 ? _state.PortraitHeight : (_state.Bounds?.Height > 0 ? _state.Bounds.Height : 720);
    double WideH => _state.WideHeight > 0 ? _state.WideHeight : NotesDock.WideDefaultHeight;

    public bool IsDocked => _dock != DockSide.None;

    // ───────────── окно и главное окно ─────────────

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        _normalChrome = WindowChrome.GetWindowChrome(this);
        ApplyFrame();   // углы и тень — по тому, пристыковано ли окно
    }

    /// <summary>Следить за главным окном: двигать пристыкованные заметки вместе с ним (в тот же момент), прятать и показывать.</summary>
    void AttachMain(Window? main)
    {
        if (main == null || ReferenceEquals(_main, main)) return;
        _main = main;
        _mainHwnd = new WindowInteropHelper(main).EnsureHandle();
        HwndSource.FromHwnd(_mainHwnd)?.AddHook(MainProc);
        main.LocationChanged += (_, _) => { if (!_mainMoving) FollowMain(null); };
        main.SizeChanged += (_, _) => { if (!_mainMoving) FollowMain(null); };
        main.StateChanged += (_, _) =>
        {
            RedockPending();
            // развернули или вернули обычный размер — перестраиваемся плавно
            if (_dock != DockSide.None && !_userMove && IsVisible && MainUsable) Reposition(animate: true);
        };
        main.IsVisibleChanged += (_, e) => MainVisibility(e.NewValue is true);
    }

    /// <summary>
    /// Главное окно перетаскивают: его новое место известно ещё до того, как оно сдвинется, —
    /// двигаем заметки в тот же момент, без отставания на кадр.
    /// </summary>
    IntPtr MainProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_ENTERSIZEMOVE:
                _mainMoving = true;
                CompleteMorphNow();   // главное окно схватили посреди анимации — сразу в конечное состояние
                _mainInset = FrameInset(hwnd);
                break;
            case WM_MOVING:
            case WM_SIZING:
                if (_mainMoving)
                {
                    var r = Marshal.PtrToStructure<RECT>(lParam);
                    var visible = new RECT { Left = r.Left + _mainInset.Left, Top = r.Top + _mainInset.Top, Right = r.Right + _mainInset.Right, Bottom = r.Bottom + _mainInset.Bottom };
                    FollowMain(FromPx(visible));
                }
                break;
            case WM_EXITSIZEMOVE:
                _mainMoving = false;
                // главное окно отпустили — теперь решаем, где стоять: перенос, сужение, полоска — один раз и плавно
                if (_dock != DockSide.None && IsVisible && MainUsable) Reposition(animate: true);
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>Главное окно снова на экране — заметки, ждавшие его, прилипают обратно (с обычной анимацией стыковки).</summary>
    void RedockPending()
    {
        if (_pendingRedock == DockSide.None || _dock != DockSide.None || !IsVisible) return;
        var side = _pendingRedock;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_pendingRedock != side || _dock != DockSide.None || !IsVisible || !MainUsable) return;
            _pendingRedock = DockSide.None;
            DockTo(side);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    bool MainUsable => _main is { IsVisible: true } m && m.WindowState != WindowState.Minimized && m.IsLoaded;

    /// <summary>Видимая часть главного окна (без невидимой рамки Windows 10/11) в единицах WPF.</summary>
    RectD MainRect()
    {
        if (_main == null) return default;
        if (_mainHwnd != IntPtr.Zero && GetWindowRect(_mainHwnd, out var wr) && wr.Right > wr.Left)
        {
            var i = FrameInset(_mainHwnd);
            return FromPx(new RECT { Left = wr.Left + i.Left, Top = wr.Top + i.Top, Right = wr.Right + i.Right, Bottom = wr.Bottom + i.Bottom });
        }
        return new RectD(_main.Left, _main.Top, _main.ActualWidth, _main.ActualHeight);
    }

    /// <summary>
    /// Невидимая рамка окна (Windows 10/11 рисует её прозрачной для изменения размера): на сколько видимое окно меньше.
    /// Точно — по данным DWM; но после смены масштаба Windows на ходу DWM отвечает в других единицах, чем остальные
    /// функции окна, — тогда берём стандартную ширину рамки из системных метрик (они в тех же единицах).
    /// </summary>
    static RECT FrameInset(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var wr)) return default;
        if (IsZoomed(hwnd)) return default;
        int frame = GetSystemMetrics(32) + GetSystemMetrics(92);   // SM_CXSIZEFRAME + SM_CXPADDEDBORDER
        if (DwmGetWindowAttribute(hwnd, 9, out RECT vr, Marshal.SizeOf<RECT>()) == 0)
        {
            var inset = new RECT { Left = vr.Left - wr.Left, Top = vr.Top - wr.Top, Right = vr.Right - wr.Right, Bottom = vr.Bottom - wr.Bottom };
            // правдоподобная рамка (0…2·frame с каждой стороны) — единицы совпадают
            bool sane = inset.Left >= 0 && inset.Left <= frame * 2 && -inset.Right >= 0 && -inset.Right <= frame * 2 &&
                        inset.Top >= 0 && inset.Top <= frame * 2 && -inset.Bottom >= 0 && -inset.Bottom <= frame * 2;
            if (sane) return inset;
        }
        int f = Math.Max(0, frame - 1);
        return new RECT { Left = f, Top = 0, Right = -f, Bottom = -f };
    }

    static RectD WorkAreaFor(RectD r)
    {
        var areas = WindowFit.WorkAreas();
        if (areas.Count == 0) return new RectD(0, 0, 1920, 1040);
        return areas.OrderByDescending(a => r.Intersect(a).W * r.Intersect(a).H).First();
    }

    void FollowMain(RectD? main)
    {
        if (_dock == DockSide.None || _userMove || !IsVisible || !MainUsable) return;
        Reposition(animate: false, main);
    }

    void MainVisibility(bool visible)
    {
        if (visible) RedockPending();
        if (_dock == DockSide.None) return;
        if (!visible)
        {
            // главное окно ушло в трей — пристыкованные заметки уходят вместе с ним
            if (!IsVisible) return;
            FlushContent();
            _vm.FlushTitle();
            _hiddenWithMain = true;
            Owner = null;
            Hide();
            return;
        }
        if (!_hiddenWithMain) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            // окно уже показали другим путём (кнопка, «заметки вместе с главным окном»)
            if (!_hiddenWithMain || IsVisible || !MainUsable) { _hiddenWithMain = false; return; }
            _hiddenWithMain = false;
            ResetRoot();
            ShowActivated = false;
            Show();
            ShowActivated = true;
            Reposition(animate: false);
            Owner = _main;
            if (!EmergeShow()) AnimateRoot(show: true, then: null);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>При показе окна: если оно было пристыковано — сразу на место у главного окна.</summary>
    void RestoreDock()
    {
        if (_state.Dock == DockSide.None) { _pendingRedock = DockSide.None; if (_dock != DockSide.None) Undock(); return; }
        if (!MainUsable)
        {
            // главное окно в трее или свёрнуто: заметки пока показываем отдельно, но стыковку не забываем —
            // вернутся к главному окну, как только оно появится
            _pendingRedock = _state.Dock;
            if (_dock != DockSide.None) Undock();
            return;
        }
        _pendingRedock = DockSide.None;
        _dock = _state.Dock;
        _side = DockSide.None;
        _strip = _state.Strip;
        _peek = false;
        var main = MainRect();
        var place = NotesDock.Resolve(_dock, DockSide.None, main, PortraitW, PortraitH, WideH, _strip, WorkAreaFor(main));
        _side = place.Side;
        _autoStrip = place.AutoStrip;
        SetWide(NotesDock.IsWide(_side), animate: false);
        ApplyStripView(_strip || _autoStrip, animate: false);
        ApplyLimits();   // иначе ограничение «не уже 300» отдельного окна раздувало полоску до книжной ширины
        SetRect(place.Rect);
        _restoredRect = place.Rect;
        Owner = _main;
        UpdateDockUi();
    }

    RectD? _restoredRect;

    /// <summary>Окно только что показали пристыкованным: ещё раз точно на место (до показа Windows могла подправить размер).</summary>
    void SettleRestoredDock()
    {
        if (_restoredRect is not { } r) return;
        _restoredRect = null;
        if (_dock != DockSide.None) SetRect(r);
    }

    // ───────────── сообщения Windows ─────────────

    const int WM_GETMINMAXINFO = 0x0024, WM_MOVING = 0x0216, WM_SIZING = 0x0214, WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232;

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_GETMINMAXINFO when _stripShown || _animating || _dock != DockSide.None:
            {
                // полоска и анимации: Windows не даёт окну стать уже ~140 px — разрешаем
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                mmi.ptMinTrackSize.X = 1;
                mmi.ptMinTrackSize.Y = 1;
                Marshal.StructureToPtr(mmi, lParam, true);
                handled = true;
                break;
            }
            case WM_ENTERSIZEMOVE:
                _userMove = false;
                _userSize = false;
                _released = false;
                _override = false;
                _candidate = DockSide.None;
                _justTorn = DockSide.None;
                GetCursorPos(out _startCursor);
                GetWindowRect(hwnd, out _startRect);
                StopRectAnim();
                break;
            case WM_SIZING:
                _userSize = true;
                if (_dock != DockSide.None && !_stripShown && !_peek && MainUsable)
                {
                    LockDockedSize(lParam);
                    handled = true;
                    return new IntPtr(1);
                }
                break;
            case WM_MOVING:
                OnMoving(lParam);
                handled = true;
                return new IntPtr(1);
            case WM_EXITSIZEMOVE:
                OnExitSizeMove();
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Размер пристыкованного окна меняется только «наружу»: сбоку — ширина (высота вровень с главным, шов на месте),
    /// сверху/снизу — высота (ширина как у главного), в пределах свободного места на экране.
    /// </summary>
    void LockDockedSize(IntPtr lParam)
    {
        var r = Marshal.PtrToStructure<RECT>(lParam);
        double k = WindowFit.PxPerDip();
        var main = MainRect();
        var wa = WorkAreaFor(main);
        var cur = NotesDock.Resolve(_dock, _side, main, PortraitW, PortraitH, WideH, false, wa).Rect;
        int Px(double v) => (int)Math.Round(v * k);
        var side = _side == DockSide.None ? _dock : _side;
        if (!NotesDock.IsWide(side))
        {
            r.Top = Px(cur.Y); r.Bottom = Px(cur.Bottom);
            double max = Math.Max(NotesLayout.MinWidth, NotesDock.Available(side, main, wa));
            if (side == DockSide.Right)
            {
                r.Left = Px(cur.X);
                r.Right = Math.Clamp(r.Right, r.Left + Px(NotesLayout.MinWidth), r.Left + Px(max));
            }
            else
            {
                r.Right = Px(cur.Right);
                r.Left = Math.Clamp(r.Left, r.Right - Px(max), r.Right - Px(NotesLayout.MinWidth));
            }
        }
        else
        {
            r.Left = Px(cur.X); r.Right = Px(cur.Right);
            double max = Math.Max(NotesDock.WideMinHeight, Math.Min(NotesDock.WideMaxFor(wa), NotesDock.Available(side, main, wa)));
            if (side == DockSide.Bottom)
            {
                r.Top = Px(cur.Y);
                r.Bottom = Math.Clamp(r.Bottom, r.Top + Px(NotesDock.WideMinHeight), r.Top + Px(max));
            }
            else
            {
                r.Bottom = Px(cur.Bottom);
                r.Top = Math.Clamp(r.Top, r.Bottom - Px(max), r.Bottom - Px(NotesDock.WideMinHeight));
            }
        }
        Marshal.StructureToPtr(r, lParam, true);
    }

    void OnMoving(IntPtr lParam)
    {
        var r = Marshal.PtrToStructure<RECT>(lParam);
        _userMove = true;
        GetCursorPos(out var c);
        double k = WindowFit.PxPerDip();
        bool mainOk = MainUsable && _main!.WindowState == WindowState.Normal;

        if (_dock != DockSide.None && !_released)
        {
            var (dx, dy, rel) = NotesDock.Resist((c.X - _startCursor.X) / k, (c.Y - _startCursor.Y) / k);
            var side = _side == DockSide.None ? _dock : _side;
            if (!rel)
            {
                // магнит держит: окно идёт за курсором втрое медленнее, шов разгорается от натяжения
                int ox = (int)Math.Round(dx * k), oy = (int)Math.Round(dy * k);
                r = new RECT { Left = _startRect.Left + ox, Top = _startRect.Top + oy, Right = _startRect.Right + ox, Bottom = _startRect.Bottom + oy };
                Marshal.StructureToPtr(r, lParam, true);
                if (mainOk) Fx.Tension(MainRect(), side, FromPx(r), Math.Sqrt(dx * dx + dy * dy) * 3 / NotesDock.Resistance);
                return;
            }
            // оторвали: шов гаснет, волны разлетаются
            _released = true;
            _justTorn = side;
            if (mainOk) Fx.Burst(MainRect(), side, FromPx(r), second: false);
            bool wasWide = _wide;
            Undock();
            if (wasWide)
            {
                // из горизонтального — книжное окно прямо под курсором, курсор на его заголовке
                var p = NotesDock.PortraitUnderCursor(c.X / k, c.Y / k, PortraitW, PortraitH);
                _dragSize = new POINT { X = (int)Math.Round(p.W * k), Y = (int)Math.Round(p.H * k) };
                _grab = new POINT { X = (int)Math.Round(p.W * k / 2), Y = (int)Math.Round(16 * k) };
                _override = true;
            }
        }
        if (_override)
        {
            r = new RECT { Left = c.X - _grab.X, Top = c.Y - _grab.Y, Right = c.X - _grab.X + _dragSize.X, Bottom = c.Y - _grab.Y + _dragSize.Y };
            Marshal.StructureToPtr(r, lParam, true);
        }
        if (!mainOk) { Fx.FieldOff(); return; }

        // поле магнита: чем ближе окно к краю главного, тем ярче волны; у самого края — контур места
        var main = MainRect();
        var (near, dist) = NotesDock.Nearest(FromPx(r), main, NotesDock.FieldDistance);
        if (_justTorn != DockSide.None)
        {
            // только что оторвали от этой стороны: пока окно рядом с ней, магнит молчит — иначе оно прилипло бы обратно
            if (near == _justTorn && dist <= NotesDock.SnapDistance * 2) { Fx.FieldOff(); Fx.GhostOff(); _candidate = DockSide.None; return; }
            if (near != _justTorn || dist > NotesDock.SnapDistance * 2) _justTorn = DockSide.None;
        }
        if (near == DockSide.None) Fx.FieldOff();
        else Fx.Field(main, near, FromPx(r), dist, 1 - dist / NotesDock.FieldDistance, armed: dist <= NotesDock.SnapDistance);

        var cand = dist <= NotesDock.SnapDistance ? near : DockSide.None;
        if (cand == _candidate) return;
        _candidate = cand;
        if (cand == DockSide.None) { Fx.GhostOff(); return; }
        // контур — ровно туда, куда встанет окно при отпускании (как в DockTo: к этой же стороне, без переноса;
        // места нет — уже́ или полоской)
        var place = NotesDock.Resolve(cand, cand, main, PortraitW, PortraitH, WideH, false, WorkAreaFor(main), stick: true);
        Fx.Ghost(place.Rect, otherSide: place.Side != cand);
    }

    static bool _dragFallbackLogged;

    /// <summary>
    /// Перетаскивание за заголовок окна и за шапку списка. Обычно заголовок двигает сама Windows (WindowChrome),
    /// а сюда нажатие не доходит; если по какой-то причине дошло — запускаем то же системное перетаскивание вручную,
    /// так что магнит, отрыв и стыковка работают одинаково.
    /// </summary>
    void DragArea_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_stripShown || _hwnd == IntPtr.Zero || e.ClickCount > 1) return;
        for (var d = e.OriginalSource as DependencyObject; d != null && !ReferenceEquals(d, sender);
             d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.TextBox) return;
        if (ReferenceEquals(sender, ChromeBar) && !_dragFallbackLogged)
        {
            _dragFallbackLogged = true;
            AppLog.Write("Заметки: заголовок не перетаскивается системой, включено ручное перетаскивание");
        }
        e.Handled = true;
        CompleteMorphNow();
        ReleaseCapture();
        SendMessage(_hwnd, 0x0112 /* WM_SYSCOMMAND */, new IntPtr(0xF012) /* SC_MOVE через мышь, как DragMove */, IntPtr.Zero);
    }

    void OnExitSizeMove()
    {
        if (_userSize && !_userMove)
        {
            _userSize = false;
            OnUserResized();
            return;
        }
        if (!_userMove) return;
        _userMove = false;
        _override = false;
        _pendingRedock = DockSide.None;   // окно передвинули сами — значит, ждать главное окно не нужно
        var cand = _candidate;
        _candidate = DockSide.None;
        Fx.GhostOff();
        if (_dock != DockSide.None && !_released)
        {
            Fx.TensionOff();
            Reposition(animate: true);   // не оторвали — пружиной обратно
            return;
        }
        if (cand != DockSide.None && MainUsable) DockTo(cand);
        else { Fx.FieldOff(); SaveBounds(); SaveDockState(); }
    }

    void OnUserResized()
    {
        if (_stripShown || _peek) return;
        if (_dock == DockSide.None) { SaveBounds(); SaveDockState(); return; }
        if (_wide) _state.WideHeight = Math.Clamp(ActualHeight, NotesDock.WideMinHeight, NotesDock.WideMaxHeight);
        else _state.PortraitWidth = ActualWidth;
        Reposition(animate: true);
        SaveDockState();
    }

    // ───────────── стыковка ─────────────

    /// <summary>
    /// Прилипнуть к стороне, к которой подтащили: окно разгоняется к главному, будто его притягивает, касается шва
    /// (волны стягиваются внутрь, шов вспыхивает), чуть отскакивает и встаёт на место. Места нет — прилипает полоской
    /// у этой же стороны, а не переносится на другую.
    /// </summary>
    void DockTo(DockSide side)
    {
        if (!_wide && !_stripShown) { _state.PortraitWidth = ActualWidth; _state.PortraitHeight = ActualHeight; }
        if (_dock == DockSide.None) SaveBounds();
        _dock = side;
        _strip = false;
        _peek = false;
        var main = MainRect();
        var place = NotesDock.Resolve(side, side, main, PortraitW, PortraitH, WideH, false, WorkAreaFor(main), stick: true);
        _side = place.Side;
        _autoStrip = place.AutoStrip;
        if (_main != null)
        {
            Owner = _main;   // заметки всегда над главным окном и сворачиваются вместе с ним
            // главное окно было закрыто другими — поднимаем его, чтобы было видно, к чему прилипли
            if (_mainHwnd != IntPtr.Zero) SetWindowPos(_mainHwnd, _hwnd, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }
        UpdateDockUi();
        SaveDockState();

        var target = place.Rect;
        var touch = _side switch   // точка касания: на 4 единицы ближе к главному окну, чем место
        {
            DockSide.Right => target with { X = target.X - 4 },
            DockSide.Left => target with { X = target.X + 4 },
            DockSide.Bottom => target with { Y = target.Y - 4 },
            DockSide.Top => target with { Y = target.Y + 4 },
            _ => target,
        };
        bool wide = NotesDock.IsWide(_side);
        Fx.Pull(main, _side, CurrentRect());
        Morph(new[]
            {
                new MotionKey(touch, 190, new PowerEase { Power = 3, EasingMode = EasingMode.EaseIn }),
                new MotionKey(target, 180, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 }),
            },
            prepare: () =>
            {
                SetWide(wide, animate: false);
                ApplyStripView(place.AutoStrip, animate: false);
            },
            atKey: 0, onKey: () => Fx.Impact(MainRect(), _side, target));
    }

    /// <summary>Отцепиться: окно снова свободное (книжное, развёрнутое).</summary>
    void Undock()
    {
        CompleteMorphNow();
        _dock = DockSide.None;
        _side = DockSide.None;
        Owner = null;
        if (_stripShown) ApplyStripView(false, animate: false);
        _strip = false;
        _autoStrip = false;
        _peek = false;
        HideSnapshot();
        if (_wide) SetWide(false, animate: false);
        ApplyLimits();
        UpdateDockUi();
        SaveDockState();
    }

    /// <summary>
    /// Встать на место у главного окна. Пока главное окно перетаскивают — просто едем вместе с ним с той же стороны
    /// (решения о переносе и сворачивании — когда его отпустят). Иначе: перенос, сужение, полоска или шторка — с анимацией.
    /// </summary>
    void Reposition(bool animate, RectD? mainOverride = null)
    {
        if (_dock == DockSide.None || !MainUsable) return;
        var main = mainOverride ?? MainRect();
        if (_mainMoving)
        {
            if (_morphing) CompleteMorphNow();
            if (_animating) StopRectAnim();
            SetRect(Attached(main));
            return;
        }
        if (_morphing) { _pending = true; return; }
        var wa = WorkAreaFor(main);
        var place = NotesDock.Resolve(_dock, _side, main, PortraitW, PortraitH, WideH, _strip, wa, _autoStrip);
        if (_peek && place.AutoStrip)
            place = place with { Rect = NotesDock.Drawer(place.Side, main, PortraitW, WideH, wa), AutoStrip = false };
        else _peek = false;
        bool wantStrip = _strip || place.AutoStrip;
        bool sideChange = _side != DockSide.None && place.Side != _side;
        var from = _side;
        _autoStrip = place.AutoStrip;
        _side = place.Side;
        if (sideChange)
        {
            UpdateDockUi();
            Teleport(main, from, place.Side, place.Rect, wantStrip);
            return;
        }
        if (wantStrip != _stripShown)
        {
            UpdateDockUi();
            ChangeStrip(wantStrip, place.Rect, animate);
            return;
        }
        var cur = CurrentRect();
        bool sameSize = Math.Abs(cur.W - place.Rect.W) < 1.5 && Math.Abs(cur.H - place.Rect.H) < 1.5;
        if (!animate || !Motion.Enabled)
        {
            if (_animating) StopRectAnim();
            SetRect(place.Rect);
        }
        else if (sameSize)
            // только сдвиг: двигаем само окно (это Windows делает плавно)
            AnimateRect(cur, place.Rect, 220, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 }, new CubicEase { EasingMode = EasingMode.EaseOut }, null);
        else
            Morph(new[] { new MotionKey(place.Rect, 260, new CubicEase { EasingMode = EasingMode.EaseInOut }) });
    }

    /// <summary>Тот же размер, приставленный к стороне главного окна (без проверок места) — пока главное окно тащат.</summary>
    RectD Attached(RectD main)
    {
        var cur = CurrentRect();
        var side = _side == DockSide.None ? _dock : _side;
        if (_peek) return NotesDock.Drawer(side, main, PortraitW, WideH, WorkAreaFor(main));
        return side switch
        {
            DockSide.Right => new RectD(main.Right + NotesDock.Gap, main.Y, cur.W, main.H),
            DockSide.Left => new RectD(main.X - NotesDock.Gap - cur.W, main.Y, cur.W, main.H),
            DockSide.Bottom => new RectD(main.X, main.Bottom + NotesDock.Gap, main.W, cur.H),
            _ => new RectD(main.X, main.Y - NotesDock.Gap - cur.H, main.W, cur.H),
        };
    }

    void RunPending()
    {
        if (!_pending) return;
        _pending = false;
        Reposition(animate: true);
    }

    /// <summary>
    /// Перенос на другую сторону: снимок окна сжимается в шов и как будто втягивается в главное окно (волны сходятся внутрь);
    /// с противоположной стороны новый вид выходит из шва и разворачивается, волны расходятся наружу.
    /// </summary>
    void Teleport(RectD main, DockSide from, DockSide to, RectD target, bool stripAfter)
    {
        var start = CurrentRect();
        if (!Motion.Enabled || !IsVisible)
        {
            if (stripAfter != _stripShown) ApplyStripView(stripAfter, animate: false);
            SetWide(NotesDock.IsWide(to), animate: false);
            SetRect(target);
            ApplyLimits();
            return;
        }
        Fx.Absorb(main, from, start);
        Morph(new[] { new MotionKey(Seam(start, from), 240, new CubicEase { EasingMode = EasingMode.EaseIn }) },
            prepare: null, fadeTo: 0.6, anchor: from, done: () =>
            {
                // главное окно могло сдвинуться, пока заметки «втягивались», — выходим туда, где место сейчас
                var m = MainRect();
                var place = NotesDock.Resolve(_dock, _side, m, PortraitW, PortraitH, WideH, _strip, WorkAreaFor(m), _autoStrip);
                var dest = place.Rect;
                _side = place.Side;
                bool strip = _strip || place.AutoStrip;
                Fx.Burst(m, _side, dest, second: true);
                Morph(new[] { new MotionKey(dest, 300, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 }) },
                    prepare: () =>
                    {
                        SetWide(NotesDock.IsWide(_side), animate: false);
                        ApplyStripView(strip, animate: false);
                    },
                    startRect: Seam(dest, _side), fadeFrom: 0.6, anchor: _side);
            });
    }

    // ───────────── плавные переходы снимком ─────────────

    MotionProxy? _proxy;
    bool _morphing;
    RectD _morphFinal;
    Action? _morphDone;

    MotionProxy Proxy => _proxy ??= new MotionProxy();

    /// <summary>
    /// Плавный переход с изменением размера. Менять размер настоящего окна на каждом кадре нельзя (Windows заново
    /// раскладывает содержимое — выходит рвано), поэтому: окно незаметно уходит за край экрана уже в конечном виде,
    /// а вместо него летит снимок в лёгком прозрачном окне — сжимается, растягивается и переливается из старого вида в новый
    /// силами видеокарты. В конце настоящее окно встаёт ровно туда, где закончился снимок.
    /// </summary>
    void Morph(IReadOnlyList<MotionKey> keys, Action? prepare = null, RectD? startRect = null, double fadeFrom = 1, double fadeTo = 1,
               Action? done = null, int atKey = -1, Action? onKey = null, DockSide anchor = DockSide.None)
    {
        CompleteMorphNow();
        if (_animating) StopRectAnim();
        var from = startRect ?? CurrentRect();
        var final = keys[^1].Rect;
        var startImg = startRect == null ? Capture() : null;
        if (!Motion.Enabled || !IsVisible || _main == null)
        {
            prepare?.Invoke();
            SetRect(final);
            ApplyLimits();
            onKey?.Invoke();
            done?.Invoke();
            return;
        }
        _morphing = true;
        _morphFinal = final;
        _morphDone = done;
        // настоящее окно — за край экрана, уже в конечном размере и виде; снимаем его
        prepare?.Invoke();
        SetRect(new RectD(-30000, -30000, final.W, final.H));
        UpdateLayout();
        var endImg = Capture();
        Proxy.Play(_main, startImg, from, endImg, from, keys, anchor, fadeFrom, fadeTo, atKey, onKey, FinishMorph);
    }

    void FinishMorph()
    {
        if (!_morphing) return;
        _morphing = false;
        // у перехода есть продолжение (перенос: «втянулось» → «выходит») — окно остаётся за краем до конца
        if (_morphDone == null) SetRect(_morphFinal);
        ApplyLimits();
        // двойник гаснет поверх уже нарисованного на месте окна — без резкой подмены
        if (_morphDone == null)
            Dispatcher.BeginInvoke(new Action(() => { if (!_morphing) Proxy.FadeOutAndHide(); }), System.Windows.Threading.DispatcherPriority.Background);
        var d = _morphDone;
        _morphDone = null;
        d?.Invoke();
        if (!_morphing) RunPending();
    }

    /// <summary>Сразу закончить переход (главное окно схватили посреди анимации).</summary>
    void CompleteMorphNow()
    {
        if (!_morphing) return;
        Proxy.Stop();
        _morphing = false;
        var d = _morphDone;
        _morphDone = null;
        SetRect(_morphFinal);
        Proxy.Hide();
        ApplyLimits();
        if (d != null && _absorbing) { d(); return; }   // прятали — сразу спрятать
        if (d != null)
        {
            // перенос: вторая половина сразу в конечном виде
            var m = MainRect();
            var place = NotesDock.Resolve(_dock, _side, m, PortraitW, PortraitH, WideH, _strip, WorkAreaFor(m), _autoStrip);
            _side = place.Side;
            SetWide(NotesDock.IsWide(_side), animate: false);
            ApplyStripView(_strip || place.AutoStrip, animate: false);
            SetRect(place.Rect);
        }
    }

    bool _absorbing;   // окно прячут: оно «втягивается» в главное и не выходит

    /// <summary>
    /// Спрятать пристыкованные заметки так же, как при переносе: окно втягивается в шов главного окна, волны стягиваются
    /// внутрь — только с другой стороны оно уже не выходит. Вернёт false, если так нельзя (тогда обычное затухание).
    /// </summary>
    bool AbsorbHide(Action hidden)
    {
        if (_dock == DockSide.None || !MainUsable || !Motion.Enabled || !IsVisible || _peek) return false;
        CompleteMorphNow();
        var side = _side == DockSide.None ? _dock : _side;
        var start = CurrentRect();
        var main = MainRect();
        Fx.Absorb(main, side, start);
        _absorbing = true;
        Morph(new[] { new MotionKey(Seam(start, side), 260, new CubicEase { EasingMode = EasingMode.EaseIn }) },
            fadeTo: 0.5, anchor: side, done: () =>
            {
                _absorbing = false;
                Proxy.Hide();
                Hide();
                SetRect(start);   // окно уже скрыто: просто вернуть ему размер (при показе встанет на место у главного)
                ApplyLimits();
                hidden();
            });
        return true;
    }

    /// <summary>Показ пристыкованных заметок: окно выходит из шва главного окна (вторая половина переноса).</summary>
    bool EmergeShow()
    {
        if (_dock == DockSide.None || !MainUsable || !Motion.Enabled || !IsVisible || _morphing) return false;
        var side = _side == DockSide.None ? _dock : _side;
        var dest = CurrentRect();
        Fx.Burst(MainRect(), side, dest, second: true);
        Morph(new[] { new MotionKey(dest, 300, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 }) },
            startRect: Seam(dest, side), fadeFrom: 0.5, anchor: side);
        return true;
    }

    /// <summary>Окно, сжатое в шов у главного окна: ширина (или высота) — 1, длина — 60% по центру.</summary>
    static RectD Seam(RectD r, DockSide side) => side switch
    {
        DockSide.Right => new RectD(r.X, r.Y + r.H * 0.2, 1, r.H * 0.6),
        DockSide.Left => new RectD(r.Right - 1, r.Y + r.H * 0.2, 1, r.H * 0.6),
        DockSide.Bottom => new RectD(r.X + r.W * 0.2, r.Y, r.W * 0.6, 1),
        DockSide.Top => new RectD(r.X + r.W * 0.2, r.Bottom - 1, r.W * 0.6, 1),
        _ => r,
    };

    DockSide _pendingRedock;   // было пристыковано, но главного окна не было на экране — пристыковать, когда появится

    void SaveDockState()
    {
        _state.Dock = _dock != DockSide.None ? _dock : _pendingRedock;
        if (_dock != DockSide.None || _pendingRedock == DockSide.None) _state.Strip = _strip;
        _state.Save(_statePath);
    }

    WindowChrome? _dockedChrome, _stripChrome;

    /// <summary>
    /// Рамка окна. Углы всегда скруглённые. Отдельное окно — с тенью, как обычное в Windows 11; пристыкованное — без тени:
    /// иначе она ложилась тёмной полосой на край главного окна. У полоски к тому же нет
    /// заголовка и рамки для изменения размера: она только разворачивается щелчком.
    /// </summary>
    void ApplyFrame()
    {
        if (_normalChrome == null) return;
        bool docked = _dock != DockSide.None;
        WindowChrome want;
        if (_stripShown)
            want = _stripChrome ??= new WindowChrome
            {
                CaptionHeight = 0, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
            };
        else if (docked)
            want = _dockedChrome ??= new WindowChrome
            {
                CaptionHeight = _normalChrome.CaptionHeight, ResizeBorderThickness = _normalChrome.ResizeBorderThickness,
                GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
            };
        else want = _normalChrome;
        if (!ReferenceEquals(WindowChrome.GetWindowChrome(this), want)) WindowChrome.SetWindowChrome(this, want);
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            int corner = 2;   // скруглённые углы всегда, как у окон Windows 11
            DwmSetWindowAttribute(_hwnd, 33, ref corner, sizeof(int));
        }
        catch { /* Windows 10: углы всегда прямые */ }
    }

    /// <summary>Значок «свернуть в полоску» и точка у заголовка видны только у пристыкованного окна.</summary>
    void UpdateDockUi()
    {
        bool docked = _dock != DockSide.None;
        ApplyFrame();
        StripBtn.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        DockDot.BeginAnimation(OpacityProperty, new DoubleAnimation(docked ? 1 : 0, Ms(160)));
        DockDot.ToolTip = docked ? "Пристыкованы к главному окну" : null;
        // двойная стрелка смотрит в сторону главного окна
        double angle = _side switch { DockSide.Left => 180, DockSide.Top => -90, DockSide.Bottom => 90, _ => 0 };
        StripIcon.RenderTransform = new RotateTransform(angle);
    }

    // ───────────── снимок содержимого ─────────────

    /// <summary>Подменяет содержимое его снимком: при сжатии окна снимок просто растягивается, ничего не перекладывается.</summary>
    bool ShowSnapshot(BitmapSource? use = null)
    {
        var bmp = use ?? Capture();
        if (bmp == null) return false;
        Snap.BeginAnimation(OpacityProperty, null);
        Snap.Source = bmp;
        Snap.Opacity = 1;
        Snap.Visibility = Visibility.Visible;
        Frame.Visibility = Visibility.Hidden;
        return true;
    }

    BitmapSource? Capture()
    {
        double k = WindowFit.PxPerDip();
        int w = (int)Math.Round(Frame.ActualWidth * k), h = (int)Math.Round(Frame.ActualHeight * k);
        if (w < 4 || h < 4) return null;
        try
        {
            var rtb = new RenderTargetBitmap(w, h, 96 * k, 96 * k, PixelFormats.Pbgra32);
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen())
                dc.DrawRectangle(Background, null, new Rect(0, 0, Frame.ActualWidth, Frame.ActualHeight));
            rtb.Render(bg);
            rtb.Render(Frame);
            rtb.Freeze();
            return rtb;
        }
        catch (Exception ex) { AppLog.Write("Заметки: снимок окна не сделан: " + ex.Message); return null; }
    }

    void HideSnapshot()
    {
        Snap.BeginAnimation(OpacityProperty, null);
        Snap.Visibility = Visibility.Collapsed;
        Snap.Source = null;
        Frame.Visibility = Visibility.Visible;
    }

    // ───────────── полоска ─────────────

    void StripBtn_Click(object sender, RoutedEventArgs e) => SetStrip(true);
    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => HideAnimated();

    /// <summary>
    /// Щелчок по полоске: развернуть. Если развёрнутым места нет — выдвинуть «шторкой» поверх главного окна
    /// (задвинется сама, когда уйдёшь из заметок).
    /// </summary>
    void Strip_Click(object sender, MouseButtonEventArgs e) => ExpandStrip();

    /// <summary>Развернуть свёрнутые в полоску заметки (щелчок по полоске, горячая клавиша, кнопка на главном окне).</summary>
    void ExpandStrip()
    {
        if (_dock == DockSide.None || !_stripShown || _animating || _morphing) return;
        _strip = false;
        _autoStrip = false;   // развернули сами — без запаса «от мигания»: хватает места хотя бы на минимум — разворачиваемся на месте
        SaveDockState();
        var main = MainRect();
        var place = NotesDock.Resolve(_dock, _side, main, PortraitW, PortraitH, WideH, false, WorkAreaFor(main));
        if (place.AutoStrip) _peek = true;
        Reposition(animate: true);
        if (_peek) Activate();
    }

    /// <summary>Заметки выдвинуты шторкой, а с них ушли — задвигаем обратно в полоску.</summary>
    void ClosePeek()
    {
        if (!_peek || _dock == DockSide.None) return;
        _peek = false;
        Reposition(animate: true);
    }

    /// <summary>Свернуть в полоску (кнопка) или развернуть.</summary>
    void SetStrip(bool on)
    {
        if (_dock == DockSide.None || on == _strip || _animating || _morphing) return;
        if (on) { FlushContent(); _vm.FlushTitle(); }
        _strip = on;
        _peek = false;
        SaveDockState();
        Reposition(animate: true);
    }

    /// <summary>
    /// Смена «окно ↔ полоска». Сворачивание: заметки сжимаются к главному окну и перетекают в полоску;
    /// разворачивание (и шторка): полоска растягивается от шва и перетекает в заметки.
    /// </summary>
    void ChangeStrip(bool show, RectD target, bool animate)
    {
        if (show) { FlushContent(); _vm.FlushTitle(); }
        if (!animate || !Motion.Enabled || !IsVisible)
        {
            ApplyStripView(show, animate: false);
            SetRect(target);
            ApplyLimits();
            return;
        }
        Morph(new[]
            {
                show
                    ? new MotionKey(target, 240, new CubicEase { EasingMode = EasingMode.EaseInOut })
                    : new MotionKey(target, 300, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }),
            },
            prepare: () => ApplyStripView(show, animate: false), anchor: _side);
    }

    /// <summary>Показать или убрать саму полоску (вертикальную или горизонтальную, со стрелкой «развернуть»).</summary>
    void ApplyStripView(bool on, bool animate)
    {
        _stripShown = on;
        if (!on)
        {
            StripView.BeginAnimation(OpacityProperty, null);
            StripView.Visibility = Visibility.Collapsed;
            StripView.Opacity = 1;
            Body.BeginAnimation(OpacityProperty, null);
            ChromeBar.BeginAnimation(OpacityProperty, null);
            Body.Opacity = 1;
            ChromeBar.Opacity = 1;
            Body.Visibility = Visibility.Visible;
            ChromeBar.Visibility = Visibility.Visible;
            ApplyFrame();
            return;
        }
        ApplyFrame();
        Body.Visibility = Visibility.Collapsed;
        ChromeBar.Visibility = Visibility.Collapsed;
        bool horizontal = NotesDock.IsWide(_side == DockSide.None ? _dock : _side);
        StripContent.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        StripText.LayoutTransform = horizontal ? Transform.Identity : new RotateTransform(-90);
        StripText.Margin = horizontal ? new Thickness(8, 0, 0, 0) : new Thickness(0, 10, 0, 0);
        var side = _side == DockSide.None ? _dock : _side;
        StripArrow.RenderTransform = new RotateTransform(ArrowAngle(side));
        // акцентная кромка со стороны главного окна
        StripEdge.HorizontalAlignment = side switch { DockSide.Right => HorizontalAlignment.Left, DockSide.Left => HorizontalAlignment.Right, _ => HorizontalAlignment.Stretch };
        StripEdge.VerticalAlignment = side switch { DockSide.Bottom => VerticalAlignment.Top, DockSide.Top => VerticalAlignment.Bottom, _ => VerticalAlignment.Stretch };
        StripEdge.Width = horizontal ? double.NaN : 2;
        StripEdge.Height = horizontal ? 2 : double.NaN;
        StripView.Visibility = Visibility.Visible;
        if (animate) Motion.FadeInNow(StripView, dy: 0, ms: 160);
        else { StripView.BeginAnimation(OpacityProperty, null); StripView.Opacity = 1; }
    }

    /// <summary>Стрелка «развернуть» смотрит от главного окна.</summary>
    static double ArrowAngle(DockSide side) => side switch { DockSide.Left => 180, DockSide.Top => -90, DockSide.Bottom => 90, _ => 0 };

    void Strip_MouseEnter(object sender, MouseEventArgs e)
    {
        StripHover.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(120)));
        NudgeArrow(2);
    }

    void Strip_MouseLeave(object sender, MouseEventArgs e)
    {
        StripHover.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(180)));
        NudgeArrow(0);
    }

    /// <summary>При наведении стрелка чуть сдвигается в сторону, куда окно развернётся.</summary>
    void NudgeArrow(double by)
    {
        var side = _side == DockSide.None ? _dock : _side;
        double ux = side == DockSide.Right ? 1 : side == DockSide.Left ? -1 : 0;
        double uy = side == DockSide.Bottom ? 1 : side == DockSide.Top ? -1 : 0;
        double from = by == 0 ? 2 : 0;
        var move = new TranslateTransform(ux * from, uy * from);
        var g = new TransformGroup();
        g.Children.Add(new RotateTransform(ArrowAngle(side)));
        g.Children.Add(move);
        StripArrow.RenderTransform = g;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(ux * from, ux * by, Ms(160)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(uy * from, uy * by, Ms(160)) { EasingFunction = ease });
    }

    // ───────────── горизонтальная раскладка ─────────────

    /// <summary>Сверху и снизу — список слева, заметка справа; сбоку и свободно — экраны сменяют друг друга.</summary>
    /// <summary>
    /// Горизонтальные заметки невысокие: шапка редактора сжимается в одну строку — название встаёт между кнопками
    /// вместо отдельной крупной строки, строка «изменено …» прячется. Под сам текст остаётся почти вся высота.
    /// </summary>
    void CompactEditor(bool on)
    {
        Grid.SetRow(TitleRow, on ? 0 : 1);
        TitleRow.Margin = on ? new Thickness(6, 0, 170, 0) : new Thickness(8, 6, 8, 0);   // справа — «Сохранено» и кнопки
        TitleRow.VerticalAlignment = on ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        double size = on ? 16 : 22;
        TitleBox.FontSize = size;
        TitleHint.FontSize = size;
        TitleBox.TextWrapping = on ? TextWrapping.NoWrap : TextWrapping.Wrap;
        InfoLine.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        EditorTop.Margin = on ? new Thickness(0, 2, 0, 4) : new Thickness(0);
    }

    void SetWide(bool on, bool animate)
    {
        if (on == _wide) return;
        _wide = on;
        void Apply()
        {
            if (on)
            {
                ListCol.Width = new GridLength(300);
                SplitCol.Width = new GridLength(1);
                EditCol.Width = new GridLength(1, GridUnitType.Star);
                Grid.SetColumn(EditorScreen, 2);
                ListScreen.Visibility = Visibility.Visible;
                foreach (var g in new FrameworkElement[] { ListScreen, EditorScreen }) { g.BeginAnimation(OpacityProperty, null); g.Opacity = 1; g.RenderTransform = null; }
                EditorScreen.Visibility = _vm.IsEditorOpen ? Visibility.Visible : Visibility.Collapsed;
                EditorPlaceholder.Visibility = _vm.IsEditorOpen ? Visibility.Collapsed : Visibility.Visible;
                BackBtn.Visibility = Visibility.Collapsed;
                CompactEditor(true);
            }
            else
            {
                ListCol.Width = new GridLength(1, GridUnitType.Star);
                SplitCol.Width = new GridLength(0);
                EditCol.Width = new GridLength(0);
                Grid.SetColumn(EditorScreen, 0);
                EditorPlaceholder.Visibility = Visibility.Collapsed;
                BackBtn.Visibility = Visibility.Visible;
                CompactEditor(false);
                ListScreen.Visibility = _vm.IsEditorOpen ? Visibility.Collapsed : Visibility.Visible;
                EditorScreen.Visibility = _vm.IsEditorOpen ? Visibility.Visible : Visibility.Collapsed;
            }
            ApplyLimits();
        }
        if (!animate || !Motion.Enabled) { Apply(); return; }
        // смена раскладки — короткое затухание, чтобы перестановка не «прыгала»
        var fade = new DoubleAnimation(0, Ms(90));
        fade.Completed += (_, _) =>
        {
            Apply();
            Body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        };
        Body.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Ограничения размера: свободное — книжное; пристыкованное задаёт размер само; полоска и анимации — без ограничений.</summary>
    void ApplyLimits()
    {
        if (_animating || _stripShown || _dock != DockSide.None)
        {
            MinWidth = 0; MinHeight = 0; MaxWidth = double.PositiveInfinity; MaxHeight = double.PositiveInfinity;
            return;
        }
        MinWidth = NotesLayout.MinWidth;
        MinHeight = NotesLayout.MinHeight;
        MaxHeight = double.PositiveInfinity;
        MaxWidth = NotesLayout.MaxWidthFor(ActualHeight > 0 ? ActualHeight : PortraitH);
    }

    // ───────────── положение окна ─────────────

    RectD CurrentRect()
    {
        if (_hwnd != IntPtr.Zero && GetWindowRect(_hwnd, out var r)) return FromPx(r);
        return new RectD(Left, Top, ActualWidth, ActualHeight);
    }

    static RectD FromPx(RECT r)
    {
        double k = WindowFit.PxPerDip();
        return new RectD(r.Left / k, r.Top / k, (r.Right - r.Left) / k, (r.Bottom - r.Top) / k);
    }

    void SetRect(RectD r)
    {
        if (_hwnd == IntPtr.Zero || !IsVisible)
        {
            Left = r.X; Top = r.Y; Width = Math.Max(1, r.W); Height = Math.Max(1, r.H);
            return;
        }
        double k = WindowFit.PxPerDip();
        SetWindowPos(_hwnd, IntPtr.Zero, (int)Math.Round(r.X * k), (int)Math.Round(r.Y * k),
            Math.Max(1, (int)Math.Round(r.W * k)), Math.Max(1, (int)Math.Round(r.H * k)), SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    /// <summary>Плавно переставить окно: положение и размер — каждый со своим сглаживанием, по кадрам экрана.</summary>
    void AnimateRect(RectD from, RectD to, double ms, IEasingFunction posEase, IEasingFunction sizeEase, Action? done)
    {
        StopRectAnim();
        if (!Motion.Enabled || !IsVisible)
        {
            SetRect(to);
            done?.Invoke();
            return;
        }
        _animating = true;
        ApplyLimits();
        var sw = Stopwatch.StartNew();
        double dur = Math.Max(1, ms * Motion.Factor);
        static double Lerp(double a, double b, double t) => a + (b - a) * t;
        _frame = (_, _) =>
        {
            double t = Math.Min(1, sw.Elapsed.TotalMilliseconds / dur);
            double pe = posEase.Ease(t), se = sizeEase.Ease(t);
            SetRect(new RectD(Lerp(from.X, to.X, pe), Lerp(from.Y, to.Y, pe), Math.Max(1, Lerp(from.W, to.W, se)), Math.Max(1, Lerp(from.H, to.H, se))));
            if (t < 1) return;
            StopRectAnim();
            done?.Invoke();
        };
        CompositionTarget.Rendering += _frame;
    }

    void StopRectAnim()
    {
        if (_frame != null) CompositionTarget.Rendering -= _frame;
        _frame = null;
        if (_animating) { _animating = false; ApplyLimits(); }
    }

    // ───────────── Win32 ─────────────

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

    const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;

    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
