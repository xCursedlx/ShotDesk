using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShotDesk.UI;

/// <summary>Пункт меню настроек: название (Content), значок и пояснение «на что влияет».
/// Что из этого видно, решает стиль интерфейса: в классическом только название.</summary>
public class SettingsNavItem : RadioButton
{
    static SettingsNavItem() => DefaultStyleKeyProperty.OverrideMetadata(typeof(SettingsNavItem), new FrameworkPropertyMetadata(typeof(SettingsNavItem)));

    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(Geometry), typeof(SettingsNavItem), new PropertyMetadata(null));
    public Geometry? Glyph { get => (Geometry?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    public static readonly DependencyProperty CaptionProperty =
        DependencyProperty.Register(nameof(Caption), typeof(string), typeof(SettingsNavItem), new PropertyMetadata(""));
    public string Caption { get => (string)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
}
