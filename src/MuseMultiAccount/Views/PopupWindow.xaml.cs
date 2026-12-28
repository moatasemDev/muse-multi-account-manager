using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MuseMultiAccount.Core;
using MuseMultiAccount.Services;

namespace MuseMultiAccount.Views;

/// <summary>
/// A window.open()/target=_blank popup. It is created on the SAME CoreWebView2Environment
/// as its account tab, so it shares that account's sign-in — and no other account's.
/// </summary>
public partial class PopupWindow : Window
{
    private readonly CoreWebView2Environment _environment;
    private readonly double _zoom;
    private readonly WebViewPolicy _policy;
    private bool _closed;

    public WebView2 View { get; } = new();
    public CoreWebView2? Core => _closed ? null : View.CoreWebView2;

    public PopupWindow(CoreWebView2Environment environment, double zoom, WebViewPolicy policy)
    {
        InitializeComponent();
        _environment = environment;
        _zoom = zoom;
        _policy = policy;
        BrowserHost.Children.Add(View);
        Closed += (_, _) =>
        {
            _closed = true;
            try { View.Dispose(); }
            catch (Exception ex) { FileLog.Error("Disposing a popup failed", ex); }
        };
    }

    /// <summary>False if the user closed the popup while it was starting.</summary>
    public async Task<bool> InitializeAsync()
    {
        await View.EnsureCoreWebView2Async(_environment);
        if (_closed) return false;
        var core = View.CoreWebView2;
        var settings = core.Settings;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        View.ZoomFactor = _zoom;
        _policy.Attach(core);
        core.WindowCloseRequested += (_, _) => Close();
        core.DocumentTitleChanged += (_, _) =>
        {
            if (!_closed && !string.IsNullOrWhiteSpace(core.DocumentTitle)) Title = core.DocumentTitle;
        };
        core.SourceChanged += (_, _) =>
        {
            if (!_closed) AddressBox.Text = core.Source;
        };
        AddressBox.Text = core.Source;
        return true;
    }
}
