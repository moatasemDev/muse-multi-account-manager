using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using MuseMultiAccount.Core;

namespace MuseMultiAccount.Views;

/// <summary>Appearance, remembered site permissions, and clear-data for one workspace.</summary>
public partial class WorkspaceSettingsWindow : Window
{
    private static readonly string[] Colors =
        { "#306BAC", "#6F9CEB", "#918EF4", "#2E9E7B", "#E08A2E", "#D65C7A", "#4FA3A5", "#8A6FD6" };
    private readonly WorkspaceManager _workspaces;
    private readonly string _workspaceId;
    private readonly CoreWebView2Profile? _profile;
    private string _color;

    public WorkspaceSettingsWindow(WorkspaceManager workspaces, string workspaceId,
        CoreWebView2Profile? profile)
    {
        _workspaces = workspaces;
        _workspaceId = workspaceId;
        _profile = profile;
        InitializeComponent();
        var workspace = workspaces.Find(workspaceId);
        Heading.Text = $"Workspace settings — {workspace.Name}";
        IconBox.Text = workspace.Icon;
        _color = workspace.Color;
        foreach (var color in Colors)
        {
            var swatch = new Button
            {
                Width = 34, Height = 34, Margin = new Thickness(0, 0, 8, 8),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
                BorderThickness = new Thickness(color == _color ? 3 : 0),
                BorderBrush = Brushes.White, Tag = color,
            };
            swatch.Click += (_, _) =>
            {
                _color = color;
                foreach (Button b in Palette.Children)
                    b.BorderThickness = new Thickness((string)b.Tag == _color ? 3 : 0);
            };
            Palette.Children.Add(swatch);
        }
        Loaded += async (_, _) => await LoadPermissionsAsync();
    }

    private async Task LoadPermissionsAsync()
    {
        if (_profile is null)
        {
            Permissions.Items.Add("Open this workspace first to manage permissions and clear data.");
            return;
        }
        try
        {
            var settings = await _profile.GetNonDefaultPermissionSettingsAsync();
            Permissions.Items.Clear();
            if (settings.Count == 0) Permissions.Items.Add("No remembered site permissions.");
            foreach (var s in settings)
                Permissions.Items.Add($"{s.PermissionOrigin} — {s.PermissionKind}: {s.PermissionState}");
        }
        catch (Exception ex)
        {
            FileLog.Error("Reading permissions failed", ex);
            Permissions.Items.Add("Permissions could not be read.");
        }
    }

    private async void OnResetPermissions(object sender, RoutedEventArgs e)
    {
        if (_profile is null) return;
        if (!Ask("Reset all remembered site permissions in this workspace? Sites will ask again."))
            return;
        var settings = await _profile.GetNonDefaultPermissionSettingsAsync();
        foreach (var s in settings)
            await _profile.SetPermissionStateAsync(s.PermissionKind, s.PermissionOrigin,
                CoreWebView2PermissionState.Default);
        Status.Text = "Site permissions reset.";
        await LoadPermissionsAsync();
    }

    private async void OnClearCache(object sender, RoutedEventArgs e)
    {
        if (_profile is null || !Ask("Clear cached files for this workspace?\n\nSign-ins and cookies are kept."))
            return;
        await _profile.ClearBrowsingDataAsync(
            CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage);
        Status.Text = "Cache cleared. Sign-ins kept.";
    }

    private async void OnClearCookies(object sender, RoutedEventArgs e)
    {
        if (_profile is null || !Ask(
                "Clear cookies and site storage for this workspace?\n\n" +
                "This signs you out of every site in this workspace. Other workspaces are not touched."))
            return;
        await _profile.ClearBrowsingDataAsync(
            CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.LocalStorage |
            CoreWebView2BrowsingDataKinds.IndexedDb | CoreWebView2BrowsingDataKinds.AllDomStorage |
            CoreWebView2BrowsingDataKinds.ServiceWorkers);
        Status.Text = "Cookies and site storage cleared. This workspace is signed out everywhere.";
    }

    private void OnClearHistory(object sender, RoutedEventArgs e)
    {
        if (!Ask("Clear this workspace's history?\n\nSign-ins, cookies and bookmarks are not touched."))
            return;
        _workspaces.ClearHistory(_workspaceId);
        Status.Text = "History cleared.";
    }

    private bool Ask(string text) =>
        MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    private void OnSave(object sender, RoutedEventArgs e)
    {
        _workspaces.SetAppearance(_workspaceId, _color, IconBox.Text);
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
