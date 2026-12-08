using System.Windows.Controls;
using System.Windows.Input;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Страница «Работа отдела» (HAD): проверки рации, прогулов и предметов.</summary>
public partial class HadWorkPage : UserControl
{
    public HadWorkPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Dispatcher.BeginInvoke(new Action(() => Focus()), System.Windows.Threading.DispatcherPriority.Input); };
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && !e.Handled && DataContext is HadWorkVM vm) { vm.CloseCommand.Execute(null); e.Handled = true; }
    }
}
