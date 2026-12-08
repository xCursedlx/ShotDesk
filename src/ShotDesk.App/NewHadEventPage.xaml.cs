using System.Windows;
using System.Windows.Controls;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Форма «Новая проверка» (рация, прогулы, предметы): страница главного окна.</summary>
public partial class NewHadEventPage : UserControl
{
    public NewHadEventPage() => InitializeComponent();

    void Field_LostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is NewHadEventVM vm) vm.NormalizeInputs();
    }
}
