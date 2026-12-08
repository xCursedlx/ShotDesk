using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Разбор кадров из «На проверку»: страница главного окна (или содержимое отдельного окна), управление с клавиатуры.</summary>
public partial class ReviewPage : UserControl
{
    public ReviewPage()
    {
        InitializeComponent();
        // следующий кадр проявляется плавно (а не мигает после загрузки картинки)
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ReviewVM old) old.PropertyChanged -= OnReviewChanged;
            if (e.NewValue is ReviewVM now) now.PropertyChanged += OnReviewChanged;
        };
        // страница показана: клавиши сразу работают, фокус уходит со списка главного окна
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Dispatcher.BeginInvoke(new Action(() => Focus()), System.Windows.Threading.DispatcherPriority.Input); };
    }

    void Image_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && DataContext is ReviewVM vm) vm.OpenCurrent();
    }

    void OnReviewChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReviewVM.CurrentPath)) Motion.FadeInNow(FrameImage, dy: 0, ms: 200);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (DataContext is not ReviewVM vm || e.Handled) return;

        int n = e.Key >= Key.D1 && e.Key <= Key.D9 ? e.Key - Key.D0
              : e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9 ? e.Key - Key.NumPad0 : 0;
        if (n > 0 && Keyboard.Modifiers == ModifierKeys.None) { vm.AssignByNumber(n); e.Handled = true; return; }

        switch (e.Key)
        {
            case Key.F: vm.ToFolderCommand.Execute(null); e.Handled = true; break;
            case Key.B: vm.ToBriefingCommand.Execute(null); e.Handled = true; break;
            case Key.D when Keyboard.Modifiers == ModifierKeys.None: vm.ToDutyCommand.Execute(null); e.Handled = true; break;
            case Key.Delete: vm.DeleteCommand.Execute(null); e.Handled = true; break;
            case Key.Right: case Key.Space: vm.NextCommand.Execute(null); e.Handled = true; break;
            case Key.Left: vm.PrevCommand.Execute(null); e.Handled = true; break;
            case Key.Enter: vm.OpenCurrent(); e.Handled = true; break;
            case Key.Z when Keyboard.Modifiers == ModifierKeys.Control: vm.UndoCommand.Execute(null); e.Handled = true; break;
            case Key.Escape: vm.CloseCommand.Execute(null); e.Handled = true; break;
        }
    }
}
