using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using MuseMultiAccount.Core;

namespace MuseMultiAccount.Views;

public partial class SettingsWindow : Window
{
    private static readonly double[] Zooms = { 0.5, 0.75, 0.9, 1.0, 1.1, 1.25, 1.5, 2.0 };
    private readonly WorkspaceManager _accounts;

    public SettingsWindow(WorkspaceManager accounts)
    {
        InitializeComponent();
        _accounts = accounts;
        var settings = accounts.Config.Settings;
        ThemeBox.SelectedIndex = settings.Theme == "Light" ? 1 : 0;
        SearchBox.SelectedIndex = settings.SearchEngine switch { "Google" => 1, "Bing" => 2, _ => 0 };
        AutofillBox.IsChecked = settings.AutofillCredentials;
        foreach (var zoom in Zooms) ZoomBox.Items.Add($"{zoom * 100:0}%");
        ZoomBox.SelectedIndex = Array.IndexOf(Zooms, Zooms.MinBy(z => Math.Abs(z - settings.DefaultZoom)));
        VersionText.Text = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)} · " +
                           $"WebView2 Runtime {CoreWebView2Environment.GetAvailableBrowserVersionString()}";
        ShowLocation();
    }

    private void ShowLocation()
    {
        LocationBox.Text = _accounts.Profiles.Root;
        ChangeButton.IsEnabled = _accounts.Config.Workspaces.Count == 0;
        LocationNote.Text = ChangeButton.IsEnabled
            ? "Use a folder on a local drive that only you can access."
            : "The location can be changed only when there are no workspaces, so that sign-in data is never moved or copied.";
    }

    private void OnChangeLocation(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Folder for workspace profiles" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (picker.FolderName.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(picker.FolderName)!).DriveType == DriveType.Network)
                throw new ArgumentException("Network folders are not supported.");
            _accounts.ChangeProfilesRoot(Path.Combine(picker.FolderName, "MultiSpaceProfiles"));
            ShowLocation();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            FileLog.Error("Changing the profile location failed", ex);
            MessageBox.Show(this, ex.Message, Title);
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.Base);
        using var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo(AppPaths.Base) { UseShellExecute = true });
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        _accounts.Config.Settings.Theme = ThemeBox.SelectedIndex == 1 ? "Light" : "Dark";
        _accounts.Config.Settings.SearchEngine =
            SearchBox.SelectedIndex switch { 1 => "Google", 2 => "Bing", _ => "DuckDuckGo" };
        _accounts.Config.Settings.AutofillCredentials = AutofillBox.IsChecked == true;
        _accounts.Config.Settings.DefaultZoom = Zooms[Math.Max(0, ZoomBox.SelectedIndex)];
        _accounts.Save();
        DialogResult = true;
    }
}
