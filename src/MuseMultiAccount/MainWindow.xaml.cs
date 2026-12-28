using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MuseMultiAccount.Core;
using MuseMultiAccount.ViewModels;
using MuseMultiAccount.Views;

namespace MuseMultiAccount;

public partial class MainWindow : Window
{
    private readonly AccountManager _accounts;
    private readonly MainViewModel _model = new();
    /// <summary>At most one view, and so one browser, per account.</summary>
    private readonly Dictionary<string, AccountTabView> _views = new();
    /// <summary>Accounts still initialising; they are not in the configuration yet.</summary>
    private readonly Dictionary<string, MuseAccount> _pending = new();
    /// <summary>Accounts whose browser is shutting down. They cannot be reopened until it has.</summary>
    private readonly HashSet<string> _closing = new();
    private readonly List<Task> _closeTasks = new();
    private bool _shuttingDown;
    private bool _readyToClose;

    public MainWindow(AccountManager accounts)
    {
        _accounts = accounts;
        InitializeComponent();
        DataContext = _model;
        _model.Load(accounts.Config.Accounts);
        UpdateEmptyText();
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ReportConfigurationProblems();
        // Lazy: only the last used account starts now.
        var active = _accounts.Config.ActiveAccountId;
        TabList.SelectedItem = (active is null ? null : _model.Find(active)) ?? _model.Tabs.FirstOrDefault();
    }

    private void ReportConfigurationProblems()
    {
        if (_accounts.LoadStatus == ConfigLoadStatus.RecoveredFromBackup)
            Inform("The account list was damaged and was restored from its backup. No profile was deleted.");

        if (_accounts.LoadStatus == ConfigLoadStatus.Corrupted)
            Inform("The account list and its backup could not be read. A copy of the damaged file was kept in\n" +
                   System.IO.Path.GetDirectoryName(AppPaths.ConfigFile) + "\n\nNo profile was deleted. If you had chosen " +
                   "a custom profile location, select it again in Settings, then restart the app to recover the accounts.");

        var count = _accounts.CountRecoverable();
        if (count == 0) return;
        if (Ask($"{count} saved account profile(s) are on this PC but not in the account list.\n\n" +
                "Add them back? Choosing No keeps the files untouched."))
        {
            _accounts.RecoverProfiles();
            _model.Load(_accounts.Config.Accounts);
            UpdateEmptyText();
        }
    }

    // ----- Adding and showing accounts -----

    private void OnAdd(object sender, RoutedEventArgs e) => Run(AddAccountAsync);

    private async Task AddAccountAsync()
    {
        if (_shuttingDown) return;
        var account = _accounts.CreatePending();
        _pending[account.Id] = account;
        var tab = new TabViewModel(account.Id, account.Name);
        _model.Tabs.Add(tab);
        UpdateEmptyText();
        var view = CreateView(account.Id);
        TabList.SelectedItem = tab;
        TabList.ScrollIntoView(tab);
        await StartViewAsync(account.Id, view);
    }

