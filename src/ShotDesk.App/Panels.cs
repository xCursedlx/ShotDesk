using System.Windows;
using System.Windows.Controls;

namespace ShotDesk.UI;

/// <summary>Сетка карточек: сколько их влезет в ширину, столько и колонок, и карточки растягиваются на всю ширину без пустого места справа.</summary>
public sealed class FlowGridPanel : Panel
{
    public static readonly DependencyProperty MinItemWidthProperty =
        DependencyProperty.Register(nameof(MinItemWidth), typeof(double), typeof(FlowGridPanel),
            new FrameworkPropertyMetadata(220.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));
    public static readonly DependencyProperty MaxColumnsProperty =
        DependencyProperty.Register(nameof(MaxColumns), typeof(int), typeof(FlowGridPanel),
            new FrameworkPropertyMetadata(6, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public double MinItemWidth { get => (double)GetValue(MinItemWidthProperty); set => SetValue(MinItemWidthProperty, value); }
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }

    int Columns(double width)
    {
        if (double.IsInfinity(width) || width <= 0) return 1;
        return Math.Clamp((int)(width / Math.Max(60, MinItemWidth)), 1, Math.Max(1, MaxColumns));
    }

    protected override Size MeasureOverride(Size available)
    {
        var cols = Columns(available.Width);
        var w = double.IsInfinity(available.Width) ? MinItemWidth : available.Width / cols;
        double total = 0, row = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var c = InternalChildren[i];
            c.Measure(new Size(w, double.PositiveInfinity));
            row = Math.Max(row, c.DesiredSize.Height);
            if (i % cols == cols - 1 || i == InternalChildren.Count - 1) { total += row; row = 0; }
        }
        return new Size(double.IsInfinity(available.Width) ? w * cols : available.Width, total);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cols = Columns(finalSize.Width);
        var w = finalSize.Width / cols;
        double y = 0, rowH = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var c = InternalChildren[i];
            rowH = Math.Max(rowH, c.DesiredSize.Height);
            c.Arrange(new Rect((i % cols) * w, y, w, c.DesiredSize.Height));
            if (i % cols == cols - 1) { y += rowH; rowH = 0; }
        }
        return finalSize;
    }
}
