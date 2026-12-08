using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Отчёт за неделю: страница главного окна.</summary>
public partial class ReportPage : UserControl
{
    public ReportPage()
    {
        InitializeComponent();
        // страница показана: Esc работает сразу, фокус уходит со списка главного окна
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Dispatcher.BeginInvoke(new Action(() => Focus()), System.Windows.Threading.DispatcherPriority.Input); };
        PillText.Clip = _clip;
        // список счётчиков занимает ровно столько, сколько осталось в колонке: «Мероприятия…» и сумма всегда на виду
        LeftCol.SizeChanged += (_, _) => FitCounters();
        SummaryCard.SizeChanged += (_, _) => FitCounters();
        ManualFoot.SizeChanged += (_, _) => FitCounters();
        ProfileList.SelectionChanged += (_, _) => PlacePill(true);
        ProfileList.SizeChanged += (_, _) => PlacePill(false);
        Loaded += (_, _) =>
        {
            PlacePill(false);
            if (DataContext is ReportVM v0) _lastFraction = v0.GoalFraction;
            Reveal(true);
            if (DataContext is ReportVM vm) vm.PropertyChanged += OnVmChanged;
        };
        Unloaded += (_, _) => { if (DataContext is ReportVM vm) vm.PropertyChanged -= OnVmChanged; };
    }

    /// <summary>Поле оставили пустым или с лишним: подставляем 0 (сумма при этом уже посчитана как 0).</summary>
    void NumBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb && !int.TryParse(tb.Text.Trim(), out _)) tb.Text = "0";
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && !e.Handled && DataContext is ReportVM vm) { vm.CloseCommand.Execute(null); e.Handled = true; }
    }

    // ---- появление: сначала окно, потом выезжают столбики и прорисовываются строки подробностей ----

    // ---- переключатель состава: акцентная плашка «перетекает» от прежнего пункта к новому ----

    // полоска цели: при вводе баллов ширина меняется плавно (масштаб от прежней длины к новой)
    double _lastFraction = -1;
    void GlideGoal(double fraction)
    {
        var old = _lastFraction; _lastFraction = fraction;
        if (old < 0 || fraction <= 0 || old == fraction) return;
        if (Window.GetWindow(this)?.DataContext is not MainViewModel main || !main.AnimationsEnabled) return;
        var goal = new List<FrameworkElement>(); var d = new List<FrameworkElement>(); var l = new List<FrameworkElement>();
        var r = new List<FrameworkElement>(); var lb = new List<(FrameworkElement, int)>(); var n = new List<(TextBlock, int)>(); TextBlock? t = null;
        Collect(this, d, l, r, lb, goal, n, ref t);
        foreach (var g in goal)
        {
            var sc = new ScaleTransform(old / fraction, 1);
            g.RenderTransformOrigin = new Point(0, 0.5); g.RenderTransform = sc;
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(old / fraction, 1, TimeSpan.FromMilliseconds(380 * main.AnimationScale))
                { EasingFunction = Out, FillBehavior = FillBehavior.HoldEnd });
        }
    }

    void FitCounters()
    {
        if (LeftCol.ActualHeight <= 0 || ManualFoot.ActualHeight <= 0) return;
        double room = LeftCol.ActualHeight - SummaryCard.ActualHeight - 14   // зазор между карточками
                      - 32                                                    // поля карточки
                      - ManualHead.ActualHeight - ManualHead.Margin.Bottom - ManualFoot.ActualHeight - 6;
        CounterScroll.MaxHeight = Math.Max(70, room);
    }

    bool _pillPlaced;
    readonly RectangleGeometry _clip = new() { RadiusX = 15, RadiusY = 15 };
    void PlacePill(bool animate)
    {
        int idx = ProfileList.SelectedIndex;
        if (idx < 0 || ProfileList.ItemContainerGenerator.ContainerFromIndex(idx) is not FrameworkElement item) return;
        ProfileList.UpdateLayout();
        if (item.ActualWidth <= 0 || !item.IsLoaded) return;
        var p = item.TransformToAncestor(SegHost).Transform(new Point(0, 0));
        double w = item.ActualWidth, h = item.ActualHeight;
        var main = Window.GetWindow(this)?.DataContext as MainViewModel;
        bool anim = animate && _pillPlaced && main is { AnimationsEnabled: true };
        Pill.Visibility = Visibility.Visible;
        _pillPlaced = true;
        var fromMargin = Pill.Margin; var fromWidth = Pill.Width;          // текущий вид (в том числе посреди анимации)
        var fromRect = _clip.Rect;
        Pill.BeginAnimation(MarginProperty, null); Pill.BeginAnimation(WidthProperty, null); _clip.BeginAnimation(RectangleGeometry.RectProperty, null);
        if (!anim)
        {
            Pill.Margin = new Thickness(p.X, p.Y, 0, 0); Pill.Width = w; Pill.Height = h;
            _clip.Rect = new Rect(p.X, p.Y, w, h);
            return;
        }
        var d = TimeSpan.FromMilliseconds(300 * main!.AnimationScale);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        Pill.Height = h;
        Pill.BeginAnimation(MarginProperty, new ThicknessAnimation(fromMargin, new Thickness(p.X, p.Y, 0, 0), d) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
        _clip.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(fromRect, new Rect(p.X, p.Y, w, h), d) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
        Pill.BeginAnimation(WidthProperty, new DoubleAnimation(fromWidth, w, d) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
    }

    BindingBase? _totalBinding;
    bool _pending;
    static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    // смена недели или состава: цифры пересчитаны, столбики и строки появляются заново (без ожидания окна)
    void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReportVM.GoalFraction) && sender is ReportVM g) GlideGoal(g.GoalFraction);
        if (e.PropertyName is nameof(ReportVM.SelectedProfile) or nameof(ReportVM.SelectedWeek))
        {
            if (_pending) return;                  // быстрые переключения: одна анимация после последней перестройки
            _pending = true;
            Dispatcher.BeginInvoke(new Action(() => { _pending = false; Reveal(false); }), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    void Reveal(bool opening)
    {
        if (Window.GetWindow(this)?.DataContext is not MainViewModel main || !main.AnimationsEnabled) return;
        double k = main.AnimationScale;
        var start = opening ? 230 * k : 0;        // при открытии ждём окно

        var days = new List<FrameworkElement>(); var labels = new List<FrameworkElement>();
        var rows = new List<FrameworkElement>(); var lineBars = new List<(FrameworkElement el, int row)>();
        var goal = new List<FrameworkElement>();
        var nums = new List<(TextBlock tb, int row)>(); TextBlock? total = null;
        Collect(this, days, labels, rows, lineBars, goal, nums, ref total);
        var manual = new List<FrameworkElement>(); var manualRows = new List<FrameworkElement>();
        CollectManual(this, manual, manualRows);

        // скрываем сразу (до первого кадра), затем запускаем с задержкой
        foreach (var d in days) SetScale(d, 1, 0, 0.5, 1);
        foreach (var l in labels) l.Opacity = 0;
        foreach (var g in goal) SetScale(g, 0, 1, 0, 0.5);
        foreach (var r in rows) { r.Opacity = 0; r.RenderTransform = new TranslateTransform(-14, 0); }
        foreach (var (el, _) in lineBars) SetScale(el, 0, 1, 0, 0.5);
        foreach (var m in manual) { m.Opacity = 0; m.RenderTransform = new TranslateTransform(0, 16); }
        foreach (var m in manualRows) { m.Opacity = 0; m.RenderTransform = new TranslateTransform(0, 8); }

        foreach (var g in goal) Run(((ScaleTransform)g.RenderTransform), ScaleTransform.ScaleXProperty, 0, 1, start + 80 * k, 520 * k);
        for (int i = 0; i < days.Count; i++)
        {
            var delay = start + (60 * i) * k;
            Run((ScaleTransform)days[i].RenderTransform, ScaleTransform.ScaleYProperty, 0, 1, delay, 480 * k);
            if (i < labels.Count) Run(labels[i], OpacityProperty, 0, 1, delay + 260 * k, 220 * k);
        }
        var rowStart = start + 260 * k;           // строки — когда столбики уже растут
        for (int i = 0; i < rows.Count; i++)
        {
            var delay = rowStart + Math.Min(i, 22) * 38 * k;
            Run(rows[i], OpacityProperty, 0, 1, delay, 260 * k);
            Run((TranslateTransform)rows[i].RenderTransform, TranslateTransform.XProperty, -14, 0, delay, 300 * k);
        }
        // блок «вводится вручную»: карточка выезжает снизу, затем его строки по очереди
        foreach (var m in manual)
        {
            var md = opening ? start + 160 * k : 0;
            Run(m, OpacityProperty, 0, 1, md, 320 * k);
            Run((TranslateTransform)m.RenderTransform, TranslateTransform.YProperty, 16, 0, md, 380 * k);
        }
        for (int i = 0; i < manualRows.Count; i++)
        {
            var delay = (opening ? start + 360 * k : 60 * k) + i * 60 * k;
            Run(manualRows[i], OpacityProperty, 0, 1, delay, 260 * k);
            Run((TranslateTransform)manualRows[i].RenderTransform, TranslateTransform.YProperty, 8, 0, delay, 300 * k);
        }
        // цифры набегают: общий итог — от прежнего значения (при открытии от нуля), суммы строк — от нуля
        if (total != null)
        {
            _totalBinding ??= BindingOperations.GetBindingBase(total, TextBlock.TextProperty);
            // настоящий итог берём из модели: текст мог быть посреди анимации; считаем всегда с нуля
            if (DataContext is ReportVM rv && int.TryParse(rv.Total, out var real))
                Motion.CountTo(total, 0, real, start, 520 * k, _totalBinding);
        }
        foreach (var (tb, row) in nums) Motion.CountTo(tb, 0, null, rowStart + Math.Min(row, 22) * 38 * k, 420 * k);
        for (int i = 0; i < labels.Count; i++) if (labels[i] is TextBlock lt) Motion.CountTo(lt, 0, null, start + 60 * i * k + 200 * k, 450 * k);
        foreach (var (el, row) in lineBars)
            Run((ScaleTransform)el.RenderTransform, ScaleTransform.ScaleXProperty, 0, 1, rowStart + Math.Min(row, 22) * 38 * k + 120 * k, 520 * k);
    }

    static void SetScale(FrameworkElement el, double sx, double sy, double ox, double oy)
    {
        el.RenderTransformOrigin = new Point(ox, oy);
        el.RenderTransform = new ScaleTransform(sx, sy);
    }

    static void Run(Animatable target, DependencyProperty p, double from, double to, double delayMs, double ms)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(Math.Max(1, ms)))
        {
            BeginTime = TimeSpan.FromMilliseconds(Math.Max(0, delayMs)),
            EasingFunction = Out,
            FillBehavior = FillBehavior.HoldEnd,
        };
        ((IAnimatable)target).BeginAnimation(p, a);
    }

    static void Run(UIElement el, DependencyProperty p, double from, double to, double delayMs, double ms)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(Math.Max(1, ms)))
        {
            BeginTime = TimeSpan.FromMilliseconds(Math.Max(0, delayMs)),
            EasingFunction = Out,
            FillBehavior = FillBehavior.HoldEnd,
        };
        el.BeginAnimation(p, a);
    }

    static void CollectManual(DependencyObject root, List<FrameworkElement> manual, List<FrameworkElement> rows)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is FrameworkElement fe && fe.Tag is string tag)
            {
                if (tag == "Manual") manual.Add(fe);
                else if (tag == "ManualRow") rows.Add(fe);
            }
            CollectManual(c, manual, rows);
        }
    }

    static void Collect(DependencyObject root, List<FrameworkElement> days, List<FrameworkElement> labels,
        List<FrameworkElement> rows, List<(FrameworkElement, int)> lineBars, List<FrameworkElement> goal,
        List<(TextBlock, int)> nums, ref TextBlock? total)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is FrameworkElement fe && fe.Tag is string tag)
            {
                switch (tag)
                {
                    case "DayBar": days.Add(fe); break;
                    case "DayLabel": labels.Add(fe); break;
                    case "Row": rows.Add(fe); break;
                    case "GoalBar": goal.Add(fe); break;
                    case "Total": total = fe as TextBlock; break;
                    case "Num": if (fe is TextBlock nt) nums.Add((nt, Math.Max(0, rows.Count - 1))); break;
                    case "LineBar": lineBars.Add((fe, Math.Max(0, rows.Count - 1))); break;
                }
            }
            Collect(c, days, labels, rows, lineBars, goal, nums, ref total);
        }
    }
}
