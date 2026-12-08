using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Строка настройки: название слева, контрол справа (Wide: под названием). Пояснение прячется под «?»,
/// метка (например «перезапуск») стоит рядом с названием. First убирает разделитель над первой строкой группы.</summary>
public class SettingRow : ContentControl
{
    static SettingRow() => DefaultStyleKeyProperty.OverrideMetadata(typeof(SettingRow), new FrameworkPropertyMetadata(typeof(SettingRow)));

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(SettingRow), new PropertyMetadata(""));
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    public static readonly DependencyProperty HelpProperty =
        DependencyProperty.Register(nameof(Help), typeof(string), typeof(SettingRow), new PropertyMetadata(""));
    public string Help { get => (string)GetValue(HelpProperty); set => SetValue(HelpProperty, value); }

    public static readonly DependencyProperty BadgeProperty =
        DependencyProperty.Register(nameof(Badge), typeof(string), typeof(SettingRow), new PropertyMetadata(""));
    public string Badge { get => (string)GetValue(BadgeProperty); set => SetValue(BadgeProperty, value); }

    public static readonly DependencyProperty WideProperty =
        DependencyProperty.Register(nameof(Wide), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));
    public bool Wide { get => (bool)GetValue(WideProperty); set => SetValue(WideProperty, value); }

    public static readonly DependencyProperty FirstProperty =
        DependencyProperty.Register(nameof(First), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));
    public bool First { get => (bool)GetValue(FirstProperty); set => SetValue(FirstProperty, value); }
}

/// <summary>Группа настроек с заголовком (Header). Wide: занимает всю ширину, даже когда групп в ряду две.</summary>
public class SettingsGroup : HeaderedContentControl
{
    static SettingsGroup() => DefaultStyleKeyProperty.OverrideMetadata(typeof(SettingsGroup), new FrameworkPropertyMetadata(typeof(SettingsGroup)));

    public static readonly DependencyProperty WideProperty =
        DependencyProperty.Register(nameof(Wide), typeof(bool), typeof(SettingsGroup),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public bool Wide { get => (bool)GetValue(WideProperty); set => SetValue(WideProperty, value); }
}

/// <summary>Раскладывает группы настроек в Columns колонок (задаёт стиль интерфейса). Широкая группа берёт весь ряд.
/// Когда колонке досталось бы меньше MinColumnWidth, всё идёт одним столбцом.</summary>
public class SettingsColumns : Panel
{
    public static readonly DependencyProperty ColumnsProperty =
        DependencyProperty.Register(nameof(Columns), typeof(int), typeof(SettingsColumns),
            new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public int Columns { get => (int)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }

    public static readonly DependencyProperty GapProperty =
        DependencyProperty.Register(nameof(Gap), typeof(double), typeof(SettingsColumns),
            new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

    public static readonly DependencyProperty MinColumnWidthProperty =
        DependencyProperty.Register(nameof(MinColumnWidth), typeof(double), typeof(SettingsColumns),
            new FrameworkPropertyMetadata(380.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double MinColumnWidth { get => (double)GetValue(MinColumnWidthProperty); set => SetValue(MinColumnWidthProperty, value); }

    int CountFor(double width)
    {
        var n = Math.Max(1, Columns);
        while (n > 1 && (width - Gap * (n - 1)) / n < MinColumnWidth) n--;
        return n;
    }

    /// <summary>Расставляет видимые элементы; place получает элемент и его место. Возвращает общую высоту.</summary>
    double Walk(double width, Action<UIElement, double, double, double> place)
    {
        var columns = CountFor(width);
        var cell = (width - Gap * (columns - 1)) / columns;
        double y = 0, rowHeight = 0;
        int column = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var wide = columns == 1 || child is SettingsGroup { Wide: true };
            if (wide && column > 0) { y += rowHeight + Gap; column = 0; rowHeight = 0; }
            var w = wide ? width : cell;
            place(child, column * (cell + Gap), y, w);
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            column = wide ? columns : column + 1;
            if (column >= columns) { y += rowHeight + Gap; column = 0; rowHeight = 0; }
        }
        if (column > 0) y += rowHeight + Gap;
        return Math.Max(0, y - Gap);
    }

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? MinColumnWidth * Math.Max(1, Columns) : available.Width;
        var height = Walk(width, (child, _, _, w) => child.Measure(new Size(w, double.PositiveInfinity)));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Walk(final.Width, (child, x, y, w) => child.Arrange(new Rect(x, y, w, child.DesiredSize.Height)));
        return final;
    }
}

/// <summary>Число с кнопками «−» и «+»: можно набрать в поле или менять кнопками и стрелками вверх и вниз.
/// Кнопки и стрелки не выходят за Minimum и Maximum; набранное руками проверяется при сохранении настроек.</summary>
public class NumberStepper : Control
{
    static NumberStepper() => DefaultStyleKeyProperty.OverrideMetadata(typeof(NumberStepper), new FrameworkPropertyMetadata(typeof(NumberStepper)));

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(int), typeof(NumberStepper),
            new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(nameof(Minimum), typeof(int), typeof(NumberStepper), new PropertyMetadata(0));
    public int Minimum { get => (int)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(int), typeof(NumberStepper), new PropertyMetadata(100000));
    public int Maximum { get => (int)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    public static readonly DependencyProperty StepProperty =
        DependencyProperty.Register(nameof(Step), typeof(int), typeof(NumberStepper), new PropertyMetadata(1));
    public int Step { get => (int)GetValue(StepProperty); set => SetValue(StepProperty, value); }

    /// <summary>Допустимы ноль или значения от этого и выше: кнопки перешагивают промежуток.</summary>
    public static readonly DependencyProperty FloorAboveZeroProperty =
        DependencyProperty.Register(nameof(FloorAboveZero), typeof(int), typeof(NumberStepper), new PropertyMetadata(0));
    public int FloorAboveZero { get => (int)GetValue(FloorAboveZeroProperty); set => SetValue(FloorAboveZeroProperty, value); }

    public static readonly DependencyProperty UnitProperty =
        DependencyProperty.Register(nameof(Unit), typeof(string), typeof(NumberStepper), new PropertyMetadata(""));
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }

    TextBox? _box;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Down") is ButtonBase down) down.Click += (_, _) => Move(-1);
        if (GetTemplateChild("PART_Up") is ButtonBase up) up.Click += (_, _) => Move(1);
        _box = GetTemplateChild("PART_Box") as TextBox;
        if (_box != null)
            _box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Up or Key.Down)) return;
                Move(e.Key == Key.Up ? 1 : -1);
                e.Handled = true;
            };
    }

    void Move(int direction)
    {
        var typed = _box?.GetBindingExpression(TextBox.TextProperty);
        if (typed?.IsDirty == true) typed.UpdateSource();   // сначала берём набранное, потом шагаем от него
        SetCurrentValue(ValueProperty, NumberSteps.Next(Value, direction * Step, Minimum, Maximum, FloorAboveZero));
        typed?.UpdateTarget();
    }
}
