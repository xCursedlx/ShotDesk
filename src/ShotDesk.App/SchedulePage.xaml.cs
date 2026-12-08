using System.Windows.Controls;
using System.Windows.Input;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Расписание: страница главного окна.</summary>
public partial class SchedulePage : UserControl
{
    public SchedulePage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Dispatcher.BeginInvoke(new Action(() => Focus()), System.Windows.Threading.DispatcherPriority.Input); };
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && !e.Handled && DataContext is ScheduleVM vm) { vm.CloseCommand.Execute(null); e.Handled = true; }
    }
}
