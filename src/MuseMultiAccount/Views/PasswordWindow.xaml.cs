using System.Windows;

namespace MuseMultiAccount.Views;

public partial class PasswordWindow : Window
{
    private readonly bool _confirm;
    public string Value => Password.Password;

    public PasswordWindow(string prompt, bool confirm)
    {
        _confirm = confirm;
        InitializeComponent();
        Prompt.Text = prompt;
        ConfirmLabel.Visibility = Confirm.Visibility =
            confirm ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => Password.Focus();
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (Password.Password.Length < 8)
        {
            Error.Text = "Use at least 8 characters. There is no way to recover a lost backup password.";
            return;
        }
        if (_confirm && Password.Password != Confirm.Password)
        {
            Error.Text = "The two passwords do not match.";
            return;
        }
        DialogResult = true;
    }
}
