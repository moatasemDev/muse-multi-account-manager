using System.IO;
using System.Text.Json;
using System.Windows;
using MuseMultiAccount.Core;
using MuseMultiAccount.Services;

namespace MuseMultiAccount.Views;

/// <summary>
/// Real WebView2 integration test on this PC, using the same WorkspaceSession and
/// BrowserTabView as the app. Local test page and throwaway profiles: no real account.
/// </summary>
public partial class SelfTestWindow : Window
{
    private const string TestHost = "selftest.multispace.invalid";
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
        File.WriteAllText(Path.Combine(site, "index.html"),
            "<!doctype html><title>test</title><p>isolation test</p>");
        var store = new ProfileStorageService(Path.Combine(work, "profiles"));
        var idA = ProfileStorageService.NewId();
        var idB = ProfileStorageService.NewId();
        store.CreateNew(idA);
        store.CreateNew(idB);
        Log($"{DateTimeOffset.Now:u}  {Environment.OSVersion}  WebView2 " +
            Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString());

        var a = await OpenWorkspaceAsync(store.GetPath(idA), site);
        var b = await OpenWorkspaceAsync(store.GetPath(idB), site);
        try
        {
            Check(!string.Equals(a.Session.Environment!.UserDataFolder,
                b.Session.Environment!.UserDataFolder, StringComparison.OrdinalIgnoreCase),
                "separate user data folders");
            Check(a.Tab1.View.CoreWebView2.BrowserProcessId !=
                  b.Tab1.View.CoreWebView2.BrowserProcessId, "separate browser processes");
            Check(await ReadAsync(a.Tab1) == "|" && await ReadAsync(b.Tab1) == "|",
                "new workspaces start empty");

            await WriteAsync(a.Tab1, "alice");
            Check(await ReadAsync(a.Tab2) == "alice|alice",
                "second tab in the same workspace shares the session");
            Check(await ReadAsync(b.Tab1) == "|",
                "other workspace does not see the first sign-in");
            await WriteAsync(b.Tab1, "bob");
            for (var i = 0; i < 10; i++)
                if (await ReadAsync(a.Tab1) != "alice|alice" || await ReadAsync(b.Tab1) != "bob|bob")
                { Check(false, "identity while switching"); break; }
            Check(await ReadAsync(a.Tab2) == "alice|alice" && await ReadAsync(b.Tab1) == "bob|bob",
                "each workspace keeps its own identity");

            // Popups must reuse the opener workspace's environment.
            var popupOpened = new TaskCompletionSource<PopupWindow>();
            a.Session.Policy!.PopupOpened += (_, popup) =>
            {
                popup.Core?.SetVirtualHostNameToFolderMapping(TestHost, site,
                    Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Deny);
                popupOpened.TrySetResult(popup);
            };
            await a.Tab1.View.CoreWebView2.ExecuteScriptAsync(
                $"window.open('https://{TestHost}/index.html','_blank','width=600,height=500')");
            if (await Task.WhenAny(popupOpened.Task, Task.Delay(15000)) == popupOpened.Task)
            {
                var popup = await popupOpened.Task;
                var popupValue = "";
                for (var i = 0; i < 30 && popupValue != "alice|alice"; i++)
                {
                    await Task.Delay(500);
                    try { popupValue = await ReadCoreAsync(popup.Core!); } catch { /* loading */ }
                }
                Check(popupValue == "alice|alice",
                    $"popup inherits its own workspace's sign-in (got '{popupValue}')");
                Check(await ReadAsync(b.Tab1) == "bob|bob", "popup does not touch the other workspace");
                popup.Close();
            }
            else Check(false, "popup inherits its own workspace's sign-in (no popup opened)");

            a.Tab1.View.CoreWebView2.Navigate("file:///C:/Windows/win.ini");
            await Task.Delay(1500);
            Check(a.Tab1.View.CoreWebView2.Source.Contains(TestHost), "file: navigation is blocked");

            await CloseWorkspaceAsync(a);
            await CloseWorkspaceAsync(b);
            a = await OpenWorkspaceAsync(store.GetPath(idA), site);
            b = await OpenWorkspaceAsync(store.GetPath(idB), site);
            Check(await ReadAsync(a.Tab1) == "alice|alice", "workspace A persists after browser restart");
            Check(await ReadAsync(b.Tab1) == "bob|bob", "workspace B persists after browser restart");

            a.Tab1.View.CoreWebView2.CookieManager.DeleteAllCookies();
            await a.Tab1.View.CoreWebView2.ExecuteScriptAsync("localStorage.clear()");
            await Task.Delay(500);
            Check(await ReadAsync(a.Tab1) == "|", "sign-out in A clears A");
            Check(await ReadAsync(b.Tab1) == "bob|bob", "sign-out in A leaves B signed in");

            await CloseWorkspaceAsync(a);
            Check(store.TryDelete(idA) && !store.Exists(idA), "removing A deletes its folder");
            Check(store.Exists(idB) && await ReadAsync(b.Tab1) == "bob|bob", "removing A leaves B intact");
        }
        finally
        {
            await CloseWorkspaceAsync(a);
            await CloseWorkspaceAsync(b);
            if (!store.TryDelete(idB)) Log("note: a temporary test folder is still locked: " + work);
        }
        try { Directory.Delete(work, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log("note: " + ex.Message); }
    }

