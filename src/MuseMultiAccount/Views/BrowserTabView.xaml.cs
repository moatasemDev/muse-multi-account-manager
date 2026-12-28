using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MuseMultiAccount.Core;
using MuseMultiAccount.Services;

namespace MuseMultiAccount.Views;

/// <summary>One tab: a WebView2 control on its workspace's shared environment.</summary>
public partial class BrowserTabView : UserControl
{
    private static readonly (string Name, string Url)[] Sites =
    {
        ("ChatGPT", "https://chatgpt.com/"), ("Claude", "https://claude.ai/"),
        ("Muse", "https://muse.ai/"), ("Google", "https://www.google.com/"),
        ("Gmail", "https://mail.google.com/"), ("GitHub", "https://github.com/"),
        ("Supabase", "https://supabase.com/dashboard"), ("Figma", "https://www.figma.com/"),
    };

    private readonly double _zoom;
    private readonly CoreWebView2PreferredColorScheme _scheme;
    private readonly bool _passwordAutosave;
    private Action? _retry;
    private bool _closed;
    private bool _dead;
    private bool _started;

    public WebView2 View { get; } = new();
    public string TabId { get; }
    public string CurrentUrl { get; private set; }
    public string CurrentTitle { get; private set; }
    public bool CanGoBack => Core?.CanGoBack ?? false;
    public bool CanGoForward => Core?.CanGoForward ?? false;
    public bool IsStarted => _started;
    private CoreWebView2? Core => _dead || _closed ? null : View.CoreWebView2;

    public event EventHandler? StateChanged;
    public event EventHandler? RestartRequested;
    public event EventHandler<string>? AcceleratorRequested;
    public event EventHandler<string>? Navigated; // main-frame URL after completion

    public BrowserTabView(string tabId, string url, string title, double zoom, string theme,
        bool passwordAutosave)
    {
        InitializeComponent();
        TabId = tabId;
        CurrentUrl = url;
        CurrentTitle = title;
        _zoom = zoom;
        _passwordAutosave = passwordAutosave;
        _scheme = theme == "Light" ? CoreWebView2PreferredColorScheme.Light
                                    : CoreWebView2PreferredColorScheme.Dark;
        foreach (var (name, site) in Sites)
        {
            var button = new Button
            {
                Content = name, Margin = new Thickness(5), Padding = new Thickness(18, 10, 18, 10),
                Style = (Style)FindResource("FlatButton"),
                Background = (System.Windows.Media.Brush)FindResource("TabBrush"),
            };
            button.Click += (_, _) => Navigate(site);
            Shortcuts.Children.Add(button);
        }
        UpdateNewTabPanel();
    }

    /// <summary>The control must already be in the window. Returns false if closed meanwhile.</summary>
    public async Task<bool> StartAsync(CoreWebView2Environment environment, WebViewPolicy policy)
    {
        if (_started || _closed) return _started;
        View.Visibility = Visibility.Hidden; // needs a real window while it initialises
        BrowserHost.Children.Add(View);
        try
        {
            var ensure = View.EnsureCoreWebView2Async(environment);
            if (await Task.WhenAny(ensure, Task.Delay(TimeSpan.FromSeconds(60))) != ensure)
                throw new TimeoutException("The browser did not start within 60 seconds.");
            await ensure;
        }
        catch when (_closed) { return false; }
        if (_closed) return false;

        var core = View.CoreWebView2;
        core.Profile.PreferredColorScheme = _scheme;
        View.ZoomFactor = _zoom;
        var settings = core.Settings;
        settings.IsPasswordAutosaveEnabled = _passwordAutosave;
        settings.IsGeneralAutofillEnabled = _passwordAutosave;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        policy.Attach(core);
        View.PreviewKeyDown += OnWebKeyDown;
        View.KeyDown += OnWebKeyDown;
        core.SourceChanged += (_, _) => SyncFromCore();
        core.DocumentTitleChanged += (_, _) => SyncFromCore();
        core.HistoryChanged += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
        core.NavigationCompleted += OnNavigationCompleted;
        core.ProcessFailed += OnProcessFailed;
        core.ContainsFullScreenElementChanged += (_, _) =>
        {
            if (Window.GetWindow(this) is { } window)
            {
                if (core.ContainsFullScreenElement)
                {
                    window.WindowStyle = WindowStyle.None;
                    window.WindowState = WindowState.Maximized;
                }
                else
                {
                    window.WindowStyle = WindowStyle.SingleBorderWindow;
                    window.WindowState = WindowState.Normal;
                }
            }
        };
        _started = true;
        ShowBrowser();
        if (CurrentUrl != "about:blank") core.Navigate(CurrentUrl);
        else UpdateNewTabPanel();
        return true;
    }

