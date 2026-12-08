using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ShotDesk.UI;

/// <summary>
/// Переключатель с «перетекающей» плашкой, как в отчёте: плашка (Border) лежит под списком вариантов и плавно переезжает к выбранному,
/// а светлые подписи поверх (text) видны только внутри плашки, поэтому буквы меняют цвет ровно там, куда она заезжает.
/// Постоянной подсветки выбранного пункта нет: её рисует только сама плашка.
/// </summary>
public sealed class SlidePill
{
    readonly ListBox _list;
    readonly FrameworkElement _host;
    readonly Border _pill;
    readonly RectangleGeometry _clip = new() { RadiusX = 15, RadiusY = 15 };
    bool _placed;

    public SlidePill(ListBox list, FrameworkElement host, Border pill, UIElement text)
    {
        _list = list; _host = host; _pill = pill;
        text.Clip = _clip;
        list.SelectionChanged += (_, _) => Place(true);
        list.SizeChanged += (_, _) => Place(false);
    }

    /// <summary>Поставить плашку под выбранный пункт; animate — плавно от прежнего места (если плашка уже стояла).</summary>
    public void Place(bool animate)
    {
        int idx = _list.SelectedIndex;
        if (idx < 0 || _list.ItemContainerGenerator.ContainerFromIndex(idx) is not FrameworkElement item) return;
        _list.UpdateLayout();
        if (item.ActualWidth <= 0 || !item.IsLoaded) return;
        var p = item.TransformToAncestor(_host).Transform(new Point(0, 0));
        double w = item.ActualWidth, h = item.ActualHeight;
        bool anim = animate && _placed && Motion.Enabled;
        _pill.Visibility = Visibility.Visible;
        _placed = true;
        var fromMargin = _pill.Margin; var fromWidth = _pill.Width;          // текущий вид (в том числе посреди анимации)
        var fromRect = _clip.Rect;
        _pill.BeginAnimation(FrameworkElement.MarginProperty, null);
        _pill.BeginAnimation(FrameworkElement.WidthProperty, null);
        _clip.BeginAnimation(RectangleGeometry.RectProperty, null);
        var to = new Thickness(p.X, p.Y, 0, 0);
        if (!anim || double.IsNaN(fromWidth))
        {
            _pill.Margin = to; _pill.Width = w; _pill.Height = h;
            _clip.Rect = new Rect(p.X, p.Y, w, h);
            return;
        }
        var d = TimeSpan.FromMilliseconds(300 * Motion.Factor);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        _pill.Height = h;
        _pill.BeginAnimation(FrameworkElement.MarginProperty, new ThicknessAnimation(fromMargin, to, d) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
        _clip.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(fromRect, new Rect(p.X, p.Y, w, h), d) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
        _pill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(fromWidth, w, d) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
    }
}
