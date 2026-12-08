using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ShotDesk.UI;

/// <summary>Выбор своей папки (или брифинга) или создание новой: карточка поверх главного окна.</summary>
public partial class FolderPickPage : UserControl
{
    readonly IReadOnlyList<string> _existing;
    readonly Func<string, string?> _validate;

    /// <summary>Выбор сделан (имя) или отменён (null).</summary>
    public event Action<string?>? Finished;

    public FolderPickPage(IReadOnlyList<string> existing, Func<string, string?> validate,
        string? title = null, string? hint = null, bool allowNew = true)
    {
        InitializeComponent();
        _existing = existing; _validate = validate;
        if (title != null) Shell.Title = title;
        if (!allowNew) { NewLabel.Visibility = Visibility.Collapsed; NewRow.Visibility = Visibility.Collapsed; }
        HintText.Text = hint ?? (existing.Count == 0
            ? "Своих папок пока нет. Создайте первую, например «Документы»."
            : "Выберите папку или создайте новую. Имя файла не меняется.");
        foreach (var name in existing)
        {
            var b = new Button { Content = name, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 9, 14, 9), Margin = new Thickness(0, 0, 0, 6) };
            b.Click += (_, _) => Finished?.Invoke(name);
            ListPanel.Children.Add(b);
        }
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
                Dispatcher.BeginInvoke(new Action(() => { if (allowNew) NewName.Focus(); else Focus(); }), System.Windows.Threading.DispatcherPriority.Input);
        };
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && !e.Handled) { Finished?.Invoke(null); e.Handled = true; }
    }

    void NewName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Create_Click(sender, e); e.Handled = true; }
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => Finished?.Invoke(null);

    void Create_Click(object sender, RoutedEventArgs e)
    {
        var name = NewName.Text.Trim();
        var same = _existing.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        if (same != null) { Finished?.Invoke(same); return; }
        var err = _validate(name);
        if (err != null)
        {
            ErrorText.Text = err;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Finished?.Invoke(name);
    }
    void Shell_CloseRequested(object sender, RoutedEventArgs e) { e.Handled = true; Cancel_Click(sender, e); }
}
