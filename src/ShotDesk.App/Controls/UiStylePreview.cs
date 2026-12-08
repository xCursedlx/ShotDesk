using System.Windows;
using System.Windows.Controls;

namespace ShotDesk.UI;

/// <summary>Мини-схема главного окна для выбора стиля: Kind = "classic" (кнопки в шапке, колонка слева)
/// или "new" (боковая панель разделов, данные кадра справа). Рисуется в цветах текущей темы, шаблон в Components.xaml.</summary>
public class UiStylePreview : Control
{
    static UiStylePreview() => DefaultStyleKeyProperty.OverrideMetadata(typeof(UiStylePreview), new FrameworkPropertyMetadata(typeof(UiStylePreview)));

    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(nameof(Kind), typeof(string), typeof(UiStylePreview), new PropertyMetadata("classic"));
    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
}
