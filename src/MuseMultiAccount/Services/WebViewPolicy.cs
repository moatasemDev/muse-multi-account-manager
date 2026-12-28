using System.Windows;
using Microsoft.Web.WebView2.Core;
using MuseMultiAccount.Core;
using MuseMultiAccount.Views;

namespace MuseMultiAccount.Services;

/// <summary>
/// Navigation, popup and permission rules for one account. Every popup it opens reuses the
/// account's own environment, so a popup can never land in another account's session.
/// The rules themselves live in <see cref="WebPolicy"/> (Core, unit-tested).
/// </summary>
public sealed class WebViewPolicy(CoreWebView2Environment environment, Window? owner, double zoom)
{
    private readonly List<PopupWindow> _popups = new();

    public IReadOnlyList<PopupWindow> Popups => _popups;

    /// <summary>Raised after a popup browser exists (used by the isolation self-test).</summary>
    public event EventHandler<PopupWindow>? PopupOpened;

    public void Attach(CoreWebView2 core)
    {
        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += (_, e) =>
        {
            if (!WebPolicy.IsNavigationAllowed(e.Uri)) e.Cancel = true;
        };
        core.NewWindowRequested += OnNewWindowRequested;
        core.PermissionRequested += OnPermissionRequested;
    }

    /// <summary>Closes every popup of this account. Call before closing the account browser.</summary>
    public void CloseAllPopups()
    {
        foreach (var popup in _popups.ToList()) popup.Close();
        _popups.Clear();
    }

    private static void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (WebPolicy.IsNavigationAllowed(e.Uri)) return;
        e.Cancel = true;
        // A clicked mailto:/tel: link goes to the operating system; nothing else leaves the app.
        if (e.IsUserInitiated && WebPolicy.IsExternalProtocol(e.Uri))
        {
            try
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(e.Uri) { UseShellExecute = true });
            }
            catch (Exception ex) { FileLog.Error("Opening an external link failed", ex); }
        }
        else
        {
            FileLog.Info("Blocked navigation to a non-web address");
        }
    }

    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (!WebPolicy.IsNavigationAllowed(e.Uri))
        {
            e.Handled = true;
            FileLog.Info("Blocked a popup to a non-web address");
            return;
        }
        var deferral = e.GetDeferral();
        try
        {
            var popup = new PopupWindow(environment, zoom, this) { Owner = owner };
            _popups.Add(popup);
            popup.Closed += (_, _) => _popups.Remove(popup);
            popup.Show();
            if (await popup.InitializeAsync() && popup.Core is { } core)
            {
                e.NewWindow = core; // same environment, same profile, un-navigated
                PopupOpened?.Invoke(this, popup);
            }
            else
            {
                e.Handled = true;
            }
        }
        catch (Exception ex)
        {
            FileLog.Error("Opening a popup failed", ex);
            e.Handled = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private static void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        // Never saved in the profile: a denial today must not silently block Muse tomorrow.
        e.SavesInProfile = false;
        var allowed = WebPolicy.IsPermissionAllowed(e.PermissionKind.ToString(), e.Uri);
        e.State = allowed ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        var host = Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ? uri.Host : "unknown";
        FileLog.Info($"Permission {e.PermissionKind} for {host}: {(allowed ? "allowed" : "denied")}");
    }
}
