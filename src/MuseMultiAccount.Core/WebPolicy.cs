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

    /// <summary>Kept for compatibility: device permissions that may be granted after a prompt.</summary>
    public static bool IsPermissionAllowed(string kind, string? originUri) =>
        IsMuseOrigin(originUri) && kind is
            "Microphone" or "Camera" or "ClipboardRead" or "Notifications" or
            "Autoplay" or "PersistentStorage";

    /// <summary>Permission kinds worth asking the user about; everything else is denied quietly.</summary>
    public static bool ShouldPromptForPermission(string kind, string? originUri) =>
        Uri.TryCreate(originUri, UriKind.Absolute, out var uri) && uri.Scheme == "https" && kind is
            "Microphone" or "Camera" or "ClipboardRead" or "Notifications" or
            "Geolocation" or "Autoplay" or "PersistentStorage" or "MultipleAutomaticDownloads";

    /// <summary>
    /// Turns address-bar text into a URL: full URLs pass through, bare hosts get https,
    /// anything else becomes a search on the chosen engine. Returns null for empty input.
    /// </summary>
    public static string? ResolveAddressInput(string? input, string searchEngine)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0) return null;
        if (text.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) return "about:blank";
        if (Uri.TryCreate(text, UriKind.Absolute, out var absolute) &&
            absolute.Scheme is "http" or "https")
            return absolute.ToString();
        // Bare host like example.com or sub.example.co.uk/path (no spaces, contains a dot).
        if (!text.Contains(' ') && text.Contains('.') &&
            Uri.TryCreate("https://" + text, UriKind.Absolute, out var host) &&
            host.Host.Contains('.') && !host.Host.StartsWith('.') && !host.Host.EndsWith('.'))
            return host.ToString();
        var query = Uri.EscapeDataString(text);
        return searchEngine switch
        {
            "Google" => "https://www.google.com/search?q=" + query,
            "Bing" => "https://www.bing.com/search?q=" + query,
            _ => "https://duckduckgo.com/?q=" + query,
        };
    }
}
