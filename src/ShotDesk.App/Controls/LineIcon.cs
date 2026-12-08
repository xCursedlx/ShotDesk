using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShotDesk.UI;

/// <summary>Значок из набора Theme/Icons.xaml: контур на сетке 24×24, рисуется линией цвета Foreground
/// (наследуется от кнопки), со скруглёнными концами. Size — сторона в пикселях, Thickness — толщина линии на сетке 24.</summary>
public class LineIcon : Control
{
    static LineIcon() => DefaultStyleKeyProperty.OverrideMetadata(typeof(LineIcon), new FrameworkPropertyMetadata(typeof(LineIcon)));

    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(Geometry), typeof(LineIcon), new PropertyMetadata(null));
    public Geometry? Glyph { get => (Geometry?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    public static readonly DependencyProperty SizeProperty =
        DependencyProperty.Register(nameof(Size), typeof(double), typeof(LineIcon), new PropertyMetadata(16.0));
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    public static readonly DependencyProperty ThicknessProperty =
        DependencyProperty.Register(nameof(Thickness), typeof(double), typeof(LineIcon), new PropertyMetadata(1.9));
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
}
