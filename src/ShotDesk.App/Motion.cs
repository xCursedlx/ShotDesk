using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ShotDesk.UI;

/// <summary>Небольшие переходы между вкладками и страницами (учитывают настройки анимаций).</summary>
public static class Motion
{
    /// <summary>Плавное появление: прозрачность 0→1 и лёгкий сдвиг снизу вверх. enabled=false — ничего не делает.</summary>
    public static void FadeIn(UIElement el, bool enabled, double scale, double dy = 10, double ms = 190, double dx = 0)
    {
        el.BeginAnimation(UIElement.OpacityProperty, null);
        if (!enabled) { el.Opacity = 1; return; }
        var move = new TranslateTransform(dx, dy);
        el.RenderTransform = move;
        var d = TimeSpan.FromMilliseconds(Math.Max(1, ms * scale));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, d) { EasingFunction = ease });
        if (dx != 0) move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, d) { EasingFunction = ease });
    }

    /// <summary>Плавное исчезновение: прозрачность 1→0 и сдвиг вниз; по окончании вызывается done (там элемент и прячут).
    /// enabled=false — done сразу.</summary>
    public static void FadeOut(UIElement el, bool enabled, double scale, Action done, double dy = 10, double ms = 190)
    {
        if (!enabled) { done(); return; }
        var move = new TranslateTransform();
        el.RenderTransform = move;
        var d = TimeSpan.FromMilliseconds(Math.Max(1, ms * scale));
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var fade = new DoubleAnimation(1, 0, d) { EasingFunction = ease };
        fade.Completed += (_, _) => done();
        el.BeginAnimation(UIElement.OpacityProperty, fade);
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, dy, d) { EasingFunction = ease });
    }

    /// <summary>То же, но с текущими настройками анимаций программы (для кода, которому они не переданы).</summary>
    public static void FadeInNow(UIElement el, double dy = 8, double ms = 170, double dx = 0) => FadeIn(el, _enabled, _k, dy, ms, dx);

    public static bool Enabled => _enabled;
    public static double Factor => _k;

    public static double Scale(int speed) => speed switch { 0 => 0.55, 2 => 1.7, _ => 1.0 };

    // ---- число, которое «набегает»: текст TextBlock плавно меняется от старого значения к новому ----

    public static readonly DependencyProperty NumberProperty = DependencyProperty.RegisterAttached(
        "Number", typeof(double), typeof(Motion),
        new PropertyMetadata(0.0, (d, e) => { if (d is TextBlock t) t.Text = Math.Round((double)e.NewValue).ToString(CultureInfo.InvariantCulture); }));
    public static double GetNumber(DependencyObject d) => (double)d.GetValue(NumberProperty);
    public static void SetNumber(DependencyObject d, double v) => d.SetValue(NumberProperty, v);

    static readonly DependencyProperty GenProperty = DependencyProperty.RegisterAttached("Gen", typeof(int), typeof(Motion), new PropertyMetadata(0));

    /// <summary>Число в TextBlock набегает от from до to (null — до текущего текста); после конца привязка текста возвращается.
    /// Новый запуск отменяет прежний: устаревшее завершение ничего не делает.</summary>
    public static void CountTo(TextBlock t, double from, int? target, double delayMs, double ms, BindingBase? binding = null)
    {
        int to;
        if (target is int given) to = given;
        else if (!int.TryParse(t.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out to)) return;
        binding ??= BindingOperations.GetBindingBase(t, TextBlock.TextProperty);
        var gen = (int)t.GetValue(GenProperty) + 1;
        t.SetValue(GenProperty, gen);
        t.BeginAnimation(NumberProperty, null);
        SetNumber(t, from);                                   // с нуля, пока ждём очереди
        t.Text = Math.Round(from).ToString(CultureInfo.InvariantCulture);   // если Number уже равно from, обработчик не сработает: ставим текст сами
        var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(Math.Max(1, ms)))
        {
            BeginTime = TimeSpan.FromMilliseconds(Math.Max(0, delayMs)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd,
        };
        a.Completed += (_, _) =>
        {
            if ((int)t.GetValue(GenProperty) != gen) return;
            t.BeginAnimation(NumberProperty, null);
            if (binding != null) t.SetBinding(TextBlock.TextProperty, binding); else t.Text = to.ToString(CultureInfo.InvariantCulture);
        };
        t.BeginAnimation(NumberProperty, a);
    }

    // ---- тумблеры и сегментные переключатели (SwitchStyle, SegItem): плавное переключение ----

    static bool _enabled = true; static double _k = 1;
    /// <summary>Настройки анимаций: включены ли и множитель длительности.</summary>
    public static void Configure(bool enabled, double scale) { _enabled = enabled; _k = scale; }

    /// <summary>Подключить плавные переключатели ко всем окнам программы (один раз при запуске).</summary>
    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(CheckBox), ToggleButton.CheckedEvent, new RoutedEventHandler((s, _) => SwitchMoved((CheckBox)s)));
        EventManager.RegisterClassHandler(typeof(CheckBox), ToggleButton.UncheckedEvent, new RoutedEventHandler((s, _) => SwitchMoved((CheckBox)s)));
        EventManager.RegisterClassHandler(typeof(ListBoxItem), Selector.SelectedEvent, new RoutedEventHandler((s, _) => SegmentMoved((ListBoxItem)s)));
        EventManager.RegisterClassHandler(typeof(ListBoxItem), Selector.UnselectedEvent, new RoutedEventHandler((s, _) => SegmentMoved((ListBoxItem)s)));
    }

    // Итоговое состояние задают триггеры шаблона. Здесь — только короткая анимация «от прежнего вида к итоговому»,
    // которая после конца отпускается (FillBehavior.Stop), поэтому ничего не может «залипнуть».
    static void Glide(IAnimatable target, DependencyProperty p, double from, double to = 0)
    {
        target.BeginAnimation(p, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(Math.Max(1, 190 * _k)))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
    }

    static void SwitchMoved(CheckBox cb)
    {
        if (!_enabled || !cb.IsLoaded || cb.Template == null) return;
        if (cb.Template.FindName("Knob", cb) is not FrameworkElement knob || cb.Template.FindName("TrackOn", cb) is not UIElement on) return;
        bool c = cb.IsChecked == true;
        if (knob.RenderTransform is not TranslateTransform move) knob.RenderTransform = move = new TranslateTransform();
        Glide(move, TranslateTransform.XProperty, c ? -18 : 18);     // бегунок уже стоит на новом месте, «доезжает» от старого
        Glide(on, UIElement.OpacityProperty, c ? 0 : 1, c ? 1 : 0);  // цвет дорожки перетекает
    }

    static void SegmentMoved(ListBoxItem it)
    {
        if (!_enabled || !it.IsLoaded || it.Template == null) return;
        if (it.Template.FindName("TxOn", it) is not UIElement on || it.Template.FindName("Tx", it) is not UIElement off) return;
        bool c = it.IsSelected;
        if (it.Template.FindName("SelBg", it) is UIElement bg) Glide(bg, UIElement.OpacityProperty, c ? 0 : 1, c ? 1 : 0);
        Glide(on, UIElement.OpacityProperty, c ? 0 : 1, c ? 1 : 0);
        Glide(off, UIElement.OpacityProperty, c ? 1 : 0, c ? 0 : 1);
    }

    // ---- число, которое плавно меняется вслед за привязкой (ввод баллов вручную и т. п.) ----

    public static readonly DependencyProperty LiveProperty = DependencyProperty.RegisterAttached(
        "Live", typeof(string), typeof(Motion), new PropertyMetadata("", OnLive));
    public static string GetLive(DependencyObject d) => (string)d.GetValue(LiveProperty);
    public static void SetLive(DependencyObject d, string v) => d.SetValue(LiveProperty, v);

    static void OnLive(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock t) return;
        var text = e.NewValue as string ?? "";
        var gen = (int)t.GetValue(GenProperty) + 1;
        t.SetValue(GenProperty, gen);
        var shown = t.Text;                                   // что видно сейчас (в том числе посреди анимации)
        t.BeginAnimation(NumberProperty, null);
        if (!_enabled || !t.IsLoaded || !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var to)
            || !int.TryParse(shown, NumberStyles.Integer, CultureInfo.InvariantCulture, out var from) || from == to)
        { t.Text = text; return; }
        var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(Math.Max(1, 380 * _k)))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.HoldEnd };
        a.Completed += (_, _) =>
        {
            if ((int)t.GetValue(GenProperty) != gen) return;
            t.BeginAnimation(NumberProperty, null);
            t.Text = text;
        };
        t.BeginAnimation(NumberProperty, a);
    }
}