    private sealed record OpenWorkspace(WorkspaceSession Session, BrowserTabView Tab1, BrowserTabView Tab2);

    private async Task<OpenWorkspace> OpenWorkspaceAsync(string profile, string site)
    {
        var session = new WorkspaceSession(profile, 1.0, "Dark", false, () => this, _ => { });
        var tab1 = session.CreateTab(new BrowserTabState());
        var tab2 = session.CreateTab(new BrowserTabState());
        Host.Children.Add(tab1);
        Host.Children.Add(tab2);
        await session.EnsureEnvironmentAsync();
        foreach (var tab in new[] { tab1, tab2 })
        {
            // Start on about:blank, add the virtual-host mapping, then navigate.
            if (!await session.StartTabAsync(tab))
                throw new InvalidOperationException("A test tab did not start.");
            tab.View.CoreWebView2.SetVirtualHostNameToFolderMapping(TestHost, site,
                Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Deny);
            var loaded = new TaskCompletionSource<bool>();
            void Handler(object? s, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e)
                => loaded.TrySetResult(e.IsSuccess);
            tab.View.CoreWebView2.NavigationCompleted += Handler;
            tab.Navigate($"https://{TestHost}/index.html");
            var ok = await Task.WhenAny(loaded.Task, Task.Delay(30000)) == loaded.Task && await loaded.Task;
            tab.View.CoreWebView2.NavigationCompleted -= Handler;
            if (!ok) throw new InvalidOperationException("The local test page did not load.");
        }
        return new OpenWorkspace(session, tab1, tab2);
    }

    private async Task CloseWorkspaceAsync(OpenWorkspace workspace)
    {
        foreach (var tab in workspace.Session.Tabs.Values.ToList()) Host.Children.Remove(tab);
        await workspace.Session.CloseAsync();
    }

    private static Task WriteAsync(BrowserTabView tab, string who) =>
        tab.View.CoreWebView2.ExecuteScriptAsync(
            $"document.cookie='who={who};max-age=86400;path=/';localStorage.setItem('who','{who}')");

    private static Task<string> ReadAsync(BrowserTabView tab) => ReadCoreAsync(tab.View.CoreWebView2);

    private static async Task<string> ReadCoreAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core) =>
        JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(
            "(document.cookie.match(/who=([a-z]+)/)||['',''])[1]+'|'+(localStorage.getItem('who')||'')")) ?? "";
}
