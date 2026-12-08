using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>Точка пути перехода: куда, за сколько и с каким сглаживанием.</summary>
sealed record MotionKey(RectD Rect, double Ms, IEasingFunction Ease);

/// <summary>
/// «Двойник» окна заметок на время перехода. Это «рамка», которая плавно меняет место и размер, а внутри неё —
/// снимки окна в натуральную величину (не растягиваются): старый вид гаснет, новый проявляется. При сворачивании
/// и переносе снимок привязан к дальнему от главного окна краю — содержимое уезжает в шов, как через щель,
/// и выезжает из него с другой стороны. В конце новый снимок совпадает с настоящим окном пиксель в пиксель,
/// а сам двойник после подмены ещё мгновение плавно гаснет поверх окна — подмены не видно.
/// Рисуется по кадрам экрана; мышь и фокус не забирает.
/// </summary>
sealed class MotionProxy
{
    readonly Window _w;
    readonly Canvas _canvas;
    readonly Border _back;
    readonly Image _a, _b;
    readonly RectangleGeometry _clip = new();
    static readonly double CornerRadius = Environment.OSVersion.Version.Build >= 22000 ? 8 : 0;
    readonly Stopwatch _clock = new();
    EventHandler? _frame;
    int _token;

    RectD _region, _start, _sizeA, _sizeB;
    IReadOnlyList<MotionKey> _keys = Array.Empty<MotionKey>();
    double[] _ends = Array.Empty<double>();
    DockSide _anchor;
    double _fadeFrom, _fadeTo;
    bool _cross;
    int _atKey;
    Action? _onKey, _done;

    public MotionProxy()
    {
        _canvas = new Canvas { ClipToBounds = true };
        _back = new Border();
        _back.SetResourceReference(Border.BackgroundProperty, "BgBrush");
        _a = new Image { Stretch = Stretch.None, SnapsToDevicePixels = true };
        _b = new Image { Stretch = Stretch.None, SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(_a, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_b, BitmapScalingMode.HighQuality);
        var layer = new Canvas { Clip = _clip };
        layer.Children.Add(_back);
        layer.Children.Add(_a);
        layer.Children.Add(_b);
        _canvas.Children.Add(layer);
        _w = FxHost.MakeWindow(_canvas);
    }

    /// <summary>
    /// Провести «рамку» из <paramref name="from"/> по точкам <paramref name="keys"/>. Внутри — <paramref name="startImg"/>
    /// (размера <paramref name="startSize"/>), по пути переливающийся в <paramref name="endImg"/> (размера последней точки).
    /// <paramref name="anchor"/> — сторона главного окна: снимок прижат к противоположному краю рамки (None — к левому верхнему).
    /// </summary>
    public void Play(Window owner, BitmapSource? startImg, RectD startSize, BitmapSource? endImg, RectD from, IReadOnlyList<MotionKey> keys,
                     DockSide anchor, double fadeFrom, double fadeTo, int atKey, Action? onKey, Action done)
    {
        Stop();
        _token++;
        if (startImg == null) { startImg = endImg; startSize = keys[^1].Rect; }
        endImg ??= startImg;
        _keys = keys;
        _start = from;
        _anchor = anchor;
        _fadeFrom = fadeFrom;
        _fadeTo = fadeTo;
        _atKey = atKey;
        _onKey = onKey;
        _done = done;
        _sizeA = startSize;
        _sizeB = keys[^1].Rect;
        _cross = !ReferenceEquals(startImg, endImg);
        _ends = new double[keys.Count];
        double time = 0;
        for (int i = 0; i < keys.Count; i++) { time += Math.Max(1, keys[i].Ms * Motion.Factor); _ends[i] = time; }

        // окно двойника охватывает весь путь (с запасом на отскок)
        double l = from.X, t = from.Y, r = from.Right, b = from.Bottom;
        foreach (var k in keys) { l = Math.Min(l, k.Rect.X); t = Math.Min(t, k.Rect.Y); r = Math.Max(r, k.Rect.Right); b = Math.Max(b, k.Rect.Bottom); }
        _region = new RectD(l - 24, t - 24, r - l + 48, b - t + 48);
        FxHost.Place(_w, _region);
        _canvas.Width = _region.W;
        _canvas.Height = _region.H;

        _a.Source = startImg;
        _b.Source = endImg;
        _a.Width = _sizeA.W; _a.Height = _sizeA.H;
        _b.Width = _sizeB.W; _b.Height = _sizeB.H;
        _a.Visibility = startImg == null ? Visibility.Collapsed : Visibility.Visible;
        _b.Visibility = endImg == null || !_cross ? Visibility.Collapsed : Visibility.Visible;

        _w.BeginAnimation(UIElement.OpacityProperty, null);
        _w.Opacity = 1;
        Apply(0);
        if (!_w.IsVisible)
        {
            try { _w.Owner = owner; } catch (InvalidOperationException) { }
            _w.Show();
        }
        // над заметками и главным окном (в их группе), но не поверх всех программ
        var h = new WindowInteropHelper(_w).Handle;
        if (h != IntPtr.Zero) SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);

        _clock.Restart();
        _frame = (_, _) => Tick();
        CompositionTarget.Rendering += _frame;
    }

