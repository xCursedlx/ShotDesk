using System.Windows;
using System.Windows.Controls;

namespace ShotDesk.UI;

/// <summary>Плашка с пояснением внутри формы или раздела: главная строка, серая строка под ней и, если нужно, своё содержимое.
/// IsWarning — жёлтая плашка с «!» (предупреждение). Фон, скругление и отступы задаёт стиль в Components.xaml.</summary>
public class Callout : ContentControl
{
    static Callout() => DefaultStyleKeyProperty.OverrideMetadata(typeof(Callout), new FrameworkPropertyMetadata(typeof(Callout)));

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(Callout), new PropertyMetadata(""));
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(Callout), new PropertyMetadata(""));
    /// <summary>Серая строка под главной; пустая не показывается.</summary>
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public static readonly DependencyProperty IsWarningProperty =
        DependencyProperty.Register(nameof(IsWarning), typeof(bool), typeof(Callout), new PropertyMetadata(false));
    public bool IsWarning { get => (bool)GetValue(IsWarningProperty); set => SetValue(IsWarningProperty, value); }
}
