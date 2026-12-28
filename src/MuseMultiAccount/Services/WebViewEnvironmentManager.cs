using System.IO;
using Microsoft.Web.WebView2.Core;

namespace MuseMultiAccount.Services;

/// <summary>One CoreWebView2Environment per account, each with its own user data folder.</summary>
public static class WebViewEnvironmentManager
{
    /// <summary>These variables override what the app passes and could merge every account into one folder.</summary>
    public static void ClearOverrides()
    {
        foreach (var name in new[]
        {
            "WEBVIEW2_USER_DATA_FOLDER", "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", "WEBVIEW2_RELEASE_CHANNEL_PREFERENCE",
        })
            Environment.SetEnvironmentVariable(name, null);
    }

    public static bool IsRuntimeInstalled()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (WebView2RuntimeNotFoundException) { return false; }
    }

    public static async Task<CoreWebView2Environment> CreateAsync(string profileDirectory)
    {
        if (!Directory.Exists(profileDirectory))
            throw new DirectoryNotFoundException("The profile folder is missing: " + profileDirectory);

        var options = new CoreWebView2EnvironmentOptions
        {
            // Otherwise the Windows sign-in could appear in every account.
            AllowSingleSignOnUsingOSPrimaryAccount = false,
        };
        var create = CoreWebView2Environment.CreateAsync(null, profileDirectory, options);
        if (await Task.WhenAny(create, Task.Delay(TimeSpan.FromSeconds(60))) != create)
            throw new TimeoutException("The browser environment did not start within 60 seconds.");
        var environment = await create;

        // A machine policy can force another folder. Refuse rather than share sessions.
        var actual = Path.GetFullPath(environment.UserDataFolder);
        var expected = Path.GetFullPath(profileDirectory) + Path.DirectorySeparatorChar;
        if (!(actual + Path.DirectorySeparatorChar).StartsWith(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Windows or an administrator policy redirected the browser data folder, so accounts cannot be kept separate.");
        return environment;
    }
}
