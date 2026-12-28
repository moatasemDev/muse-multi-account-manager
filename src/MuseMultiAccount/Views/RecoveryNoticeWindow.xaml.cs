using System.Windows;

namespace MuseMultiAccount.Views;

/// <summary>Shown after an unclean shutdown. A real window, so UI tests can see it.</summary>
public partial class RecoveryNoticeWindow : Window
{
    public const string NoticeText =
        "The app did not close cleanly last time (crash, kill, or power loss).\n\n" +
        "Your workspaces, tabs and sign-ins were restored as they were. Nothing was cleared.";

    public RecoveryNoticeWindow()
    {
        InitializeComponent();
        MessageText.Text = NoticeText;
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
