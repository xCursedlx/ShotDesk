using System.Windows;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>Вопрос при закрытии окна: в трей, закрыть совсем или отмена.</summary>
public partial class CloseChoiceWindow : Window
{
    /// <summary>null — отмена.</summary>
    public CloseBehavior? Choice { get; private set; }
    public bool Remember => RememberBox.IsChecked == true;

    public CloseChoiceWindow() => InitializeComponent();

    void Tray_Click(object sender, RoutedEventArgs e) { Choice = CloseBehavior.Tray; DialogResult = true; }
    void Exit_Click(object sender, RoutedEventArgs e) { Choice = CloseBehavior.Exit; DialogResult = true; }
    void Cancel_Click(object sender, RoutedEventArgs e) { Choice = null; DialogResult = false; }
}
