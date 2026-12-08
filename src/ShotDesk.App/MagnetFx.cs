using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>
/// Видимое «поле магнита»: от точки на краю главного окна напротив заметок расходятся дуги-волны, как от источника;
/// натяжение и вспышка шва, втягивание и выход при переносе, пунктирный контур места.
/// Всё рисуется в прозрачных окнах, которые встают сразу над главным окном: волны уходят под заметки
/// и прячутся вместе с главным окном, если его закрыло другое окно. Мышь и фокус они не забирают.
/// </summary>
sealed class MagnetFx
{
    readonly FxHost _a = new(), _b = new();
    readonly Window _ghost;
    bool _ghostOn;

    /// <summary>Главное окно: эффекты встают сразу над ним.</summary>
    public IntPtr MainHwnd { get; set; }

    public MagnetFx()
    {
        var shape = new Rectangle
        {
            RadiusX = 10, RadiusY = 10, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 5, 4 },
            StrokeDashCap = PenLineCap.Round, Margin = new Thickness(1),
        };
        shape.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        var fill = new Rectangle { RadiusX = 10, RadiusY = 10, Opacity = 0.08, Margin = new Thickness(1) };
        fill.SetResourceReference(Shape.FillProperty, "AccentBrush");
        var g = new System.Windows.Controls.Grid();
        g.Children.Add(fill);
        g.Children.Add(shape);
        _ghost = FxHost.MakeWindow(g);
    }

    /// <summary>Заметки рядом с краем: волны тем ярче, чем ближе; <paramref name="armed"/> — уже в зоне захвата.</summary>
    public void Field(RectD main, DockSide side, RectD notes, double distance, double intensity, bool armed)
    {
        _a.Show(main, side, notes, Math.Clamp(distance + 10, 60, 200), MainHwnd);
        _a.Waves.Field(Math.Clamp(intensity, 0, 1), armed);
    }

    public void FieldOff() => _a.Waves.FadeOut();

    /// <summary>Пристыкованные заметки тянут: шов разгорается от натяжения (0…1).</summary>
    public void Tension(RectD main, DockSide side, RectD notes, double fraction)
    {
        _a.Show(main, side, notes, 60, MainHwnd);
        _a.Waves.Tension(Math.Clamp(fraction, 0, 1));
    }

    public void TensionOff() => _a.Waves.FadeOut();

    /// <summary>Отпустили у края: волны стягиваются к шву вслед за окном.</summary>
    public void Pull(RectD main, DockSide side, RectD notes)
    {
        _a.Show(main, side, notes, Math.Max(_a.Depth, 110), MainHwnd);
        _a.Waves.Play(MagnetWaves.Mode.Pull, 210);
    }

    /// <summary>Окно коснулось главного: шов вспыхивает, от него расходится короткое кольцо.</summary>
    public void Impact(RectD main, DockSide side, RectD notes)
    {
        _a.Show(main, side, notes, 80, MainHwnd);
        _a.Waves.Play(MagnetWaves.Mode.Impact, 520);
    }

    /// <summary>Отрыв или выход после переноса: волны расходятся от шва.</summary>
    public void Burst(RectD main, DockSide side, RectD notes, bool second)
    {
        var h = second ? _b : _a;
        h.Show(main, side, notes, 150, MainHwnd);
        h.Waves.Play(MagnetWaves.Mode.Burst, 560);
    }

    /// <summary>Перенос: окно «втягивается» в главное — волны сходятся в шов.</summary>
    public void Absorb(RectD main, DockSide side, RectD notes)
    {
        _a.Show(main, side, notes, 150, MainHwnd);
        _a.Waves.Play(MagnetWaves.Mode.Absorb, 260);
    }

    /// <summary>Пунктирный контур «окно встанет сюда»; <paramref name="otherSide"/> — встанет у противоположного края (там места нет).</summary>
    public void Ghost(RectD where, bool otherSide)
    {
        FxHost.Place(_ghost, where);
        if (!_ghost.IsVisible) { _ghost.Opacity = 0; _ghost.Show(); }
        FxHost.AboveMain(_ghost, MainHwnd);
        _ghost.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(otherSide ? 0.6 : 1, FxHost.Ms(140)));
        _ghostOn = true;
    }

    public void GhostOff()
    {
        if (!_ghostOn) return;
        _ghostOn = false;
        var a = new DoubleAnimation(0, FxHost.Ms(120));
        a.Completed += (_, _) => { if (!_ghostOn) _ghost.Hide(); };
        _ghost.BeginAnimation(UIElement.OpacityProperty, a);
    }
}

