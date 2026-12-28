using System.Windows;
using Microsoft.Web.WebView2.Core;
using MuseMultiAccount.Core;
using MuseMultiAccount.Views;

namespace MuseMultiAccount.Services;

/// <summary>
/// Navigation, popup and permission rules for one workspace. Popups and new tabs reuse the
/// workspace's own environment, so they can never land in another workspace's session.
/// </summary>
public sealed class WebViewPolicy(
    CoreWebView2Environment environment, Window? owner, double zoom, Action<string> openTab)
{
    private readonly List<PopupWindow> _popups = new();

    public IReadOnlyList<PopupWindow> Popups => _popups;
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

    public void CloseAllPopups()
    {
        foreach (var popup in _popups.ToList()) popup.Close();
        _popups.Clear();
    }

    private static void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (WebPolicy.IsNavigationAllowed(e.Uri)) return;
        e.Cancel = true;
        if (e.IsUserInitiated && WebPolicy.IsExternalProtocol(e.Uri))
        {
            try
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(e.Uri) { UseShellExecute = true });
            }
            catch (Exception ex) { FileLog.Error("Opening an external link failed", ex); }
        }
        else FileLog.Info("Blocked navigation to a non-web address");
    }

    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (!WebPolicy.IsNavigationAllowed(e.Uri))
        {
            e.Handled = true;
            FileLog.Info("Blocked a popup to a non-web address");
            return;
        }
        // Plain target=_blank links become a tab in this workspace. A window.open with
        // size/position is an auth-style popup and keeps its opener relationship.
        var features = e.WindowFeatures;
        if (!features.HasSize && !features.HasPosition)
        {
            e.Handled = true;
            openTab(e.Uri);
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
                e.NewWindow = core;
                PopupOpened?.Invoke(this, popup);
            }
            else e.Handled = true;
        }
        catch (Exception ex)
        {
            FileLog.Error("Opening a popup failed", ex);
            e.Handled = true;
        }
        finally { deferral.Complete(); }
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        var kind = e.PermissionKind.ToString();
        var host = Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ? uri.Host : "unknown";
        if (!WebPolicy.ShouldPromptForPermission(kind, e.Uri))
        {
            e.SavesInProfile = false;
            e.State = CoreWebView2PermissionState.Deny;
            FileLog.Info($"Permission {kind} for {host}: denied");
            return;
        }
        if (kind is "Autoplay" or "PersistentStorage")
        {
            e.SavesInProfile = false;
            e.State = CoreWebView2PermissionState.Allow;
            return;
        }
        var label = kind switch
        {
            "Microphone" => "use your microphone",
            "Camera" => "use your camera",
            "ClipboardRead" => "read your clipboard",
            "Notifications" => "send notifications",
            "Geolocation" => "know your location",
            "MultipleAutomaticDownloads" => "download multiple files",
            _ => "use " + kind,
        };
        var answer = MessageBox.Show(owner,
            $"Allow {host} to {label}?\n\nThis choice is remembered for this workspace only.",
            "Site permission", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        e.SavesInProfile = true; // remembered in this workspace profile, resettable in settings
        e.State = answer == MessageBoxResult.Yes
            ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        FileLog.Info($"Permission {kind} for {host}: {e.State}");
    }
}
