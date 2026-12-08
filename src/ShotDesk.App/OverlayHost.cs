using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shapes;
using System.Windows.Media;
using System.Windows.Threading;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>
/// Общая основа окон поверх игры (карточки и плашка): без рамки, не берёт фокус, не показывается в Alt+Tab и на панели задач,
/// по умолчанию пропускает клики в игру. Стили окна и подъём наверх лежат здесь, чтобы не дублироваться.
/// </summary>
public static class OverlayNative
{
    const int GwlExStyle = -20;
    const int WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;
    static readonly IntPtr HwndTopmost = new(-1);
    const uint SwpNoSize = 0x1, SwpNoMove = 0x2, SwpNoActivate = 0x10, SwpShowWindow = 0x40;

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int index, int value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    /// <summary>Задаёт общие свойства окна поверх игры (до показа).</summary>
    public static void Configure(Window w)
    {
        w.WindowStyle = WindowStyle.None;
        w.AllowsTransparency = true;
        w.Background = Brushes.Transparent;
        w.Topmost = true;
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.Focusable = false;
        w.ResizeMode = ResizeMode.NoResize;
        w.SizeToContent = SizeToContent.WidthAndHeight;
    }

    /// <summary>Стили окна: не активируется, служебное (вне Alt+Tab); clickThrough — клики идут в игру.</summary>
    public static void ApplyStyles(Window w, bool clickThrough)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero) return;
        var style = GetWindowLong(h, GwlExStyle) | WsExNoActivate | WsExToolWindow;
        style = clickThrough ? style | WsExTransparent : style & ~WsExTransparent;
        SetWindowLong(h, GwlExStyle, style);
    }

    /// <summary>Поднимает окно над игрой, не отбирая фокус.</summary>
    public static void RaiseTopmost(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h != IntPtr.Zero) SetWindowPos(h, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
    }
}

/// <summary>Окно напоминаний поверх игры: не берёт фокус и не перехватывает клики.</summary>
public sealed class OverlayWindow : Window
{

    public StackPanel Stack { get; } = new() { Width = 368 };

    public OverlayWindow()
    {
        OverlayNative.Configure(this);
        Content = Stack;
        SourceInitialized += (_, _) => OverlayNative.ApplyStyles(this, clickThrough: true);
        SizeChanged += (_, _) => Reposition();
    }

    /// <summary>Рабочая область экрана, где показываются карточки (в единицах WPF). По умолчанию основной экран.</summary>
    public Func<Rect>? AreaProvider { get; set; }
    Rect _area = SystemParameters.WorkArea;

    void Reposition()
    {
        var area = _area;
        Left = area.Right - ActualWidth - 8;
        Top = area.Top + 8;
    }

    public void ShowNoActivate()
    {
        try { _area = AreaProvider?.Invoke() ?? SystemParameters.WorkArea; }
        catch { _area = SystemParameters.WorkArea; }
        if (!IsVisible) Show();
        Reposition();
        // Окно игры (или другое окно «поверх всех») могло встать выше карточек: поднимаем окно карточек заново, не отбирая фокус у игры.
        try { OverlayNative.RaiseTopmost(this); }
        catch (Exception ex) { AppLog.Write("Карточки: не удалось поднять окно: " + ex.Message); }
    }
}

public sealed class OverlayHost
{
    readonly Settings _s;
    OverlayWindow? _window;
    readonly Dictionary<string, FrameworkElement> _cards = new();
    readonly Dictionary<string, DispatcherTimer> _timers = new();

    /// <summary>Больше карточек одновременно не показывается: самые старые убираются.</summary>
    public const int MaxCards = 5;

    /// <summary>Экран, на котором идёт игра (карточки показываются там, где вы их увидите). null — основной.</summary>
    public Func<Rect>? AreaProvider { get => _areaProvider; set { _areaProvider = value; if (_window != null) _window.AreaProvider = value; } }
    Func<Rect>? _areaProvider;

    /// <summary>Режим «Не мешать»: пока true, звуки и карточки не показываются (тестовые карточки — показываются).</summary>
    public Func<bool>? Quiet { get; set; }

    /// <summary>Игра сейчас в фокусе (для тихого режима в игре).</summary>
    public Func<bool>? GameFocused { get; set; }

    public OverlayHost(Settings s) { _s = s; }

    /// <summary>Набор карточек изменился (показана или убрана): плашка поверх игры подстраивает место, чтобы не налезать на них.</summary>
    public Action? CardsChanged { get; set; }
    void NotifyCardsChanged() =>
        Application.Current?.Dispatcher.BeginInvoke(new Action(() => { try { CardsChanged?.Invoke(); } catch (Exception ex) { AppLog.Write("Карточки: обновление плашки: " + ex.Message); } }), DispatcherPriority.Loaded);