    private void OnTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (TabList.SelectedItem is not TabViewModel tab || _shuttingDown) return;
        Run(async () =>
        {
            // Never create a second browser on a profile whose previous one is still exiting.
            await WaitWhileClosingAsync(tab.Id);
            if (_shuttingDown || (TabList.SelectedItem as TabViewModel)?.Id != tab.Id) return;
            var isNew = !_views.TryGetValue(tab.Id, out var view);
            view ??= CreateView(tab.Id);
            foreach (var (id, other) in _views) other.SetInForeground(id == tab.Id);
            // Start first: a failed save must not leave a tab that never starts.
            var start = isNew ? StartViewAsync(tab.Id, view) : Task.CompletedTask;
            if (!_pending.ContainsKey(tab.Id)) _accounts.SetActive(tab.Id);
            await start;
        });
    }

    private AccountTabView CreateView(string id)
    {
        var view = new AccountTabView(_accounts.Profiles.GetPath(id),
            _accounts.Config.Settings.DefaultZoom, _accounts.Config.Settings.Theme);
        view.RestartRequested += (_, _) => Run(() => RestartAsync(id));
        view.AcceleratorRequested += (_, action) => OnAccelerator(action, id);
        _views[id] = view;
        BrowserViews.Children.Add(view);
        return view;
    }

    private async Task StartViewAsync(string id, AccountTabView view)
    {
        try
        {
            if (!await view.StartAsync()) return; // closed while starting
            if (_shuttingDown || _views.GetValueOrDefault(id) != view) return;
            if (_pending.Remove(id, out var account))
            {
                account.LastOpenedUtc = DateTimeOffset.UtcNow;
                _accounts.Commit(account); // saved only now that the browser works
            }
            if (_model.Find(id) is { } tab) tab.IsLoaded = true;
            view.SetInForeground((TabList.SelectedItem as TabViewModel)?.Id == id);
        }
        catch (Exception ex)
        {
            FileLog.Error("Account failed to start", ex);
            view.ShowError($"This account could not start.\n\n{ex.Message}\n\nYour other accounts are not affected." +
                (_pending.ContainsKey(id) ? " The new account has not been saved." : ""),
                () => Run(() => RestartAsync(id)));
        }
    }

    /// <summary>Waits (bounded) until this account's previous browser has fully exited.</summary>
    private async Task WaitWhileClosingAsync(string id)
    {
        for (var i = 0; i < 150 && IsBusy(id) && !_shuttingDown; i++)
            await Task.Delay(200);
    }

    private async Task RestartAsync(string id)
    {
        await CloseViewAsync(id);
        await WaitWhileClosingAsync(id);
        if (_shuttingDown || _model.Find(id) is null || _views.ContainsKey(id)) return;
        var view = CreateView(id);
        view.SetInForeground((TabList.SelectedItem as TabViewModel)?.Id == id);
        await StartViewAsync(id, view);
    }

    // ----- Closing, removing, renaming -----

    /// <summary>Returns false if this account is already being closed.</summary>
    private async Task<bool> CloseViewAsync(string id)
    {
        if (_closing.Contains(id)) return false;
        if (!_views.Remove(id, out var view)) return true;
        _closing.Add(id);
        view.Visibility = Visibility.Hidden;
        if (_model.Find(id) is { } tab) tab.IsLoaded = false;
        var task = view.CloseAsync();
        _closeTasks.Add(task);
        try { await task; }
        finally
        {
            _closing.Remove(id);
            _closeTasks.Remove(task);
            BrowserViews.Children.Remove(view);
        }
        return true;
    }

    private async Task CloseTabAsync(TabViewModel tab)
    {
        _model.Tabs.Remove(tab);
        UpdateEmptyText();
        if (_pending.Remove(tab.Id, out var unsaved))
        {
            await CloseViewAsync(tab.Id);
            _accounts.Discard(unsaved); // never finished initialising
        }
        else
        {
            _accounts.SetOpen(tab.Id, false);
            _closing.Add(tab.Id + ":tab");
            try { await CloseViewAsync(tab.Id); }
            finally { _closing.Remove(tab.Id + ":tab"); }
        }
        if (TabList.SelectedItem is null) TabList.SelectedItem = _model.Tabs.LastOrDefault();
    }

    private bool IsBusy(string id) => _closing.Contains(id) || _closing.Contains(id + ":tab");

    private async Task RemoveAccountAsync(string id)
    {
        if (IsBusy(id)) return;
        var pending = _pending.ContainsKey(id);
        var name = pending ? _pending[id].Name : _accounts.Find(id).Name;
        if (!Ask($"Remove \"{name}\"?\n\nThis permanently deletes its sign-in and browsing data on this PC. " +
                 "Your Muse account itself is not deleted.", MessageBoxImage.Warning)) return;

        pending = _pending.ContainsKey(id); // it may have finished starting while the question was open
        if (_model.Find(id) is { } tab)
        {
            if (pending) { await CloseTabAsync(tab); return; }
            _model.Tabs.Remove(tab);
            UpdateEmptyText();
        }
        _closing.Add(id + ":tab");
        try
        {
            await CloseViewAsync(id);
            if (!_accounts.Remove(id))
                Inform("Some files are still in use. They will be deleted the next time the app starts.");
        }
        finally { _closing.Remove(id + ":tab"); }
        if (TabList.SelectedItem is null) TabList.SelectedItem = _model.Tabs.LastOrDefault();
    }

    private void RenameAccount(string id)
    {
        if (_pending.ContainsKey(id)) return;
        var dialog = new RenameWindow(_accounts.Find(id).Name) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        var duplicate = _accounts.Config.Accounts.Any(a => a.Id != id &&
            string.Equals(a.Name, dialog.Value.Trim(), StringComparison.OrdinalIgnoreCase));
        if (duplicate && !Ask("Another account already has this name. Use it anyway?")) return;
        if (_accounts.Rename(id, dialog.Value) && _model.Find(id) is { } tab)
            tab.Name = _accounts.Find(id).Name;
    }

    private void Reopen(string id)
    {
        if (IsBusy(id)) { Inform("This account is still closing. Try again in a moment."); return; }
        if (_model.Find(id) is null)
        {
            _accounts.SetOpen(id, true);
            _model.Tabs.Add(new TabViewModel(id, _accounts.Find(id).Name));
            UpdateEmptyText();
        }
        TabList.SelectedItem = _model.Find(id);
    }

    // ----- UI events -----

    private static TabViewModel? TabOf(object sender) => (sender as FrameworkElement)?.DataContext as TabViewModel;

    private void OnRename(object sender, RoutedEventArgs e) { if (TabOf(sender) is { } t) Run(() => { RenameAccount(t.Id); return Task.CompletedTask; }); }
    private void OnCloseTab(object sender, RoutedEventArgs e) { if (TabOf(sender) is { } t) Run(() => CloseTabAsync(t)); }
    private void OnRemove(object sender, RoutedEventArgs e) { if (TabOf(sender) is { } t) Run(() => RemoveAccountAsync(t.Id)); }
    private void OnReload(object sender, RoutedEventArgs e) { if (TabOf(sender) is { } t && _views.TryGetValue(t.Id, out var v)) v.Reload(); }
    private void OnTabHome(object sender, RoutedEventArgs e) { if (TabOf(sender) is { } t && _views.TryGetValue(t.Id, out var v)) v.GoHome(); }

    private void OnHome(object sender, RoutedEventArgs e)
    {
        if (TabList.SelectedItem is TabViewModel t && _views.TryGetValue(t.Id, out var v)) v.GoHome();
    }

    private void OnClosedAccounts(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender };
        foreach (var account in _accounts.Config.Accounts.Where(a => !a.IsOpen))
        {
            var id = account.Id;
            var item = new MenuItem { Header = account.Name.Replace("_", "__") };
            MenuItem Child(string header, Action action)
            {
                var child = new MenuItem { Header = header };
                child.Click += (_, _) => Run(() => { action(); return Task.CompletedTask; });
                return child;
            }
            item.Items.Add(Child("Reopen", () => Reopen(id)));
            item.Items.Add(Child("Rename...", () => RenameAccount(id)));
            item.Items.Add(Child("Remove account...", () => Run(() => RemoveAccountAsync(id))));
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No closed accounts", IsEnabled = false });
        menu.IsOpen = true;
    }

    private void OnSettings(object sender, RoutedEventArgs e) => Run(() =>
    {
        var dialog = new SettingsWindow(_accounts) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            ((App)Application.Current).ApplyTheme(_accounts.Config.Settings.Theme);
            foreach (var view in _views.Values)
            {
                view.SetZoom(_accounts.Config.Settings.DefaultZoom);
                view.SetColorScheme(_accounts.Config.Settings.Theme);
            }
        }
        return Task.CompletedTask;
    });

    private void OnAccelerator(string action, string fromAccountId)
    {
        if (_shuttingDown) return;
        switch (action)
        {
            case "next": SelectRelativeTab(1); break;
            case "previous": SelectRelativeTab(-1); break;
            case "add": Run(AddAccountAsync); break;
            case "close":
                if (_model.Find(fromAccountId) is { } tab) Run(() => CloseTabAsync(tab));
                break;
            case "reload":
                if (_views.TryGetValue(fromAccountId, out var view)) view.Reload();
                break;
        }
    }

    private void SelectRelativeTab(int delta)
    {
        if (_model.Tabs.Count == 0) return;
        var current = TabList.SelectedItem is TabViewModel tab ? _model.Tabs.IndexOf(tab) : -1;
        var next = ((current + delta) % _model.Tabs.Count + _model.Tabs.Count) % _model.Tabs.Count;
        TabList.SelectedItem = _model.Tabs[next];
        TabList.ScrollIntoView(_model.Tabs[next]);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Same shortcuts as inside the web page, for when the tab bar has focus.
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var action = (ctrl, shift, e.Key) switch
        {
            (true, false, Key.Tab) => "next",
            (true, true, Key.Tab) => "previous",
            (true, false, Key.T) => "add",
            (true, false, Key.W) => "close",
            (true, false, Key.R) => "reload",
            (false, false, Key.F5) => "reload",
            _ => null,
        };
        if (action is null || TabList.SelectedItem is not TabViewModel tab) return;
        e.Handled = true;
        OnAccelerator(action, tab.Id);
    }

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

    /// <summary>Waits for every browser to exit so that sessions reach the disk.</summary>
    private async Task ShutdownAsync()
    {
        try
        {
            Hide();
            var tasks = _views.Values.Select(v => v.CloseAsync()).Concat(_closeTasks).ToList();
            await Task.WhenAll(tasks);
            foreach (var unsaved in _pending.Values.ToList()) _accounts.Discard(unsaved);
            _pending.Clear();
        }
        finally
        {
            _readyToClose = true;
            // Close cannot be called from inside the Closing event, which may still be on the stack.
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    // ----- Helpers -----

    private void UpdateEmptyText() =>
        EmptyText.Visibility = _model.Tabs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Runs a UI action and reports failures instead of losing them.</summary>
    private async void Run(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            FileLog.Error("Action failed", ex);
            MessageBox.Show("That did not work:\n\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Inform(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Information);

    private bool Ask(string text, MessageBoxImage image = MessageBoxImage.Question) =>
        MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, image, MessageBoxResult.No) == MessageBoxResult.Yes;
}
