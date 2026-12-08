using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShotDesk.UI;

/// <summary>Подпись кнопки со значком: «← Назад», «Дальше →», «Ещё ⌄». Trailing — значок после текста.
/// Промежуток между значком и текстом задаёт стиль, в окнах его не пишут.</summary>
public class IconText : Control
{
    static IconText() => DefaultStyleKeyProperty.OverrideMetadata(typeof(IconText), new FrameworkPropertyMetadata(typeof(IconText)));

    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(Geometry), typeof(IconText), new PropertyMetadata(null));
    public Geometry? Glyph { get => (Geometry?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(IconText), new PropertyMetadata(""));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public static readonly DependencyProperty TrailingProperty =
        DependencyProperty.Register(nameof(Trailing), typeof(bool), typeof(IconText), new PropertyMetadata(false));
    public bool Trailing { get => (bool)GetValue(TrailingProperty); set => SetValue(TrailingProperty, value); }
}
