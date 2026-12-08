using System.Windows;

namespace ShotDesk.UI;

/// <summary>Окно вопроса или сообщения в стиле программы (вместо стандартного окна Windows).</summary>
public partial class ConfirmWindow : Window
{
    public ConfirmWindow(string title, string detail, string yesText, string? noText, bool danger)
    {
        InitializeComponent();
        WindowFit.ToWorkArea(this);
        Shell.Title = Breakable(title);
        DetailText.Text = Breakable(detail);
        DetailScroll.Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        YesButton.Content = yesText;
        if (noText == null) NoButton.Visibility = Visibility.Collapsed; else NoButton.Content = noText;

        var accent = (System.Windows.Media.Brush)FindResource(danger ? "ErrBrush" : "AccentBrush");
        IconBox.BorderBrush = accent;
        IconText.Foreground = accent;
        IconText.Text = danger ? "!" : noText == null ? "i" : "?";
        YesButton.Style = (Style)FindResource(danger ? "DangerButton" : "AccentButton");
        // Enter подтверждает, Esc отменяет (Esc уже привязан к кнопке отмены)
        YesButton.IsDefault = true;
        YesButton.ToolTip = "Enter";
    }

    /// <summary>Длинные слова без пробелов (имена файлов) переносятся по «_», «-» и «.», а не посреди слова.</summary>
    internal static string Breakable(string s) =>
        System.Text.RegularExpressions.Regex.Replace(s, @"\S{24,}", m =>
            System.Text.RegularExpressions.Regex.Replace(m.Value, @"([_\-.])", "$1\u200B"));

    void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    void No_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
