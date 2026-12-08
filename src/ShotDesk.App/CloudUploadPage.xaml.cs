using System.Windows.Controls;
using System.Windows.Input;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Окно «Выложить в облако»: Enter выкладывает, Esc закрывает.</summary>
public partial class CloudUploadPage : UserControl
{
    public CloudUploadPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is not true) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (DataContext is CloudUploadVM { IsFiles: true }) { NameBox.Focus(); NameBox.SelectAll(); } else Focus();
            }), System.Windows.Threading.DispatcherPriority.Input);
        };
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || DataContext is not CloudUploadVM vm) return;
        if (e.Key == Key.Escape) { vm.CancelCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Enter) { vm.UploadCommand.Execute(null); e.Handled = true; }
    }
}
