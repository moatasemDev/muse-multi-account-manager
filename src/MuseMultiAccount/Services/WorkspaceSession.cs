using System.Windows;
using Microsoft.Web.WebView2.Core;
using MuseMultiAccount.Core;
using MuseMultiAccount.Views;

namespace MuseMultiAccount.Services;

/// <summary>
/// One workspace's live browser: a single CoreWebView2Environment (its own profile folder,
/// cookies and sessions) shared by all its tabs and popups. No other workspace can reach it.
/// </summary>
public sealed class WorkspaceSession(
    string profileDirectory, double zoom, string theme, bool passwordAutosave,
    Func<Window?> owner, Action<string> openTab, string workspaceName = "Workspace",
    Action<MuseMultiAccount.ViewModels.DownloadViewModel>? onDownload = null)
{
    private Task<CoreWebView2Environment>? _environmentTask;
    private CoreWebView2Environment? _environment;
    private WebViewPolicy? _policy;
    private uint _processId;
    private Task? _close;

    public Dictionary<string, BrowserTabView> Tabs { get; } = new();
    public CoreWebView2Environment? Environment => _environment;
    public WebViewPolicy? Policy => _policy;

    public BrowserTabView CreateTab(BrowserTabState state)
    {
        var view = new BrowserTabView(state.Id, state.Url, state.Title, zoom, theme, passwordAutosave);
        Tabs[state.Id] = view;
        return view;
    }

    public async Task<bool> StartTabAsync(BrowserTabView view)
    {
        var environment = await EnsureEnvironmentAsync();
        var started = await view.StartAsync(environment, _policy!);
        if (started && view.View.CoreWebView2 is { } core)
            _processId = core.BrowserProcessId;
        return started;
    }

    public async Task<CoreWebView2Environment> EnsureEnvironmentAsync()
    {
        _environmentTask ??= CreateEnvironmentAsync();
        return await _environmentTask;
    }

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        _environment = await WebViewEnvironmentManager.CreateAsync(profileDirectory);
        _policy = new WebViewPolicy(_environment, owner(), zoom, openTab, workspaceName, onDownload);
        return _environment;
    }

    public void CloseTab(string tabId)
    {
        if (Tabs.Remove(tabId, out var view)) view.Close();
    }

    /// <summary>Disposes every tab and popup, then waits for the browser process to exit.</summary>
    public Task CloseAsync() => _close ??= CloseCoreAsync();

    private async Task CloseCoreAsync()
    {
        _policy?.CloseAllPopups();
        var exited = new TaskCompletionSource();
        void OnExited(object? sender, CoreWebView2BrowserProcessExitedEventArgs args)
        {
            if (args.BrowserProcessId == _processId) exited.TrySetResult();
        }
        var wait = _environment is not null && _processId != 0 && IsRunning(_processId);
        if (wait) _environment!.BrowserProcessExited += OnExited;
        try
        {
            foreach (var view in Tabs.Values.ToList()) view.Close();
            Tabs.Clear();
            if (wait && await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(10))) != exited.Task)
                FileLog.Info("Workspace browser process did not report exit in time");
        }
        finally
        {
            if (wait) _environment!.BrowserProcessExited -= OnExited;
        }
    }

    private static bool IsRunning(uint processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)processId);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
    }
}
