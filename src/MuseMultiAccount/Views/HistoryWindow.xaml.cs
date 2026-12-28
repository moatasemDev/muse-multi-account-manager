using System.Windows;
using MuseMultiAccount.Core;

namespace MuseMultiAccount.Views;

public partial class HistoryWindow : Window
{
    private readonly WorkspaceManager _workspaces;
    private readonly string _workspaceId;
    public string? ChosenUrl { get; private set; }

    public HistoryWindow(WorkspaceManager workspaces, string workspaceId)
    {
        _workspaces = workspaces;
        _workspaceId = workspaceId;
        InitializeComponent();
        Heading.Text = $"History — {workspaces.Find(workspaceId).Name} (double-click to open)";
        Refresh("");
    }

    private void Refresh(string filter) =>
        Entries.ItemsSource = _workspaces.Find(_workspaceId).History
            .Where(h => filter.Length == 0 ||
                        h.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        h.Url.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();

    private void OnSearch(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        Refresh(SearchBox.Text.Trim());

    private void OnOpen(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Entries.SelectedItem is HistoryEntry entry)
        {
            ChosenUrl = entry.Url;
            DialogResult = true;
        }
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Clear this workspace's history?\n\nSign-ins, cookies and bookmarks are not touched.",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            == MessageBoxResult.Yes)
        {
            _workspaces.ClearHistory(_workspaceId);
            Refresh(SearchBox.Text.Trim());
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => DialogResult = false;
}