    void Tick()
    {
        double ms = _clock.Elapsed.TotalMilliseconds;
        double total = _ends[^1];
        if (_onKey != null && _atKey >= 0 && ms >= _ends[_atKey]) { var k = _onKey; _onKey = null; k(); }
        Apply(Math.Min(ms, total));
        if (ms < total) return;
        StopFrames();
        var d = _done;
        _done = null;
        d?.Invoke();
    }

    /// <summary>Положение рамки и снимков в момент <paramref name="ms"/>.</summary>
    void Apply(double ms)
    {
        // текущий отрезок пути и его сглаживание
        RectD prev = _start, rect = _start;
        double segStart = 0;
        for (int i = 0; i < _keys.Count; i++)
        {
            if (ms <= _ends[i] || i == _keys.Count - 1)
            {
                double len = _ends[i] - segStart;
                double p = len <= 0 ? 1 : Math.Clamp((ms - segStart) / len, 0, 1);
                double e = _keys[i].Ease.Ease(p);
                var to = _keys[i].Rect;
                rect = new RectD(Lerp(prev.X, to.X, e), Lerp(prev.Y, to.Y, e), Math.Max(0, Lerp(prev.W, to.W, e)), Math.Max(0, Lerp(prev.H, to.H, e)));
                break;
            }
            prev = _keys[i].Rect;
            segStart = _ends[i];
        }
        double total = _ends.Length == 0 ? 1 : _ends[^1];
        double tAll = Math.Clamp(ms / total, 0, 1);

        // рамка (в координатах окна двойника)
        var local = new Rect(rect.X - _region.X, rect.Y - _region.Y, rect.W, rect.H);
        _clip.Rect = local;
        // углы как у настоящего окна (Windows 11 скругляет на 8): на всём пути, без резкой смены в конце;
        // у совсем узкого (шов, полоска) — не больше половины толщины
        double rad = Math.Max(0, Math.Min(CornerRadius, Math.Min(local.Width, local.Height) / 2));
        _clip.RadiusX = rad;
        _clip.RadiusY = rad;
        Canvas.SetLeft(_back, local.X); Canvas.SetTop(_back, local.Y);
        _back.Width = local.Width; _back.Height = local.Height;
        Place(_a, _sizeA, local);
        Place(_b, _sizeB, local);

        // прозрачность: общий «вдох» и перелив старого вида в новый посередине пути
        double fade = Lerp(_fadeFrom, _fadeTo, tAll);
        if (_cross)
        {
            double x = Math.Clamp((tAll - 0.15) / 0.6, 0, 1);
            x = x * x * (3 - 2 * x);
            _a.Opacity = fade * (1 - x);
            _b.Opacity = fade * x;
        }
        else _a.Opacity = fade;
        _back.Opacity = fade;
    }

    /// <summary>Снимок в рамке: прижат к дальнему от главного окна краю, поперёк — по центру; без стороны — к левому верхнему углу.</summary>
    void Place(Image img, RectD size, Rect frame)
    {
        double x = frame.X, y = frame.Y;
        switch (_anchor)
        {
            case DockSide.Right: x = frame.Right - size.W; y = frame.Y + (frame.Height - size.H) / 2; break;
            case DockSide.Left: x = frame.X; y = frame.Y + (frame.Height - size.H) / 2; break;
            case DockSide.Bottom: y = frame.Bottom - size.H; x = frame.X + (frame.Width - size.W) / 2; break;
            case DockSide.Top: y = frame.Y; x = frame.X + (frame.Width - size.W) / 2; break;
        }
        Canvas.SetLeft(img, x);
        Canvas.SetTop(img, y);
    }

    static double Lerp(double a, double b, double t) => a + (b - a) * t;

    void StopFrames()
    {
        if (_frame != null) CompositionTarget.Rendering -= _frame;
        _frame = null;
        _clock.Stop();
    }

    /// <summary>Остановить на месте (переход прерван).</summary>
    public void Stop()
    {
        StopFrames();
        var k = _onKey;
        _onKey = null;
        k?.Invoke();
        _done = null;
    }

    /// <summary>Настоящее окно уже на месте под двойником: двойник мягко гаснет поверх него.</summary>
    public void FadeOutAndHide()
    {
        Stop();
        if (!_w.IsVisible) return;
        if (!Motion.Enabled) { _w.Hide(); return; }
        int token = ++_token;
        var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120 * Motion.Factor)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        a.Completed += (_, _) =>
        {
            if (token != _token) return;
            _w.Hide();
            _w.BeginAnimation(UIElement.OpacityProperty, null);
            _w.Opacity = 1;
        };
        _w.BeginAnimation(UIElement.OpacityProperty, a);
    }

    public void Hide()
    {
        Stop();
        _token++;
        _w.BeginAnimation(UIElement.OpacityProperty, null);
        _w.Opacity = 1;
        _w.Hide();
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
