using System.IO;
using System.Text.Json;
using System.Windows;
using MuseMultiAccount.Core;
using MuseMultiAccount.Services;

namespace MuseMultiAccount.Views;

/// <summary>
/// Real WebView2 integration test on this PC, using the same BrowserSession as the app.
/// It uses a local test page and throwaway profiles: no Muse, no real account, no real profile.
/// </summary>
public partial class SelfTestWindow : Window
{
    private const string TestHost = "selftest.muse-manager.invalid";
    private int _failures;

    public SelfTestWindow(bool exitWhenDone)
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            try { await RunAsync(); }
            catch (Exception ex)
            {
                _failures++;
                Log("FAIL  self-test stopped: " + ex);
            }
            Log(_failures == 0 ? "\nRESULT: ALL CHECKS PASSED" : $"\nRESULT: {_failures} CHECK(S) FAILED");
            var report = Path.Combine(AppPaths.SelfTest, "selftest-report.txt");
            Directory.CreateDirectory(AppPaths.SelfTest);
            File.WriteAllText(report, Output.Text);
            Log("Report saved to " + report);
            if (exitWhenDone) Application.Current.Shutdown(_failures == 0 ? 0 : 1);
        };
    }

    private void Log(string line) => Output.AppendText(line + Environment.NewLine);

    private void Check(bool passed, string name)
    {
        if (!passed) _failures++;
        Log($"{(passed ? "PASS" : "FAIL")}  {name}");
    }

    private async Task RunAsync()
    {
        var work = Path.Combine(AppPaths.SelfTest, Guid.NewGuid().ToString("N"));
        var site = Path.Combine(work, "site");
        Directory.CreateDirectory(site);
        File.WriteAllText(Path.Combine(site, "index.html"), "<!doctype html><title>test</title><p>isolation test</p>");
        var store = new ProfileStorageService(Path.Combine(work, "profiles"));
        var idA = ProfileStorageService.NewId();
        var idB = ProfileStorageService.NewId();
        store.CreateNew(idA);
        store.CreateNew(idB);
        Log($"{DateTimeOffset.Now:u}  {Environment.OSVersion}  WebView2 " +
            Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString());

        var a = await OpenAsync(store.GetPath(idA), site);
        var b = await OpenAsync(store.GetPath(idB), site);
        try
        {
            Check(!string.Equals(a.View.CoreWebView2.Environment.UserDataFolder,
                b.View.CoreWebView2.Environment.UserDataFolder, StringComparison.OrdinalIgnoreCase), "separate user data folders");
            Check(a.View.CoreWebView2.BrowserProcessId != b.View.CoreWebView2.BrowserProcessId, "separate browser processes");

            Check(await ReadAsync(a) == "|" && await ReadAsync(b) == "|", "new profiles start empty");
            await WriteAsync(a, "alice");
            Check(await ReadAsync(b) == "|", "second profile does not see the first sign-in");
            await WriteAsync(b, "bob");
            for (var i = 0; i < 10; i++)
                if (await ReadAsync(a) != "alice|alice" || await ReadAsync(b) != "bob|bob") { Check(false, "identity while switching"); break; }
            Check(await ReadAsync(a) == "alice|alice" && await ReadAsync(b) == "bob|bob", "each profile keeps its own identity");

            // Popups must reuse the opener account's environment (same sign-in, no other account).
            var policy = new WebViewPolicy(a.Environment!, this, 1.0);
            policy.Attach(a.View.CoreWebView2);
            var popupOpened = new TaskCompletionSource<PopupWindow>();
            policy.PopupOpened += (_, popup) =>
            {
                // The virtual-host mapping is per WebView; the popup needs its own copy
                // before its navigation starts (real sites like muse.ai need no mapping).
                popup.Core?.SetVirtualHostNameToFolderMapping(TestHost, site,
                    Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Deny);
                popupOpened.TrySetResult(popup);
            };
            await a.View.CoreWebView2.ExecuteScriptAsync($"window.open('https://{TestHost}/index.html','_blank')");
            if (await Task.WhenAny(popupOpened.Task, Task.Delay(15000)) == popupOpened.Task)
            {
                var popup = await popupOpened.Task;
                var popupValue = "";
                for (var i = 0; i < 30 && popupValue != "alice|alice"; i++)
                {
                    await Task.Delay(500);
                    try { popupValue = await ReadCoreAsync(popup.Core!); } catch { /* still loading */ }
                }
                Check(popupValue == "alice|alice",
                    $"popup inherits its own account's sign-in (got '{popupValue}' at {popup.Core?.Source})");
                Check(await ReadAsync(b) == "bob|bob", "popup does not touch the other account");
                popup.Close();
            }
            else Check(false, "popup inherits its own account's sign-in (no popup opened)");

            // Local-file navigation from a web page must be refused.
            a.View.CoreWebView2.Navigate("file:///C:/Windows/win.ini");
            await Task.Delay(1500);
            Check(a.View.CoreWebView2.Source.Contains(TestHost), "file: navigation is blocked");

            await a.CloseAsync();
            await b.CloseAsync();
            Host.Children.Clear();
            a = await OpenAsync(store.GetPath(idA), site);
            b = await OpenAsync(store.GetPath(idB), site);
            Check(await ReadAsync(a) == "alice|alice", "profile A persists after browser restart");
            Check(await ReadAsync(b) == "bob|bob", "profile B persists after browser restart");

            a.View.CoreWebView2.CookieManager.DeleteAllCookies();
            await a.View.CoreWebView2.ExecuteScriptAsync("localStorage.clear()");
            await Task.Delay(500);
            Check(await ReadAsync(a) == "|", "sign-out in A clears A");
            Check(await ReadAsync(b) == "bob|bob", "sign-out in A leaves B signed in");

            await a.CloseAsync();
            Check(store.TryDelete(idA) && !store.Exists(idA), "removing A deletes its folder");
            Check(store.Exists(idB) && await ReadAsync(b) == "bob|bob", "removing A leaves B intact");
        }
        finally
        {
            await a.CloseAsync();
            await b.CloseAsync();
            Host.Children.Clear();
            if (!store.TryDelete(idB)) Log("note: a temporary test folder is still locked: " + work);
        }
        try { Directory.Delete(work, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log("note: " + ex.Message); }
    }

    private async Task<BrowserSession> OpenAsync(string profile, string site)
    {
        var session = new BrowserSession(profile);
        Host.Children.Add(session.View);
        await session.InitializeAsync();
        var core = session.View.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(TestHost, site,
            Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Deny);
        var loaded = new TaskCompletionSource<bool>();
        core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
        core.Navigate($"https://{TestHost}/index.html");
        if (await Task.WhenAny(loaded.Task, Task.Delay(30000)) != loaded.Task || !await loaded.Task)
            throw new InvalidOperationException("The local test page did not load.");
        return session;
    }

    private static Task WriteAsync(BrowserSession session, string who) => session.View.CoreWebView2.ExecuteScriptAsync(
        $"document.cookie='who={who};max-age=3600;path=/;secure';localStorage.setItem('who','{who}')");

    /// <summary>"cookie|localStorage" of the test page.</summary>
    private static Task<string> ReadAsync(BrowserSession session) => ReadCoreAsync(session.View.CoreWebView2);

    private static async Task<string> ReadCoreAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core) =>
        JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(
            "(document.cookie.match(/who=([a-z]+)/)||['',''])[1]+'|'+(localStorage.getItem('who')||'')")) ?? "";
}
