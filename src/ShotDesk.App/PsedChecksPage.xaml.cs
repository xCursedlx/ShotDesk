using System.Windows.Controls;
using System.Windows.Input;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Страница «Проверки гос. структур» (PSED).</summary>
public partial class PsedChecksPage : UserControl
{
    public PsedChecksPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Dispatcher.BeginInvoke(new Action(() => Focus()), System.Windows.Threading.DispatcherPriority.Input); };
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && !e.Handled && DataContext is PsedChecksVM vm) { vm.CloseCommand.Execute(null); e.Handled = true; }
    }
}

/// <summary>Подсказка в пустом поле: видна, пока в поле нет текста и в нём нет фокуса.</summary>
public sealed class WatermarkVisibilityConverter : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        bool empty = string.IsNullOrEmpty(values.Length > 0 ? values[0] as string : null);
        bool focused = values.Length > 1 && values[1] is true;
        return empty && !focused ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