/// <summary>Прозрачное окно у края главного окна (напротив заметок), в котором рисуются волны.</summary>
sealed class FxHost
{
    public readonly MagnetWaves Waves = new();
    readonly Window _w;
    public double Depth { get; private set; } = 120;
    /// <summary>Окно заходит на главное на эту величину, чтобы свечение шва ложилось и на его край.</summary>
    public const double Inset = 8;

    public FxHost()
    {
        _w = MakeWindow(Waves);
        Waves.Stopped += () => _w.Hide();
    }

    /// <summary>
    /// Встать у стороны <paramref name="side"/> главного окна: источник волн — точка шва напротив середины заметок,
    /// окно — квадрат вокруг неё на глубину <paramref name="depth"/>.
    /// </summary>
    public void Show(RectD main, DockSide side, RectD notes, double depth, IntPtr mainHwnd)
    {
        if (side == DockSide.None || !Motion.Enabled) return;
        Depth = depth;
        bool vertical = side is DockSide.Left or DockSide.Right;
        // точка источника вдоль края: середина той части заметок, что напротив главного окна
        double lo = vertical ? Math.Max(main.Y, notes.Y) : Math.Max(main.X, notes.X);
        double hi = vertical ? Math.Min(main.Bottom, notes.Bottom) : Math.Min(main.Right, notes.Right);
        double focus = hi > lo ? (lo + hi) / 2 : (vertical ? main.Y + main.H / 2 : main.X + main.W / 2);
        double span = Math.Clamp(depth * 1.25 + 40, 90, 320);
        Waves.Side = side;
        Waves.Depth = depth;
        Waves.Span = span;
        double reach = depth + Inset + 30;
        Place(_w, side switch
        {
            DockSide.Right => new RectD(main.Right - Inset, focus - span, reach, span * 2),
            DockSide.Left => new RectD(main.X - reach + Inset, focus - span, reach, span * 2),
            DockSide.Bottom => new RectD(focus - span, main.Bottom - Inset, span * 2, reach),
            _ => new RectD(focus - span, main.Y - reach + Inset, span * 2, reach),
        });
        if (!_w.IsVisible) _w.Show();
        AboveMain(_w, mainHwnd);
    }

    public static Window MakeWindow(UIElement content)
    {
        var w = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ShowActivated = false, Focusable = false, IsHitTestVisible = false,
            ResizeMode = ResizeMode.NoResize, Content = content, Width = 10, Height = 10, Left = -10000, Top = -10000,
        };
        w.SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(w).Handle;
            const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
            SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        };
        return w;
    }

    /// <summary>Поставить окно эффекта сразу над главным: ниже заметок и ниже всего, что закрывает главное окно.</summary>
    public static void AboveMain(Window w, IntPtr main)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero || main == IntPtr.Zero) return;
        var prev = GetWindow(main, 3);   // GW_HWNDPREV: окно прямо над главным
        if (prev == h) return;
        const uint flags = 0x0001 | 0x0002 | 0x0010;   // без смены размера и места, без активации
        SetWindowPos(h, prev == IntPtr.Zero ? IntPtr.Zero : prev, 0, 0, 0, 0, flags);
    }

    public static void Place(Window w, RectD r)
    {
        w.Left = r.X; w.Top = r.Y;
        w.Width = Math.Max(1, r.W); w.Height = Math.Max(1, r.H);
    }

    public static Duration Ms(double ms) => TimeSpan.FromMilliseconds(Math.Max(1, ms * Motion.Factor));

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