    /// <summary>Где сейчас стоят карточки (null — не показаны): плашка не должна на них налезать.</summary>
    public Rect? VisibleBounds => _window is { IsVisible: true } w && w.Stack.Children.Count > 0 && w.ActualWidth > 0
        ? new Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight) : null;

    public void Show(Reminder r, TimeSpan? ttl)
    {
        if (Quiet?.Invoke() == true && !r.Key.StartsWith("test:", StringComparison.Ordinal)) return;
        // Звук и карточка включаются независимо: можно оставить только звук или только карточку.
        var mutedInGame = _s.MuteSoundInGame && GameFocused?.Invoke() == true;
        if (r.Sound && _s.SoundEnabled && !mutedInGame && SoundBank.For(r.Kind, _s) is { } snd) SoundBank.Play(snd, _s.SoundVolume);
        if (!_s.CardFor(SoundEvents.For(r.Kind))) return;
        try { ShowCard(r, ttl); }
        catch (Exception ex)
        {
            // Звук уже сыграл; без записи в журнал пропавшую карточку не найти (например, когда окно спрятано в трей).
            AppLog.Write($"Карточка «{r.Title}» не показана: {ex}");
            try { _window?.Close(); } catch { }   // окно могло сломаться: со следующей карточкой создаётся новое
            _window = null; _cards.Clear();
            foreach (var t in _timers.Values) t.Stop();
            _timers.Clear();
            try { CardFailed?.Invoke(r); } catch { }
        }
    }

    /// <summary>Карточку показать не удалось (приложение подстрахует уведомлением из трея).</summary>
    public Action<Reminder>? CardFailed { get; set; }

    void ShowCard(Reminder r, TimeSpan? ttl)
    {

        if (_s.CardSecondsFor(SoundEvents.For(r.Kind)) is { } own)
            ttl = own == 0 ? null : TimeSpan.FromSeconds(own);                                    // срок, который человек задал для этого вида карточек
        else if (ttl == null && _s.NoticeSeconds > 0) ttl = TimeSpan.FromSeconds(_s.NoticeSeconds);   // срок для напоминаний, у которых своего нет
        _window ??= new OverlayWindow { AreaProvider = _areaProvider };
        StopTimer(r.Key);   // таймер прежней карточки с тем же ключом не должен убрать новую
        if (_cards.Remove(r.Key, out var old)) _window.Stack.Children.Remove(old);   // повторное напоминание заменяет карточку
        var card = BuildCard(r, ttl);
        _cards[r.Key] = card;
        _window.Stack.Children.Add(card);
        while (_window.Stack.Children.Count > MaxCards)
        {
            var oldest = _window.Stack.Children[0];
            var key = _cards.FirstOrDefault(kv => ReferenceEquals(kv.Value, oldest)).Key;
            if (key != null) { _cards.Remove(key); StopTimer(key); }
            _window.Stack.Children.RemoveAt(0);
        }
        _window.ShowNoActivate();
        NotifyCardsChanged();
        if (ttl is { } t)
        {
            var timer = new DispatcherTimer { Interval = t };
            timer.Tick += (_, _) => { timer.Stop(); _timers.Remove(r.Key); Dismiss(r.Key); };
            _timers[r.Key] = timer;
            timer.Start();
        }
    }

    void StopTimer(string key)
    {
        if (_timers.Remove(key, out var t)) t.Stop();
    }

    public void Dismiss(string key)
    {
        StopTimer(key);
        if (_window == null || !_cards.Remove(key, out var el)) return;
        _window.Stack.Children.Remove(el);
        if (_window.Stack.Children.Count == 0) _window.Hide();
        NotifyCardsChanged();
    }

    public void Close()
    {
        foreach (var t in _timers.Values) t.Stop();
        _timers.Clear();
        _cards.Clear();
        _window?.Close();
        _window = null;
    }

    static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    static FrameworkElement BuildCard(Reminder r, TimeSpan? ttl)
    {
        var accent = Res(r.Kind switch
        {
            ReminderKind.Camera or ReminderKind.Missed => "ErrBrush",
            ReminderKind.Saved or ReminderKind.CameraOn or ReminderKind.Summary => "OkBrush",
            _ => "AccentBrush",
        });

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock
        {
            Text = r.Title, FontWeight = FontWeights.SemiBold, FontSize = 14,
            Foreground = Res("TextBrush"), TextWrapping = TextWrapping.Wrap,
        });
        if (r.Line1.Length > 0)
            texts.Children.Add(new TextBlock { Text = r.Line1, Foreground = Res("TextBrush"), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
        if (r.Line2.Length > 0)
            texts.Children.Add(new TextBlock { Text = r.Line2, Foreground = Res("SubBrush"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });

        // Значок слева: тонкое кольцо цвета события; если у карточки есть время жизни, кольцо плавно убывает.
        var badge = new Grid { Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        badge.Children.Add(new Ellipse { Fill = accent, Opacity = 0.18 });
        var ring = new Ellipse
        {
            Margin = new Thickness(3), Stroke = accent, StrokeThickness = 3,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(-90),
        };
        if (ttl is { } life && life > TimeSpan.Zero)
        {
            // окружность в толщинах пера: π·(32−6−3)/3 ≈ 24
            ring.StrokeDashArray = new DoubleCollection { 24, 24 };
            ring.BeginAnimation(Shape.StrokeDashOffsetProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 24, life));
        }
        badge.Children.Add(ring);
        badge.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = accent });

        var row = new Grid { Margin = new Thickness(16, 13, 16, 13) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(texts, 1);
        row.Children.Add(badge);
        row.Children.Add(texts);

        return new Border
        {
            Background = Res("PanelBrush"), BorderBrush = Res("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(18), Margin = new Thickness(10, 6, 10, 8), Child = row,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.28, Color = Colors.Black },
        };
    }
}
