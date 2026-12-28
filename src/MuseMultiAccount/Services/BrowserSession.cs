using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MuseMultiAccount.Core;

namespace MuseMultiAccount.Services;

/// <summary>Owns one WebView2 control and its environment, from initialisation to browser exit.</summary>
public sealed class BrowserSession
{
    private readonly string _profileDirectory;
    private CoreWebView2Environment? _environment;
    private Task? _initialization;
    private Task? _close;
    private uint _processId;

    public WebView2 View { get; } = new();

    /// <summary>Set once initialisation created it. Popups must reuse this exact environment.</summary>
    public CoreWebView2Environment? Environment => _environment;

    public BrowserSession(string profileDirectory) => _profileDirectory = profileDirectory;

    /// <summary>The control must already be in the window. Safe to call more than once.</summary>
    public Task InitializeAsync() => _initialization ??= InitializeCoreAsync();

    private async Task InitializeCoreAsync()
    {
        _environment = await WebViewEnvironmentManager.CreateAsync(_profileDirectory);
        var ensure = View.EnsureCoreWebView2Async(_environment);
        if (await Task.WhenAny(ensure, Task.Delay(TimeSpan.FromSeconds(60))) != ensure)
            throw new TimeoutException("The browser did not start within 60 seconds.");
        await ensure;
        _processId = View.CoreWebView2.BrowserProcessId;

        var settings = View.CoreWebView2.Settings;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
    }

    /// <summary>
    /// Disposes the control and waits for the browser process to exit, so that data is
    /// written to disk and the folder is unlocked. Returns after 10 seconds at most per step.
    /// </summary>
    public Task CloseAsync() => _close ??= CloseCoreAsync();

    private async Task CloseCoreAsync()
    {
        // Disposing during initialisation is unreliable: let it finish or fail first.
        if (_initialization is not null)
        {
            await Task.WhenAny(_initialization, Task.Delay(TimeSpan.FromSeconds(15)));
            if (!_initialization.IsCompleted)
            {
                FileLog.Info("Closing while the browser is still starting");
                // Observe a late failure so it cannot surface as an unhandled exception.
                _ = _initialization.ContinueWith(
                    t => FileLog.Error("Browser start failed after close", t.Exception!.GetBaseException()),
                    TaskContinuationOptions.OnlyOnFaulted);
            }
            else if (_initialization.IsFaulted) _ = _initialization.Exception; // already reported by the caller
        }

        var exited = new TaskCompletionSource();
        void OnExited(object? sender, CoreWebView2BrowserProcessExitedEventArgs args)
        {
            if (args.BrowserProcessId == _processId) exited.TrySetResult();
        }

        var wait = _environment is not null && _processId != 0 && IsRunning(_processId);
        if (wait) _environment!.BrowserProcessExited += OnExited;
        try
        {
            try { View.Dispose(); }
            catch (Exception ex) { FileLog.Error("Disposing the browser control failed", ex); }
            if (wait && await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(10))) != exited.Task)
                FileLog.Info("Browser process did not report exit in time");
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
