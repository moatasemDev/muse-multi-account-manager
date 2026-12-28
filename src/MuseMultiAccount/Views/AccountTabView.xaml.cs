using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using MuseMultiAccount.Core;
using MuseMultiAccount.Services;

namespace MuseMultiAccount.Views;

public partial class AccountTabView : UserControl
{
    public const string HomeUrl = "https://muse.ai/";

    private readonly string _profileDirectory;
    private readonly double _zoom;
    private readonly CoreWebView2PreferredColorScheme _scheme;
    private BrowserSession? _session;
    private WebViewPolicy? _policy;
    private Action? _retry;
    private bool _closed;
    /// <summary>The browser process is gone; touching CoreWebView2 would throw.</summary>
    private bool _dead;

    private CoreWebView2? Core => _dead || _closed ? null : _session?.View.CoreWebView2;

    public AccountTabView(string profileDirectory, double zoom, string theme)
    {
        InitializeComponent();
        _profileDirectory = profileDirectory;
        _zoom = zoom;
        _scheme = theme == "Light" ? CoreWebView2PreferredColorScheme.Light : CoreWebView2PreferredColorScheme.Dark;
    }

    /// <summary>Raised when the browser process died and the whole view must be rebuilt.</summary>
    public event EventHandler? RestartRequested;

    /// <summary>Tab shortcuts pressed while the web page had focus: next, previous, add, close, reload.</summary>
    public event EventHandler<string>? AcceleratorRequested;

    /// <summary>Returns false if the tab was closed meanwhile; throws if the browser cannot start.</summary>
    public async Task<bool> StartAsync()
    {
        if (_session is not null || _closed) return false;
        ShowMessage("Starting this account...", null);
        _session = new BrowserSession(_profileDirectory);
        // Hidden, not Collapsed: the control needs a real window while it initialises.
        _session.View.Visibility = Visibility.Hidden;
        BrowserHost.Children.Add(_session.View);
        try { await _session.InitializeAsync(); }
        catch when (_closed) { return false; }
        if (_closed) return false;

        var core = _session.View.CoreWebView2;
        core.Profile.PreferredColorScheme = _scheme;
        _session.View.ZoomFactor = _zoom;
        // Popups, permissions and navigation rules for this account only.
        _policy = new WebViewPolicy(_session.Environment!, Window.GetWindow(this), _zoom);
        _policy.Attach(core);
        // WebView2 forwards browser accelerator keys (F5, Ctrl+R, ...) as WPF key events.
        _session.View.PreviewKeyDown += OnWebKeyDown;
        _session.View.KeyDown += OnWebKeyDown;
        core.NavigationCompleted += OnNavigationCompleted;
        core.ProcessFailed += OnProcessFailed;
        ShowBrowser();
        core.Navigate(HomeUrl);
        return true;
    }

    public async Task CloseAsync()
    {
        _closed = true;
        _policy?.CloseAllPopups(); // a popup must not outlive its account
        if (_session is null) return;
        await _session.CloseAsync();
        BrowserHost.Children.Clear();
    }

    public void SetColorScheme(string theme)
    {
        if (Core is { } core)
            core.Profile.PreferredColorScheme = theme == "Light"
                ? CoreWebView2PreferredColorScheme.Light
                : CoreWebView2PreferredColorScheme.Dark;
    }

    private void OnWebKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Handled) return;
        var modifiers = System.Windows.Input.Keyboard.Modifiers;
        var ctrl = modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control);
        var shift = modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift);
        var action = (ctrl, shift, e.Key) switch
        {
            (true, false, System.Windows.Input.Key.Tab) => "next",
            (true, true, System.Windows.Input.Key.Tab) => "previous",
            (true, false, System.Windows.Input.Key.T) => "add",
            (true, false, System.Windows.Input.Key.W) => "close",
            (true, false, System.Windows.Input.Key.R) => "reload",
            (false, false, System.Windows.Input.Key.F5) => "reload",
            _ => null,
        };
        if (action is null) return;
        e.Handled = true;
        // The browser process is blocked while this handler runs: queue the work.
        Dispatcher.BeginInvoke(new Action(() => AcceleratorRequested?.Invoke(this, action)));
    }

    public void GoHome() => Core?.Navigate(HomeUrl);

    public void Reload() => Core?.Reload();

    public void SetZoom(double zoom)
    {
        if (Core is not null) _session!.View.ZoomFactor = zoom;
    }

    /// <summary>Lets the runtime release memory in background tabs; the session stays signed in.</summary>
    public void SetInForeground(bool foreground)
    {
        Visibility = foreground ? Visibility.Visible : Visibility.Hidden;
        if (Core is { } core)
            core.MemoryUsageTargetLevel = foreground
                ? CoreWebView2MemoryUsageTargetLevel.Normal
                : CoreWebView2MemoryUsageTargetLevel.Low;
    }

    public void ShowError(string message, Action retry) => ShowMessage(message, retry);

    private void ShowMessage(string message, Action? retry)
    {
        if (_session is not null) _session.View.Visibility = Visibility.Hidden;
        Message.Text = message;
        _retry = retry;
        RetryButton.Visibility = retry is null ? Visibility.Collapsed : Visibility.Visible;
        Panel.Visibility = Visibility.Visible;
    }

    private void ShowBrowser()
    {
        Panel.Visibility = Visibility.Collapsed;
        _session!.View.Visibility = Visibility.Visible;
    }

    private void OnRetry(object sender, RoutedEventArgs e) => _retry?.Invoke();

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_closed) return;
        // A status code means the server answered, so its own error page is the better one.
        if (e.IsSuccess || e.HttpStatusCode != 0 ||
            e.WebErrorStatus is CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ConnectionAborted)
        {
            if (e.IsSuccess) ShowBrowser();
            return;
        }
        FileLog.Info($"Navigation failed: {e.WebErrorStatus}");
        ShowMessage($"Muse could not be reached ({e.WebErrorStatus}). Check your internet connection. " +
                    "You have not been signed out.", () => { ShowBrowser(); Reload(); });
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (_closed) return;
        FileLog.Info($"Browser process failed: {e.ProcessFailedKind} {e.Reason}");
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            // Hide first: ShowMessage touches the control, and nothing may use it afterwards.
            ShowMessage("This account's browser stopped unexpectedly. Its saved data is kept.",
                () => RestartRequested?.Invoke(this, EventArgs.Empty));
            _dead = true;
        }
        else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            ShowMessage("The page crashed.", () => { ShowBrowser(); Reload(); });
    }
}
