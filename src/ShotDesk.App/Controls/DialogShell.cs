using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ShotDesk.UI;

/// <summary>Общая оболочка коротких окон и форм: заголовок, × в правом верхнем углу, тело и кнопки справа внизу.
/// × делает то же, что Esc: выполняет CloseCommand, а без неё закрывает окно с ответом «нет».
/// Внешний вид задаёт стиль в Theme/Classic/Components.xaml.</summary>
public class DialogShell : ContentControl
{
    static DialogShell() => DefaultStyleKeyProperty.OverrideMetadata(typeof(DialogShell), new FrameworkPropertyMetadata(typeof(DialogShell)));

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(DialogShell), new PropertyMetadata(""));
    /// <summary>Заголовок окна.</summary>
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(DialogShell), new PropertyMetadata(""));
    /// <summary>Пояснение под заголовком; пустое не показывается.</summary>
    public string Subtitle { get => (string)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }

    public static readonly DependencyProperty IconProperty =
        DependencyProperty.Register(nameof(Icon), typeof(object), typeof(DialogShell), new PropertyMetadata(null));
    /// <summary>Значок слева от заголовка (необязательно).</summary>
    public object? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    public static readonly DependencyProperty FooterProperty =
        DependencyProperty.Register(nameof(Footer), typeof(object), typeof(DialogShell), new PropertyMetadata(null));
    /// <summary>Кнопки внизу справа: вторичные слева, главная последней.</summary>
    public object? Footer { get => GetValue(FooterProperty); set => SetValue(FooterProperty, value); }

    public static readonly DependencyProperty CloseCommandProperty =
        DependencyProperty.Register(nameof(CloseCommand), typeof(ICommand), typeof(DialogShell), new PropertyMetadata(null));
    /// <summary>Что делает ×. Без команды × закрывает окно, в котором лежит оболочка.</summary>
    public ICommand? CloseCommand { get => (ICommand?)GetValue(CloseCommandProperty); set => SetValue(CloseCommandProperty, value); }

    public static readonly DependencyProperty ShowCardProperty =
        DependencyProperty.Register(nameof(ShowCard), typeof(bool), typeof(DialogShell), new PropertyMetadata(true));
    /// <summary>Рисовать ли свою карточку. Выключается, когда форму уже показывает карточка главного окна.</summary>
    public bool ShowCard { get => (bool)GetValue(ShowCardProperty); set => SetValue(ShowCardProperty, value); }

    public static readonly DependencyProperty ShowCloseProperty =
        DependencyProperty.Register(nameof(ShowClose), typeof(bool), typeof(DialogShell), new PropertyMetadata(true));
    public bool ShowClose { get => (bool)GetValue(ShowCloseProperty); set => SetValue(ShowCloseProperty, value); }

    public static readonly DependencyProperty FloatingProperty =
        DependencyProperty.Register(nameof(Floating), typeof(bool), typeof(DialogShell), new PropertyMetadata(false));
    /// <summary>Отдельное окно без рамки Windows: карточка с рамкой и тенью, окно двигается за пустое место.</summary>
    public bool Floating { get => (bool)GetValue(FloatingProperty); set => SetValue(FloatingProperty, value); }

    public static readonly RoutedEvent CloseRequestedEvent =
        EventManager.RegisterRoutedEvent(nameof(CloseRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(DialogShell));
    /// <summary>Нажали ×. Если обработчик ставит Handled, окно не закрывается само.</summary>
    public event RoutedEventHandler CloseRequested { add => AddHandler(CloseRequestedEvent, value); remove => RemoveHandler(CloseRequestedEvent, value); }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Close") is Button close) { close.Click -= Close_Click; close.Click += Close_Click; }
    }

    void Close_Click(object sender, RoutedEventArgs e) => RequestClose();

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        // окно без рамки двигается за любое пустое место карточки (кнопки и поля забирают щелчок себе)
        if (!e.Handled && Floating && e.ButtonState == MouseButtonState.Pressed && Window.GetWindow(this) is { } w)
        {
            try { w.DragMove(); } catch (InvalidOperationException) { }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Esc в форме главного окна (у неё нет кнопки «Отмена» с IsCancel): то же, что ×.
        // Отдельные окна закрывает по Esc их кнопка с IsCancel.
        if (!e.Handled && e.Key == Key.Escape && CloseCommand != null) { RequestClose(); e.Handled = true; }
    }

    /// <summary>То же, что нажать ×.</summary>
    public void RequestClose()
    {
        var args = new RoutedEventArgs(CloseRequestedEvent, this);
        RaiseEvent(args);
        if (args.Handled) return;
        if (CloseCommand is { } cmd) { if (cmd.CanExecute(null)) cmd.Execute(null); return; }
        if (Window.GetWindow(this) is { } w && !ReferenceEquals(w, Application.Current?.MainWindow))
        {
            try { w.DialogResult = false; }      // окно открыто через ShowDialog
            catch (InvalidOperationException) { w.Close(); }
        }
    }
}
