using System.Windows;
using System.Windows.Controls;

namespace ShotDesk.UI;

/// <summary>Пустое состояние: что здесь появится и что сделать, чтобы появилось.
/// Большое — по центру области (пустая папка, всё разобрано); Compact — две строки слева, без рамки, внутри списка или карточки.
/// Content — необязательная кнопка действия под текстом.</summary>
public class EmptyState : ContentControl
{
    static EmptyState() => DefaultStyleKeyProperty.OverrideMetadata(typeof(EmptyState), new FrameworkPropertyMetadata(typeof(EmptyState)));

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(EmptyState), new PropertyMetadata(""));
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(EmptyState), new PropertyMetadata(""));
    /// <summary>Подсказка под заголовком; пустая не показывается.</summary>
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public static readonly DependencyProperty CompactProperty =
        DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(EmptyState), new PropertyMetadata(false));
    public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }
}
