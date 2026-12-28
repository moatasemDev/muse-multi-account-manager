using System.Windows;

namespace MuseMultiAccount.Views;

public partial class RenameWindow : Window
{
    public RenameWindow(string current)
    {
        InitializeComponent();
        NameBox.Text = current;
        NameBox.SelectAll();
        Loaded += (_, _) => NameBox.Focus();
    }

    public string Value => NameBox.Text;

    private void OnSave(object sender, RoutedEventArgs e) => DialogResult = true;
}
