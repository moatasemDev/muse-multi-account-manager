using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Win32;
using MuseMultiAccount.Core;

namespace MuseMultiAccount.Views;

/// <summary>Settings export/import and encrypted full-workspace backup/restore.</summary>
public partial class BackupWindow : Window
{
    private readonly WorkspaceManager _workspaces;
    private readonly Func<string, Task> _closeWorkspace;
    private readonly Action<Workspace> _adopt;

    public BackupWindow(WorkspaceManager workspaces, Func<string, Task> closeWorkspace,
        Action<Workspace> adopt)
    {
        _workspaces = workspaces;
        _closeWorkspace = closeWorkspace;
        _adopt = adopt;
        InitializeComponent();
        RefreshWorkspaces();
    }

    private void RefreshWorkspaces()
    {
        WorkspaceBox.ItemsSource = _workspaces.Config.Workspaces
            .Select(w => new WorkspaceChoice(w.Id, w.Name + (w.IsOpen ? " (open)" : ""))).ToList();
        WorkspaceBox.SelectedIndex = WorkspaceBox.Items.Count > 0 ? 0 : -1;
    }

    private sealed record WorkspaceChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            FileName = "multispace-settings.json",
            Filter = "Settings export (*.json)|*.json",
        };
        if (dialog.ShowDialog(this) != true) return;
        File.WriteAllText(dialog.FileName, BackupService.ExportSettings(_workspaces.Config));
        Status.Text = "Settings exported. It contains no cookies, sign-ins or history.";
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Settings export (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var (imported, settings) = BackupService.ImportSettings(File.ReadAllText(dialog.FileName));
            // Apply the exported app settings (validated; profile path is never imported).
            var current = _workspaces.Config.Settings;
            current.Theme = settings.Theme;
            current.SearchEngine = settings.SearchEngine;
            current.DefaultZoom = settings.DefaultZoom;
            current.AutofillCredentials = settings.AutofillCredentials;
            _workspaces.Save();
            foreach (var workspace in imported)
            {
                _workspaces.Profiles.CreateNew(workspace.Id);
                _workspaces.Adopt(workspace);
                _adopt(workspace);
            }
            Status.Text = $"Imported {imported.Count} workspace(s) with fresh profiles and applied the exported app settings (theme/search/zoom/autofill). The profile-storage path is never imported. Restart the app to see theme/zoom everywhere.";
            RefreshWorkspaces();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private async void OnBackup(object sender, RoutedEventArgs e)
    {
        if (WorkspaceBox.SelectedItem is not WorkspaceChoice choice)
        {
            Status.Text = "Choose a workspace first.";
            return;
        }
        var workspace = _workspaces.Find(choice.Id);
        if (workspace.IsOpen)
        {
            if (MessageBox.Show(this,
                    $"\"{workspace.Name}\" must be closed while it is backed up, so its files are complete.\n\nClose it now? Its sign-ins and tabs are kept.",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                != MessageBoxResult.Yes) return;
            await _closeWorkspace(workspace.Id);
            RefreshWorkspaces();
        }
        var password = new PasswordWindow(
            "Set a password for this backup. It encrypts the whole profile, including sign-ins. " +
            "If you lose it, the backup cannot be opened.", confirm: true) { Owner = this };
        if (password.ShowDialog() != true) return;
        var dialog = new SaveFileDialog
        {
            FileName = DownloadNaming.FolderName(workspace.Name) + ".msbackup",
            Filter = "MultiSpace workspace backup (*.msbackup)|*.msbackup",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            Status.Text = "Backing up...";
            byte[] zip;
            try
            {
                (zip, _) = await Task.Run(() =>
                    BackupService.ZipProfile(_workspaces.Profiles.GetPath(workspace.Id), workspace));
            }
            catch (BackupIncompleteException ex)
            {
                var list = string.Join("\n", ex.Unreadable.Take(20));
                if (MessageBox.Show(this,
                        "These profile files could not be read, so the backup would be incomplete:\n\n" +
                        list + "\n\nCreate a PARTIAL backup without them?",
                        Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                    != MessageBoxResult.Yes)
                {
                    Status.Text = "Backup cancelled. No incomplete backup was created.";
                    return;
                }
                (zip, _) = await Task.Run(() => BackupService.ZipProfile(
                    _workspaces.Profiles.GetPath(workspace.Id), workspace, allowPartial: true));
            }
            var encrypted = await Task.Run(() => BackupService.Encrypt(zip, password.Value));
            await Task.Run(() => BackupService.WriteAtomically(dialog.FileName, encrypted));
            Status.Text = $"Backup saved: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            FileLog.Error("Workspace backup failed", ex);
            Status.Text = "Backup failed: " + ex.Message;
        }
    }

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "MultiSpace workspace backup (*.msbackup)|*.msbackup",
        };
        if (dialog.ShowDialog(this) != true) return;
        var password = new PasswordWindow("Enter the password for this backup.", confirm: false)
            { Owner = this };
        if (password.ShowDialog() != true) return;
        var workspace = new Workspace
        {
            Id = ProfileStorageService.NewId(),
            CreatedUtc = DateTimeOffset.UtcNow,
            IsOpen = true,
        };
        try
        {
            Status.Text = "Restoring...";
            if (new FileInfo(dialog.FileName).Length > BackupService.MaxBackupFileBytes)
                throw new InvalidDataException("The backup file is too large.");
            var encrypted = await File.ReadAllBytesAsync(dialog.FileName);
            var zip = await Task.Run(() => BackupService.Decrypt(encrypted, password.Value));
            // Extract to a temp folder first: a failed restore leaves no partial profile.
            var tempDir = Path.Combine(Path.GetTempPath(), "multispace-restore-" + Guid.NewGuid().ToString("N"));
            BackupService.WorkspaceBackupMetadata metadata;
            try
            {
                metadata = await Task.Run(() => BackupService.UnzipProfile(zip, tempDir));
                _workspaces.Profiles.CreateNew(workspace.Id);
                var destination = _workspaces.Profiles.GetPath(workspace.Id);
                foreach (var dir in Directory.EnumerateDirectories(tempDir, "*", SearchOption.AllDirectories))
                    Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(tempDir, dir)));
                foreach (var file in Directory.EnumerateFiles(tempDir, "*", SearchOption.AllDirectories))
                    File.Move(file, Path.Combine(destination, Path.GetRelativePath(tempDir, file)));
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); }
                catch { /* best effort */ }
            }
            workspace.Name = metadata.Name + " (restored)";
            workspace.Color = metadata.Color;
            workspace.Icon = metadata.Icon;
            workspace.Tabs = metadata.Tabs.Count > 0 ? metadata.Tabs
                : new List<BrowserTabState> { new() };
            workspace.ActiveTabId = workspace.Tabs[0].Id;
            workspace.Bookmarks = metadata.Bookmarks;
            _workspaces.Adopt(workspace);
            _adopt(workspace);
            Status.Text = $"Restored as \"{workspace.Name}\". Existing workspaces were not touched. " +
                          "If a site asks you to sign in again, that is the site or Windows session protection, not data loss.";
            RefreshWorkspaces();
        }
        catch (CryptographicException)
        {
            CleanupFailedRestore(workspace);
            Status.Text = "Wrong password, or the backup file is damaged. Nothing was restored.";
        }
        catch (Exception ex)
        {
            CleanupFailedRestore(workspace);
            FileLog.Error("Workspace restore failed", ex);
            Status.Text = "Restore failed: " + ex.Message;
        }
    }

    private void CleanupFailedRestore(Workspace workspace)
    {
        if (_workspaces.Config.Workspaces.Any(w => w.Id == workspace.Id)) return;
        try
        {
            _workspaces.Profiles.MarkForDeletion(workspace.Id);
            _workspaces.Profiles.TryDelete(workspace.Id);
        }
        catch (Exception ex) { FileLog.Error("Cleaning a failed restore failed", ex); }
    }
}
