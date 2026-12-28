namespace MuseMultiAccount.Core;

/// <summary>
/// Pure navigation/permission rules, kept in Core so they are unit-tested without Windows.
/// The WPF layer only translates WebView2 events into these calls.
/// </summary>
public static class WebPolicy
{
    /// <summary>Pages may navigate only over the web. file:, custom schemes and the like are refused.</summary>
    public static bool IsNavigationAllowed(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return false;
        if (uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) return true;
        return Uri.TryCreate(uri, UriKind.Absolute, out var parsed) &&
               parsed.Scheme is "http" or "https" or "blob" or "data";
    }

    /// <summary>Links the operating system may open when the user clicks them (never automatically).</summary>
    public static bool IsExternalProtocol(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var parsed) &&
        parsed.Scheme is "mailto" or "tel";

    public static bool IsMuseOrigin(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var parsed) &&
        parsed.Scheme == "https" &&
        (parsed.Host.Equals("muse.ai", StringComparison.OrdinalIgnoreCase) ||
         parsed.Host.EndsWith(".muse.ai", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Device/clipboard permissions are granted to Muse itself only (voice calls, pasting,
    /// notifications). Every other site — including sign-in pages — is denied, and the caller
    /// must not save the decision in the profile, so a denial never becomes permanent.
    /// Kind names are CoreWebView2PermissionKind member names.
    /// </summary>
    public static bool IsPermissionAllowed(string kind, string? originUri) =>
        IsMuseOrigin(originUri) && kind is
            "Microphone" or "Camera" or "ClipboardRead" or "Notifications" or
            "Autoplay" or "PersistentStorage";
}
