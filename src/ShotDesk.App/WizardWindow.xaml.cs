using System.Windows;
using Microsoft.Win32;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

public partial class WizardWindow : Window
{
    public WizardWindow() { InitializeComponent(); }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not WizardVM vm) return;
        var dlg = new OpenFolderDialog { Title = "Папка для скриншотов", InitialDirectory = vm.RootFolder };
        if (dlg.ShowDialog(this) == true) vm.RootFolder = dlg.FolderName;
    }
}
