using System.Windows;
using System.Windows.Controls;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Форма «Дежурство»: страница главного окна.</summary>
public partial class NewDutyPage : UserControl
{
    public NewDutyPage() => InitializeComponent();

    void Field_LostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is NewDutyVM vm) vm.NormalizeInputs();
    }
}
