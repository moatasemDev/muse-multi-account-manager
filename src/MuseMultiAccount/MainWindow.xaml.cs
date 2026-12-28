using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MuseMultiAccount.Core;
using MuseMultiAccount.Services;
using MuseMultiAccount.ViewModels;
using MuseMultiAccount.Views;

namespace MuseMultiAccount;

public partial class MainWindow : Window
{
    private readonly WorkspaceManager _workspaces;
    private readonly MainViewModel _model = new();
    private readonly Dictionary<string, WorkspaceSession> _sessions = new();
    private readonly Dictionary<string, Workspace> _pending = new();
    private readonly Dictionary<string, List<(string Url, string Title)>> _closedTabs = new();
    private readonly HashSet<string> _closingWorkspaces = new();
    private readonly System.Collections.ObjectModel.ObservableCollection<DownloadViewModel> _downloads = new();
    private bool _shuttingDown;
    private bool _readyToClose;
    private bool _switching;

    private readonly bool _recoveredFromCrash;
    private readonly bool _ciVerifyRecovery;
    private bool _recoveryNoticeShown;

    public MainWindow(WorkspaceManager workspaces, bool recoveredFromCrash = false,
        bool ciVerifyRecovery = false)
    {
        _workspaces = workspaces;
        _recoveredFromCrash = recoveredFromCrash;
        _ciVerifyRecovery = ciVerifyRecovery;
        InitializeComponent();
        DataContext = _model;
        _model.Load(workspaces.Config.Workspaces);
        DownloadsList.ItemsSource = _downloads;
        UpdateEmptyText();
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private WorkspaceViewModel? ActiveWorkspace => WorkspaceList.SelectedItem as WorkspaceViewModel;
    private TabViewModel? ActiveTab => TabList.SelectedItem as TabViewModel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ReportConfigurationProblems();
        if (_ciVerifyRecovery)
        {
            var result = new
            {
                recovered = _recoveredFromCrash,
                noticeShown = _recoveryNoticeShown,
                workspaces = _workspaces.Config.Workspaces.Select(w => new
                {
                    name = w.Name,
                    id = w.Id,
                    tabs = w.Tabs.Select(tab => tab.Url).ToArray(),
                }).ToArray(),
            };
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(AppPaths.Base, "ci-verify.json"),
                System.Text.Json.JsonSerializer.Serialize(result));
            Dispatcher.BeginInvoke(new Action(Close)); // clean shutdown removes the lock
            return;
        }
        var active = _workspaces.Config.ActiveWorkspaceId;
        WorkspaceList.SelectedItem =
            (active is null ? null : _model.Find(active)) ?? _model.Workspaces.FirstOrDefault();
    }

    private void ReportConfigurationProblems()
    {
        if (_recoveredFromCrash)
        {
            var notice = new RecoveryNoticeWindow { Owner = this };
            if (_ciVerifyRecovery)
            {
                // UI test: after the dialog is really shown, verify it is visible with
                // the recovery text, then dismiss it through its own OK button.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _recoveryNoticeShown = notice.IsVisible &&
                        notice.MessageText.Text.Contains("did not close cleanly");
                    notice.OkButton.RaiseEvent(
                        new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            notice.ShowDialog();
            if (!_ciVerifyRecovery) _recoveryNoticeShown = true;
        }
        if (_workspaces.LoadStatus == ConfigLoadStatus.RecoveredFromBackup)
            Inform("The workspace list was damaged and was restored from its backup. No profile was deleted.");
        if (_workspaces.LoadStatus == ConfigLoadStatus.Migrated)
            Inform("Your Muse accounts are now workspaces, with the same sign-ins. " +
                   "Each workspace can hold many tabs and any website.");
        if (_workspaces.LoadStatus == ConfigLoadStatus.Corrupted)
            Inform("The workspace list and its backup could not be read. A copy of the damaged file was kept in\n" +
                   System.IO.Path.GetDirectoryName(AppPaths.ConfigFile) +
                   "\n\nNo profile was deleted. If you had chosen a custom profile location, " +
                   "select it again in Settings, then restart the app to recover the workspaces.");
        var count = _workspaces.CountRecoverable();
        if (count == 0) return;
        if (Ask($"{count} saved workspace profile(s) are on this PC but not in the workspace list.\n\n" +
                "Add them back? Choosing No keeps the files untouched."))
        {
            _workspaces.RecoverProfiles();
            _model.Load(_workspaces.Config.Workspaces);
            UpdateEmptyText();
        }
    }

    // ----- Workspace lifecycle -----

    private WorkspaceSession SessionFor(WorkspaceViewModel workspace)
    {
        if (_sessions.TryGetValue(workspace.Id, out var session)) return session;
        var settings = _workspaces.Config.Settings;
        session = new WorkspaceSession(
            _workspaces.Profiles.GetPath(workspace.Id), settings.DefaultZoom, settings.Theme,
            settings.AutofillCredentials, () => this,
            url => Dispatcher.BeginInvoke(new Action(() => Run(() => AddTabAsync(workspace, url)))),
            workspace.Name,
            item => Dispatcher.BeginInvoke(new Action(() =>
            {
                _downloads.Insert(0, item);
                DownloadsEmpty.Visibility = Visibility.Collapsed;
                DownloadsPanel.Visibility = Visibility.Visible;
            })));
        _sessions[workspace.Id] = session;
        return session;
    }

    private BrowserTabView ViewFor(WorkspaceViewModel workspace, TabViewModel tab)
    {
        var session = SessionFor(workspace);
        if (session.Tabs.TryGetValue(tab.Id, out var view)) return view;
        view = session.CreateTab(tab.State);
        view.Visibility = Visibility.Hidden;
        view.StateChanged += (_, _) => OnTabStateChanged(workspace, tab, view);
        view.Navigated += (_, url) =>
        {
            if (!_pending.ContainsKey(workspace.Id))
            {
                _workspaces.UpdateTab(workspace.Id, tab.Id, url, view.CurrentTitle);
                _workspaces.RecordHistory(workspace.Id, url, view.CurrentTitle);
                tab.Refresh();
            }
        };
        view.RestartRequested += (_, _) => Run(() => RestartWorkspaceAsync(workspace));
        view.AcceleratorRequested += (_, action) => OnAccelerator(action);
        BrowserViews.Children.Add(view);
        return view;
    }

    private async Task ShowWorkspaceAsync(WorkspaceViewModel workspace)
    {
        _switching = true;
        try
        {
            TabList.ItemsSource = workspace.Tabs;
            var tab = workspace.FindTab(workspace.Workspace.ActiveTabId ?? "")
                      ?? workspace.Tabs.FirstOrDefault();
            TabList.SelectedItem = tab;
        }
        finally { _switching = false; }
        if (ActiveTab is { } active) await ShowTabAsync(workspace, active);
        UpdateChrome();
    }

    private async Task ShowTabAsync(WorkspaceViewModel workspace, TabViewModel tab)
    {
        foreach (var (id, session) in _sessions)
            foreach (var (tabId, other) in session.Tabs)
                other.SetInForeground(id == workspace.Id && tabId == tab.Id);
        var view = ViewFor(workspace, tab);
        view.SetInForeground(true);
        if (!view.IsStarted)
        {
            try
            {
                if (!await SessionFor(workspace).StartTabAsync(view)) return;
                tab.IsLoaded = true;
                if (_pending.Remove(workspace.Id, out var pending))
                {
                    pending.LastOpenedUtc = DateTimeOffset.UtcNow;
                    _workspaces.Commit(pending); // saved only now that the browser works
                }
            }
            catch (Exception ex)
            {
                FileLog.Error("Workspace failed to start", ex);
                view.ShowError($"This workspace could not start.\n\n{ex.Message}\n\n" +
                               "Your other workspaces are not affected." +
                               (_pending.ContainsKey(workspace.Id) ? " The new workspace has not been saved." : ""),
                    () => Run(() => RestartWorkspaceAsync(workspace)));
            }
        }
        UpdateChrome();
    }

    private async Task RestartWorkspaceAsync(WorkspaceViewModel workspace)
    {
        await CloseSessionAsync(workspace.Id);
        if (_shuttingDown || _model.Find(workspace.Id) is null) return;
        foreach (var item in workspace.Tabs) item.IsLoaded = false;
        if (ActiveWorkspace?.Id == workspace.Id && ActiveTab is { } active)
            await ShowTabAsync(workspace, active);
    }

    private async Task CloseSessionAsync(string workspaceId)
    {
        if (!_sessions.Remove(workspaceId, out var session)) return;
        _closingWorkspaces.Add(workspaceId);
        try
        {
            foreach (var view in session.Tabs.Values) BrowserViews.Children.Remove(view);
            await session.CloseAsync();
        }
        finally { _closingWorkspaces.Remove(workspaceId); }
    }

    private void OnWorkspaceSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ActiveWorkspace is not { } workspace || _shuttingDown) return;
        Run(async () =>
        {
            while (_closingWorkspaces.Contains(workspace.Id) && !_shuttingDown)
                await Task.Delay(200);
            if (!_pending.ContainsKey(workspace.Id)) _workspaces.SetActive(workspace.Id);
            await ShowWorkspaceAsync(workspace);
        });
    }

    private void OnAddWorkspace(object sender, RoutedEventArgs e) => Run(AddWorkspaceAsync);

    private async Task AddWorkspaceAsync()
    {
        if (_shuttingDown) return;
        var workspace = _workspaces.CreatePending();
        _pending[workspace.Id] = workspace;
        var vm = _model.Add(workspace);
        UpdateEmptyText();
        WorkspaceList.SelectedItem = vm;
        WorkspaceList.ScrollIntoView(vm);
        await ShowWorkspaceAsync(vm);
    }

    private async Task CloseWorkspaceAsync(WorkspaceViewModel workspace)
    {
        _model.Workspaces.Remove(workspace);
        UpdateEmptyText();
        if (_pending.Remove(workspace.Id, out var unsaved))
        {
            await CloseSessionAsync(workspace.Id);
            _workspaces.Discard(unsaved);
        }
        else
        {
            _workspaces.SetOpen(workspace.Id, false);
            await CloseSessionAsync(workspace.Id);
        }
        if (WorkspaceList.SelectedItem is null)
            WorkspaceList.SelectedItem = _model.Workspaces.LastOrDefault();
    }

    private async Task RemoveWorkspaceAsync(string id)
    {
        if (_closingWorkspaces.Contains(id)) return;
        var pending = _pending.ContainsKey(id);
        var name = pending ? _pending[id].Name : _workspaces.Find(id).Name;
        if (!Ask($"Remove workspace \"{name}\"?\n\nThis permanently deletes all its sign-ins, " +
                 "tabs and browsing data on this PC. The websites' accounts themselves are not deleted.",
                MessageBoxImage.Warning)) return;
        pending = _pending.ContainsKey(id);
        if (_model.Find(id) is { } vm)
        {
            if (pending) { await CloseWorkspaceAsync(vm); return; }
            _model.Workspaces.Remove(vm);
            UpdateEmptyText();
        }
        await CloseSessionAsync(id);
        if (!_workspaces.Remove(id))
            Inform("Some files are still in use. They will be deleted the next time the app starts.");
        if (WorkspaceList.SelectedItem is null)
            WorkspaceList.SelectedItem = _model.Workspaces.LastOrDefault();
    }

    private void RenameWorkspace(string id)
    {
        if (_pending.ContainsKey(id)) return;
        var dialog = new RenameWindow(_workspaces.Find(id).Name) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        var duplicate = _workspaces.Config.Workspaces.Any(w => w.Id != id &&
            string.Equals(w.Name, dialog.Value.Trim(), StringComparison.OrdinalIgnoreCase));
        if (duplicate && !Ask("Another workspace already has this name. Use it anyway?")) return;
        if (_workspaces.Rename(id, dialog.Value) && _model.Find(id) is { } vm)
        {
            vm.Name = _workspaces.Find(id).Name;
            vm.Refresh();
        }
    }

    private void ReopenWorkspace(string id)
    {
        if (_closingWorkspaces.Contains(id))
        {
            Inform("This workspace is still closing. Try again in a moment.");
            return;
        }
        if (_model.Find(id) is null)
        {
            _workspaces.SetOpen(id, true);
            _model.Add(_workspaces.Find(id));
            UpdateEmptyText();
        }
        WorkspaceList.SelectedItem = _model.Find(id);
    }

    // ----- Tabs -----

    private void OnTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_switching || ActiveWorkspace is not { } workspace || ActiveTab is not { } tab ||
            _shuttingDown) return;
        Run(async () =>
        {
            if (!_pending.ContainsKey(workspace.Id))
                _workspaces.SetActiveTab(workspace.Id, tab.Id);
            await ShowTabAsync(workspace, tab);
        });
    }

    private void OnAddTab(object sender, RoutedEventArgs e)
    {
        if (ActiveWorkspace is { } workspace) Run(() => AddTabAsync(workspace, "about:blank"));
    }

    private async Task AddTabAsync(WorkspaceViewModel workspace, string url)
    {
        BrowserTabState state;
        if (_pending.TryGetValue(workspace.Id, out var pending))
        {
            state = new BrowserTabState { Url = url };
            pending.Tabs.Add(state);
            pending.ActiveTabId = state.Id;
        }
        else state = _workspaces.AddTab(workspace.Id, url);
        var tab = new TabViewModel(state);
        workspace.Tabs.Add(tab);
        if (ActiveWorkspace?.Id != workspace.Id) WorkspaceList.SelectedItem = workspace;
        TabList.SelectedItem = tab;
        TabList.ScrollIntoView(tab);
        await ShowTabAsync(workspace, tab);
    }

    private async Task CloseTabAsync(WorkspaceViewModel workspace, TabViewModel tab)
    {
        if (tab.Pinned)
        {
            Inform("This tab is pinned. Unpin it first if you want to close it.");
            return;
        }
        if (!_closedTabs.TryGetValue(workspace.Id, out var stack))
            _closedTabs[workspace.Id] = stack = new List<(string, string)>();
        stack.Add((tab.Url, tab.Title));
        var session = SessionFor(workspace);
        if (session.Tabs.TryGetValue(tab.Id, out var view)) BrowserViews.Children.Remove(view);
        session.CloseTab(tab.Id);
        workspace.Tabs.Remove(tab);
        if (_pending.TryGetValue(workspace.Id, out var pending))
        {
            pending.Tabs.RemoveAll(t => t.Id == tab.Id);
            if (pending.Tabs.Count == 0)
            {
                var fresh = new BrowserTabState();
                pending.Tabs.Add(fresh);
                pending.ActiveTabId = fresh.Id;
                workspace.Tabs.Add(new TabViewModel(fresh));
            }
            else if (pending.ActiveTabId == tab.Id) pending.ActiveTabId = pending.Tabs[^1].Id;
        }
        else _workspaces.CloseTab(workspace.Id, tab.Id);
        // The model may have created a replacement tab; resync the view models.
        SyncTabs(workspace);
        var next = workspace.FindTab(workspace.Workspace.ActiveTabId ?? "")
                   ?? workspace.Tabs.LastOrDefault();
        TabList.SelectedItem = next;
        if (next is not null) await ShowTabAsync(workspace, next);
    }

    private void SyncTabs(WorkspaceViewModel workspace)
    {
        var states = workspace.Workspace.Tabs;
        foreach (var state in states.Where(s => workspace.FindTab(s.Id) is null))
            workspace.Tabs.Add(new TabViewModel(state));
        foreach (var vm in workspace.Tabs.Where(t => states.All(s => s.Id != t.Id)).ToList())
            workspace.Tabs.Remove(vm);
    }

    private async Task ReopenClosedTabAsync(WorkspaceViewModel workspace)
    {
        if (_closedTabs.TryGetValue(workspace.Id, out var stack) && stack.Count > 0)
        {
            var (url, _) = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            await AddTabAsync(workspace, url);
        }
    }

    private void OnTabStateChanged(WorkspaceViewModel workspace, TabViewModel tab, BrowserTabView view)
    {
        tab.Title = view.CurrentTitle;
        tab.Url = view.CurrentUrl;
        if (!_pending.ContainsKey(workspace.Id))
            _workspaces.UpdateTab(workspace.Id, tab.Id, view.CurrentUrl, view.CurrentTitle);
        if (ActiveWorkspace?.Id == workspace.Id && ActiveTab?.Id == tab.Id) UpdateChrome();
    }

    // ----- Address bar and navigation -----

    private BrowserTabView? ActiveView =>
        ActiveWorkspace is { } w && ActiveTab is { } t &&
        _sessions.TryGetValue(w.Id, out var s) && s.Tabs.TryGetValue(t.Id, out var v) ? v : null;

    private void UpdateChrome()
    {
        var view = ActiveView;
        BackButton.IsEnabled = view?.CanGoBack ?? false;
        ForwardButton.IsEnabled = view?.CanGoForward ?? false;
        if (!AddressBox.IsKeyboardFocused)
            AddressBox.Text = view is null || view.CurrentUrl == "about:blank" ? "" : view.CurrentUrl;
        RefreshBookmarks();
        Title = ActiveWorkspace is { } w
            ? $"{ActiveTab?.Title ?? "MultiSpace Browser"} — {w.Name} · MultiSpace Browser"
            : "MultiSpace Browser";
    }

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ActiveWorkspace is not { } workspace) return;
        e.Handled = true;
        var url = WebPolicy.ResolveAddressInput(AddressBox.Text,
            _workspaces.Config.Settings.SearchEngine);
        if (url is null) return;
        Run(async () =>
        {
            if (ActiveTab is null) await AddTabAsync(workspace, url);
            else
            {
                var view = ViewFor(workspace, ActiveTab);
                if (!view.IsStarted) await ShowTabAsync(workspace, ActiveTab);
                view.Navigate(url);
                view.View.Focus();
            }
        });
    }

    private void OnAddressFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        Dispatcher.BeginInvoke(new Action(() => AddressBox.SelectAll()));

    private void OnBack(object sender, RoutedEventArgs e) => ActiveView?.GoBack();
    private void OnForward(object sender, RoutedEventArgs e) => ActiveView?.GoForward();
    private void OnReload(object sender, RoutedEventArgs e) => ActiveView?.Reload();

    // ----- UI events -----

    private static WorkspaceViewModel? WorkspaceOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as WorkspaceViewModel;
    private static TabViewModel? TabOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as TabViewModel;

    private void OnRenameWorkspace(object sender, RoutedEventArgs e)
    { if (WorkspaceOf(sender) is { } w) Run(() => { RenameWorkspace(w.Id); return Task.CompletedTask; }); }
    private void OnCloseWorkspace(object sender, RoutedEventArgs e)
    { if (WorkspaceOf(sender) is { } w) Run(() => CloseWorkspaceAsync(w)); }
    private void OnRemoveWorkspace(object sender, RoutedEventArgs e)
    { if (WorkspaceOf(sender) is { } w) Run(() => RemoveWorkspaceAsync(w.Id)); }
    private void OnCloseTab(object sender, RoutedEventArgs e)
    {
        if (ActiveWorkspace is { } w && TabOf(sender) is { } t) Run(() => CloseTabAsync(w, t));
    }
    private void OnReloadTab(object sender, RoutedEventArgs e)
    {
        if (ActiveWorkspace is { } w && TabOf(sender) is { } t &&
            _sessions.TryGetValue(w.Id, out var s) && s.Tabs.TryGetValue(t.Id, out var v)) v.Reload();
    }
    private void OnDuplicateTab(object sender, RoutedEventArgs e)
    {
        if (ActiveWorkspace is { } w && TabOf(sender) is { } t) Run(() => AddTabAsync(w, t.Url));
    }

    private void OnClosedWorkspaces(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender };
        foreach (var workspace in _workspaces.Config.Workspaces.Where(w => !w.IsOpen))
        {
            var id = workspace.Id;
            var item = new MenuItem { Header = workspace.Name.Replace("_", "__") };
            MenuItem Child(string header, Action action)
            {
                var child = new MenuItem { Header = header };
                child.Click += (_, _) => Run(() => { action(); return Task.CompletedTask; });
                return child;
            }
            item.Items.Add(Child("Reopen", () => ReopenWorkspace(id)));
            item.Items.Add(Child("Rename...", () => RenameWorkspace(id)));
            item.Items.Add(Child("Remove workspace...", () => Run(() => RemoveWorkspaceAsync(id))));
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = "No closed workspaces", IsEnabled = false });
        menu.IsOpen = true;
    }

    private void OnBackup(object sender, RoutedEventArgs e)
    {
        var dialog = new BackupWindow(_workspaces,
            async id =>
            {
                if (_model.Find(id) is { } vm) await CloseWorkspaceAsync(vm);
                else _workspaces.SetOpen(id, false);
            },
            workspace =>
            {
                var vm = _model.Add(workspace);
                UpdateEmptyText();
                WorkspaceList.SelectedItem = vm;
            }) { Owner = this };
        dialog.ShowDialog();
    }

    private void OnSettings(object sender, RoutedEventArgs e) => Run(() =>
    {
        var dialog = new SettingsWindow(_workspaces) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            ((App)Application.Current).ApplyTheme(_workspaces.Config.Settings.Theme);
            foreach (var session in _sessions.Values)
                foreach (var view in session.Tabs.Values)
                {
                    view.SetZoom(_workspaces.Config.Settings.DefaultZoom);
                    view.SetColorScheme(_workspaces.Config.Settings.Theme);
                }
        }
        return Task.CompletedTask;
    });

    private void OnTabWheel(object sender, MouseWheelEventArgs e)
    {
        if (FindScrollViewer(TabList) is not { } scroll) return;
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if ((child as ScrollViewer ?? FindScrollViewer(child)) is { } found) return found;
        }
        return null;
    }

    private void OnAccelerator(string action)
    {
        if (_shuttingDown || ActiveWorkspace is not { } workspace) return;
        switch (action)
        {
            case "next-tab": SelectRelativeTab(1); break;
            case "previous-tab": SelectRelativeTab(-1); break;
            case "new-tab": Run(() => AddTabAsync(workspace, "about:blank")); break;
            case "reopen-tab": Run(() => ReopenClosedTabAsync(workspace)); break;
            case "close-tab":
                if (ActiveTab is { } tab) Run(() => CloseTabAsync(workspace, tab));
                break;
            case "reload": ActiveView?.Reload(); break;
            case "address": AddressBox.Focus(); break;
            case "bookmark": OnBookmark(this, new RoutedEventArgs()); break;
        }
    }

    private void SelectRelativeTab(int delta)
    {
        if (ActiveWorkspace is not { } workspace || workspace.Tabs.Count == 0) return;
        var current = ActiveTab is { } tab ? workspace.Tabs.IndexOf(tab) : -1;
        var next = ((current + delta) % workspace.Tabs.Count + workspace.Tabs.Count) % workspace.Tabs.Count;
        TabList.SelectedItem = workspace.Tabs[next];
        TabList.ScrollIntoView(workspace.Tabs[next]);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return; // typing in the address bar
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var action = (ctrl, shift, e.Key) switch
        {
            (true, false, Key.Tab) => "next-tab",
            (true, true, Key.Tab) => "previous-tab",
            (true, false, Key.T) => "new-tab",
            (true, true, Key.T) => "reopen-tab",
            (true, false, Key.W) => "close-tab",
            (true, false, Key.R) => "reload",
            (true, false, Key.L) => "address",
            (true, false, Key.D) => "bookmark",
            (false, false, Key.F5) => "reload",
            _ => null,
        };
        if (action is null) return;
        e.Handled = true;
        OnAccelerator(action);
    }


    // ----- Bookmarks, history, downloads, pin/mute, workspace settings -----

    private void RefreshBookmarks()
    {
        BookmarkButtons.Children.Clear();
        if (ActiveWorkspace is not { } workspace || _pending.ContainsKey(workspace.Id))
        {
            BookmarksBar.Visibility = Visibility.Collapsed;
            StarButton.Content = "☆";
            return;
        }
        var bookmarks = _workspaces.Find(workspace.Id).Bookmarks;
        BookmarksBar.Visibility = bookmarks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var bookmark in bookmarks)
        {
            var url = bookmark.Url;
            var button = new Button
            {
                Content = bookmark.Title.Length > 28 ? bookmark.Title[..28] + "…" : bookmark.Title,
                Style = (Style)FindResource("FlatButton"),
                Background = (System.Windows.Media.Brush)FindResource("TabBrush"),
                Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 3, 10, 3),
                ToolTip = url,
            };
            button.Click += (_, _) => Run(() => AddTabAsync(workspace, url));
            var menu = new ContextMenu();
            var remove = new MenuItem { Header = "Remove bookmark" };
            remove.Click += (_, _) =>
            {
                _workspaces.RemoveBookmark(workspace.Id, url);
                RefreshBookmarks();
            };
            menu.Items.Add(remove);
            button.ContextMenu = menu;
            BookmarkButtons.Children.Add(button);
        }
        var current = ActiveTab?.Url;
        StarButton.Content = current is not null && current != "about:blank" &&
                             _workspaces.IsBookmarked(workspace.Id, current) ? "★" : "☆";
    }

    private void OnBookmark(object sender, RoutedEventArgs e)
    {
        if (ActiveWorkspace is not { } workspace || ActiveTab is not { } tab ||
            _pending.ContainsKey(workspace.Id) || tab.Url == "about:blank") return;
        _workspaces.ToggleBookmark(workspace.Id, tab.Url, tab.Title);
        RefreshBookmarks();
    }

    private void OnHistory(object sender, RoutedEventArgs e)
    {
        if (ActiveWorkspace is not { } workspace || _pending.ContainsKey(workspace.Id)) return;
        var dialog = new HistoryWindow(_workspaces, workspace.Id) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.ChosenUrl is { } url)
            Run(() => AddTabAsync(workspace, url));
    }

    private void OnDownloads(object sender, RoutedEventArgs e) =>
        DownloadsPanel.Visibility = DownloadsPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;

    private static void OpenPath(string path, bool folder)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                folder ? "explorer.exe" : path,
                folder ? $"/select,\"{path}\"" : "") { UseShellExecute = true });
        }
        catch (Exception ex) { FileLog.Error("Opening a download failed", ex); }
    }

    private void OnOpenDownload(object sender, RoutedEventArgs e)
    { if ((sender as FrameworkElement)?.DataContext is DownloadViewModel d) OpenPath(d.FilePath, false); }
    private void OnOpenDownloadFolder(object sender, RoutedEventArgs e)
    { if ((sender as FrameworkElement)?.DataContext is DownloadViewModel d) OpenPath(d.FilePath, true); }

    private void OnPinTab(object sender, RoutedEventArgs e)
    {
        if (ActiveWorkspace is not { } workspace || TabOf(sender) is not { } tab ||
            _pending.ContainsKey(workspace.Id)) return;
        _workspaces.SetTabPinned(workspace.Id, tab.Id, !tab.Pinned);
        SyncTabOrder(workspace);
        tab.Refresh();
    }

    private void OnMuteTab(object sender, RoutedEventArgs e)
    {
        if (ActiveWorkspace is not { } workspace || TabOf(sender) is not { } tab) return;
        tab.IsMuted = !tab.IsMuted;
        if (_sessions.TryGetValue(workspace.Id, out var session) &&
            session.Tabs.TryGetValue(tab.Id, out var view))
            view.SetMuted(tab.IsMuted);
    }

    private void SyncTabOrder(WorkspaceViewModel workspace)
    {
        var ordered = workspace.Workspace.Tabs.Select(s => workspace.FindTab(s.Id)).ToList();
        for (var i = 0; i < ordered.Count; i++)
            if (ordered[i] is { } vm && workspace.Tabs.IndexOf(vm) != i)
                workspace.Tabs.Move(workspace.Tabs.IndexOf(vm), i);
    }

    private void OnWorkspaceSettings(object sender, RoutedEventArgs e)
    {
        if (WorkspaceOf(sender) is not { } workspace || _pending.ContainsKey(workspace.Id)) return;
        Microsoft.Web.WebView2.Core.CoreWebView2Profile? profile = null;
        if (_sessions.TryGetValue(workspace.Id, out var session))
            profile = session.Tabs.Values.FirstOrDefault(v => v.IsStarted)?.View.CoreWebView2?.Profile;
        var dialog = new WorkspaceSettingsWindow(_workspaces, workspace.Id, profile) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            workspace.Refresh();
            // Force the rail item to redraw its colour/icon.
            var index = _model.Workspaces.IndexOf(workspace);
            _model.Workspaces.Move(index, index);
        }
    }

    // Drag to reorder tabs.
    private Point _dragStart;
    private TabViewModel? _dragTab;

    private void OnTabDragStart(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _dragTab = (e.OriginalSource as FrameworkElement)?.DataContext as TabViewModel;
    }

    private void OnTabDragMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragTab is null) return;
        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStart.X) < 8) return;
        var tab = _dragTab;
        _dragTab = null;
        DragDrop.DoDragDrop(TabList, tab, DragDropEffects.Move);
    }

    private void OnTabDrop(object sender, DragEventArgs e)
    {
        if (ActiveWorkspace is not { } workspace || _pending.ContainsKey(workspace.Id) ||
            e.Data.GetData(typeof(TabViewModel)) is not TabViewModel tab) return;
        var target = (e.OriginalSource as FrameworkElement)?.DataContext as TabViewModel;
        var index = target is null ? workspace.Tabs.Count - 1 : workspace.Tabs.IndexOf(target);
        _workspaces.ReorderTab(workspace.Id, tab.Id, index);
        SyncTabOrder(workspace);
        TabList.SelectedItem = tab;
    }

    // ----- Shutdown -----

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_readyToClose) return;
        e.Cancel = true;
        if (_shuttingDown) return;
        _shuttingDown = true;
        Run(ShutdownAsync);
    }

    /// <summary>Waits for every workspace browser to exit so sessions reach the disk.</summary>
    private async Task ShutdownAsync()
    {
        try
        {
            Hide();
            _workspaces.Save();
            await Task.WhenAll(_sessions.Keys.ToList().Select(CloseSessionAsync));
            foreach (var unsaved in _pending.Values.ToList()) _workspaces.Discard(unsaved);
            _pending.Clear();
        }
        finally
        {
            try { System.IO.File.Delete(AppPaths.SessionLock); }
            catch (Exception ex) { FileLog.Error("Removing the session lock failed", ex); }
            _readyToClose = true;
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    private void UpdateEmptyText() =>
        EmptyText.Visibility = _model.Workspaces.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private async void Run(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            FileLog.Error("Action failed", ex);
            MessageBox.Show("That did not work:\n\n" + ex.Message, Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Inform(string text) =>
        MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Information);

    private bool Ask(string text, MessageBoxImage image = MessageBoxImage.Question) =>
        MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, image, MessageBoxResult.No)
        == MessageBoxResult.Yes;
}