    public void Navigate(string url)
    {
        if (!WebPolicy.IsNavigationAllowed(url)) return;
        CurrentUrl = url;
        UpdateNewTabPanel();
        Core?.Navigate(url);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void GoBack() { if (CanGoBack) Core?.GoBack(); }
    public void GoForward() { if (CanGoForward) Core?.GoForward(); }
    public void Reload() => Core?.Reload();
    public void Stop() => Core?.Stop();
    public void SetZoom(double zoom) { if (Core is not null) View.ZoomFactor = zoom; }
    public void SetMuted(bool muted) { if (Core is { } core) core.IsMuted = muted; }

    public void SetColorScheme(string theme)
    {
        if (Core is { } core)
            core.Profile.PreferredColorScheme = theme == "Light"
                ? CoreWebView2PreferredColorScheme.Light : CoreWebView2PreferredColorScheme.Dark;
    }

    public void SetInForeground(bool foreground)
    {
        Visibility = foreground ? Visibility.Visible : Visibility.Hidden;
        if (Core is { } core)
            core.MemoryUsageTargetLevel = foreground
                ? CoreWebView2MemoryUsageTargetLevel.Normal
                : CoreWebView2MemoryUsageTargetLevel.Low;
    }

    public void ShowError(string message, Action retry)
    {
        View.Visibility = Visibility.Hidden;
        NewTabPanel.Visibility = Visibility.Collapsed;
        Message.Text = message;
        _retry = retry;
        RetryButton.Visibility = Visibility.Visible;
        Panel.Visibility = Visibility.Visible;
    }

    public void Close()
    {
        _closed = true;
        try { View.Dispose(); }
        catch (Exception ex) { FileLog.Error("Disposing a tab failed", ex); }
        BrowserHost.Children.Clear();
    }

    private void ShowBrowser()
    {
        Panel.Visibility = Visibility.Collapsed;
        View.Visibility = Visibility.Visible;
        UpdateNewTabPanel();
    }

    private void UpdateNewTabPanel() =>
        NewTabPanel.Visibility = CurrentUrl == "about:blank" && Panel.Visibility != Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;

    private void SyncFromCore()
    {
        if (_closed || Core is not { } core) return;
        if (!string.IsNullOrEmpty(core.Source) && core.Source != "about:blank")
            CurrentUrl = core.Source;
        if (!string.IsNullOrWhiteSpace(core.DocumentTitle))
            CurrentTitle = core.DocumentTitle;
        UpdateNewTabPanel();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnRetry(object sender, RoutedEventArgs e) => _retry?.Invoke();

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_closed) return;
        SyncFromCore();
        if (e.IsSuccess)
        {
            ShowBrowser();
            Navigated?.Invoke(this, CurrentUrl);
            return;
        }
        if (e.HttpStatusCode != 0 ||
            e.WebErrorStatus is CoreWebView2WebErrorStatus.OperationCanceled
                or CoreWebView2WebErrorStatus.ConnectionAborted)
            return; // the site's own error page is the better one
        FileLog.Info($"Navigation failed: {e.WebErrorStatus}");
        ShowError($"This page could not be reached ({e.WebErrorStatus}). Check your internet " +
                  "connection. Your sign-ins are kept.",
            () => { ShowBrowser(); Reload(); });
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (_closed) return;
        FileLog.Info($"Browser process failed: {e.ProcessFailedKind} {e.Reason}");
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            ShowError("This workspace's browser stopped unexpectedly. Its saved data is kept.",
                () => RestartRequested?.Invoke(this, EventArgs.Empty));
            _dead = true;
        }
        else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            ShowError("The page crashed.", () => { ShowBrowser(); Reload(); });
    }

    private void OnWebKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Handled) return;
        var modifiers = System.Windows.Input.Keyboard.Modifiers;
        var ctrl = modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control);
        var shift = modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift);
        var action = (ctrl, shift, e.Key) switch
        {
            (true, false, System.Windows.Input.Key.Tab) => "next-tab",
            (true, true, System.Windows.Input.Key.Tab) => "previous-tab",
            (true, false, System.Windows.Input.Key.T) => "new-tab",
            (true, true, System.Windows.Input.Key.T) => "reopen-tab",
            (true, false, System.Windows.Input.Key.W) => "close-tab",
            (true, false, System.Windows.Input.Key.R) => "reload",
            (true, false, System.Windows.Input.Key.L) => "address",
            (false, false, System.Windows.Input.Key.F5) => "reload",
            _ => null,
        };
        if (action is null) return;
        e.Handled = true;
        Dispatcher.BeginInvoke(new Action(() => AcceleratorRequested?.Invoke(this, action)));
    }
}
