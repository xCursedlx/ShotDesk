using System.Windows;
using System.Windows.Controls;

namespace ShotDesk.UI;

/// <summary>Поле формы: подпись сверху, сам контрол, подсказка снизу. Отступы и шрифты задаёт стиль в Components.xaml,
/// поэтому в окнах больше не пишут их руками.</summary>
public class Field : ContentControl
{
    static Field() => DefaultStyleKeyProperty.OverrideMetadata(typeof(Field), new FrameworkPropertyMetadata(typeof(Field)));

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(Field), new PropertyMetadata(""));
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    public static readonly DependencyProperty HintProperty =
        DependencyProperty.Register(nameof(Hint), typeof(string), typeof(Field), new PropertyMetadata(""));
    /// <summary>Подсказка под полем; пустая не показывается.</summary>
    public string Hint { get => (string)GetValue(HintProperty); set => SetValue(HintProperty, value); }
}