/// <summary>
/// Шов и волны. Шов — светящийся отрезок посередине зазора напротив заметок; волны — дуги окружностей
/// с центром чуть внутри главного окна, расходящиеся от шва (как круги от источника). Рисуются по кадрам экрана.
/// </summary>
sealed class MagnetWaves : FrameworkElement
{
    public enum Mode { Off, Field, Tension, Pull, Impact, Burst, Absorb }

    public DockSide Side { get; set; } = DockSide.Right;
    public double Depth { get; set; } = 120;
    /// <summary>Половина длины окна вдоль края; источник — посередине.</summary>
    public double Span { get; set; } = 150;
    public event Action? Stopped;

    Mode _mode;
    double _intensity, _tension, _t0, _dur, _level, _levelTarget = 1;
    bool _armed, _hooked;
    Action? _done;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double Now => _clock.Elapsed.TotalMilliseconds;

    public MagnetWaves() { IsHitTestVisible = false; }

    public void Field(double intensity, bool armed)
    {
        if (_mode != Mode.Field) { _mode = Mode.Field; _t0 = Now; }
        _intensity = intensity;
        _armed = armed;
        _levelTarget = 1;
        Hook();
    }

    public void Tension(double f)
    {
        if (_mode != Mode.Tension) { _mode = Mode.Tension; _t0 = Now; }
        _tension = f;
        _levelTarget = 1;
        Hook();
    }

    /// <summary>Разовый эффект заданной длины; по окончании гаснет сам.</summary>
    public void Play(Mode m, double ms, Action? done = null)
    {
        if (!Motion.Enabled) { done?.Invoke(); return; }
        _mode = m;
        _t0 = Now;
        _dur = Math.Max(1, ms * Motion.Factor);
        _done = done;
        _level = 1;
        _levelTarget = 1;
        Hook();
    }

    public void FadeOut()
    {
        if (!_hooked) return;
        _levelTarget = 0;
    }

    void Hook()
    {
        if (!Motion.Enabled || _hooked) return;
        _hooked = true;
        CompositionTarget.Rendering += Tick;
    }

    bool Timed => _mode is Mode.Pull or Mode.Impact or Mode.Burst or Mode.Absorb;

    void Tick(object? sender, EventArgs e)
    {
        _level += (_levelTarget - _level) * (_levelTarget > _level ? 0.25 : 0.16);
        if (Timed && Now - _t0 >= _dur)
        {
            var d = _done;
            _done = null;
            _mode = Mode.Off;
            _level = 0;
            d?.Invoke();
        }
        if (_levelTarget == 0 && _level < 0.02) { _mode = Mode.Off; _level = 0; }
        InvalidateVisual();
        if (_mode == Mode.Off && _level <= 0.001)
        {
            CompositionTarget.Rendering -= Tick;
            _hooked = false;
            Stopped?.Invoke();
        }
    }

    static double EaseIn(double x) => x * x * x;
    static double EaseOut(double x) => 1 - Math.Pow(1 - x, 3);

