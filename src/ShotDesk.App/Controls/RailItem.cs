using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShotDesk.UI;

/// <summary>Пункт боковой панели разделов (новый стиль): значок, короткая подпись под ним, подсветка открытого раздела.
/// Это обычная кнопка: Command или Click. Шаблон в Components.xaml.</summary>
public class RailItem : Button
{
    static RailItem() => DefaultStyleKeyProperty.OverrideMetadata(typeof(RailItem), new FrameworkPropertyMetadata(typeof(RailItem)));

    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(Geometry), typeof(RailItem), new PropertyMetadata(null));
    public Geometry? Glyph { get => (Geometry?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(RailItem), new PropertyMetadata(""));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(RailItem), new PropertyMetadata(false));
    /// <summary>Этот раздел сейчас открыт.</summary>
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

    public static readonly DependencyProperty IsToggleProperty =
        DependencyProperty.Register(nameof(IsToggle), typeof(bool), typeof(RailItem), new PropertyMetadata(false));
    /// <summary>Пункт-переключатель (окно заметок): включённый подсвечен значком, без полоски открытого раздела.</summary>
    public bool IsToggle { get => (bool)GetValue(IsToggleProperty); set => SetValue(IsToggleProperty, value); }
}
