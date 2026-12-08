using System.Windows.Controls;
using System.Windows.Input;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Проверки бодикамеры: страница главного окна.</summary>
public partial class CameraDiagPage : UserControl
{
    public CameraDiagPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Dispatcher.BeginInvoke(new Action(() => Focus()), System.Windows.Threading.DispatcherPriority.Input); };
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && !e.Handled && DataContext is CameraDiagVM vm) { vm.CloseCommand.Execute(null); e.Handled = true; }
    }
}