    protected override void OnRender(DrawingContext dc)
    {
        if (_mode == Mode.Off) return;
        var size = RenderSize;
        // локальные координаты: u — от главного окна наружу, a — вдоль края (источник в a = Span)
        Point P(double u, double a) => Side switch
        {
            DockSide.Right => new Point(u, a),
            DockSide.Left => new Point(size.Width - u, a),
            DockSide.Bottom => new Point(a, u),
            _ => new Point(a, size.Height - u),
        };
        double seamU = FxHost.Inset + NotesDock.Gap / 2;
        double t = Now - _t0;
        double p = Timed ? Math.Clamp(t / _dur, 0, 1) : 0;
        var color = (Application.Current?.TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Colors.SeaGreen;

        double seam = 0, seamLen = 0.55;
        Span<(double R, double A)> waves = stackalloc (double, double)[4];
        int count = 0;
        switch (_mode)
        {
            case Mode.Field:
                seam = 0.25 + 0.45 * _intensity + (_armed ? 0.3 : 0);
                seamLen = 0.35 + 0.3 * _intensity;
                for (int i = 0; i < 3; i++)
                {
                    double ph = (t / (_armed ? 820.0 : 1200.0) + i / 3.0) % 1;
                    waves[count++] = (ph * Depth, (0.35 + 0.65 * _intensity) * Math.Sin(Math.PI * ph) * (_armed ? 1 : 0.8));
                }
                break;
            case Mode.Tension:
                seam = 0.35 + 0.65 * _tension;
                seamLen = 0.45 + 0.25 * _tension;
                waves[count++] = (4 + 10 * _tension, 0.7 * _tension);
                break;
            case Mode.Pull:
            case Mode.Absorb:
                seam = _mode == Mode.Pull ? 0.5 + 0.5 * p : Math.Sin(Math.PI * p);
                seamLen = 0.6;
                for (int i = 0; i < 3; i++)
                {
                    double q = Math.Clamp(p * 1.45 - i * 0.22, 0, 1);
                    if (q <= 0) continue;
                    waves[count++] = (Depth * (1 - EaseIn(q)), 0.9 * Math.Sin(Math.PI * Math.Min(1, q * 0.95 + 0.05)));
                }
                break;
            case Mode.Impact:
                seam = 1 - EaseOut(p) * 0.95;
                seamLen = 0.7;
                waves[count++] = (EaseOut(p) * 46, (1 - p) * 0.95);
                waves[count++] = (EaseOut(Math.Max(0, p - 0.15)) * 70, (1 - p) * 0.5);
                break;
            case Mode.Burst:
                seam = 0.9 * (1 - p);
                seamLen = 0.6;
                for (int i = 0; i < 3; i++)
                {
                    double q = Math.Clamp(p * 1.5 - i * 0.25, 0, 1);
                    if (q <= 0) continue;
                    waves[count++] = (EaseOut(q) * Depth, (1 - q) * 0.9);
                }
                break;
        }

        // шов: мягкое свечение, гаснущее к концам (три линии разной толщины)
        seam = Math.Clamp(seam * _level, 0, 1);
        double half = Span * seamLen;
        if (seam > 0.01)
        {
            foreach (var (width, alpha) in new[] { (14.0, 0.08), (7.0, 0.18), (2.2, 0.95) })
            {
                var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = P(seamU, Span - half), EndPoint = P(seamU, Span + half) };
                var c = Color.FromArgb((byte)(255 * alpha * seam), color.R, color.G, color.B);
                var clear = Color.FromArgb(0, color.R, color.G, color.B);
                brush.GradientStops.Add(new GradientStop(clear, 0));
                brush.GradientStops.Add(new GradientStop(c, 0.3));
                brush.GradientStops.Add(new GradientStop(c, 0.7));
                brush.GradientStops.Add(new GradientStop(clear, 1));
                var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawLine(pen, P(seamU, Span - half), P(seamU, Span + half));
            }
        }

        // волны: дуги окружностей с центром чуть внутри главного окна; чем дальше, тем шире и бледнее
        const double centerIn = 26;
        for (int i = 0; i < count; i++)
        {
            var (travel, a) = waves[i];
            a = Math.Clamp(a * _level, 0, 1);
            if (a < 0.01 || travel < 1) continue;
            double r = travel + centerIn;
            double ang = Math.Clamp(58 - travel * 0.06, 34, 58) * Math.PI / 180;
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                const int steps = 18;
                for (int k = 0; k <= steps; k++)
                {
                    double th = -ang + 2 * ang * k / steps;
                    var pt = P(seamU - centerIn + r * Math.Cos(th), Span + r * Math.Sin(th));
                    if (k == 0) g.BeginFigure(pt, false, false); else g.LineTo(pt, true, true);
                }
            }
            geo.Freeze();
            var glow = new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * 0.16 * a), color.R, color.G, color.B)), 8)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            var line = new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * 0.9 * a), color.R, color.G, color.B)), 2)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(null, glow, geo);
            dc.DrawGeometry(null, line, geo);
        }
    }
}
