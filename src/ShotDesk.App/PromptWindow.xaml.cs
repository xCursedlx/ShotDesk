using System.Windows;

namespace ShotDesk.UI;

/// <summary>Ввод одной строки с проверкой (название новой папки).</summary>
public partial class PromptWindow : Window
{
    readonly Func<string, string?> _validate;
    public string? Result { get; private set; }

    public PromptWindow(string title, string hint, string initial, Func<string, string?> validate, string okText = "Создать")
    {
        InitializeComponent();
        _validate = validate;
        Shell.Title = title; HintText.Text = hint; Input.Text = initial; OkBtn.Content = okText;
        Input.SelectAll();
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        var err = _validate(Input.Text);
        if (err != null)
        {
            ErrorText.Text = err;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Result = Input.Text.Trim();
        DialogResult = true;
    }
}
