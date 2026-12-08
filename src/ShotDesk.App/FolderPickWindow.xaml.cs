using System.Windows;
using System.Windows.Controls;

namespace ShotDesk.UI;

/// <summary>Выбор своей папки в корне или создание новой.</summary>
public partial class FolderPickWindow : Window
{
    readonly IReadOnlyList<string> _existing;
    readonly Func<string, string?> _validate;
    public string? Result { get; private set; }

    public FolderPickWindow(IReadOnlyList<string> existing, Func<string, string?> validate,
        string? title = null, string? hint = null, bool allowNew = true)
    {
        InitializeComponent();
        WindowFit.ToWorkArea(this);
        _existing = existing; _validate = validate;
        if (title != null) Shell.Title = title;
        if (!allowNew) { NewLabel.Visibility = Visibility.Collapsed; NewRow.Visibility = Visibility.Collapsed; }
        HintText.Text = hint ?? (existing.Count == 0
            ? "Своих папок пока нет. Создайте первую, например «Документы»."
            : "Выберите папку или создайте новую. Имя файла не меняется.");
        foreach (var name in existing)
        {
            var b = new Button { Content = name, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 9, 14, 9), Margin = new Thickness(0, 0, 0, 6) };
            b.Click += (_, _) => { Result = name; DialogResult = true; };
            ListPanel.Children.Add(b);
        }
    }

    void Create_Click(object sender, RoutedEventArgs e)
    {
        var name = NewName.Text.Trim();
        var same = _existing.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        if (same != null) { Result = same; DialogResult = true; return; }
        var err = _validate(name);
        if (err != null)
        {
            ErrorText.Text = err;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Result = name;
        DialogResult = true;
    }
}
