using System.Windows;
using MuseMultiAccount.Core;
using MuseMultiAccount.Services;
using MuseMultiAccount.Views;

namespace MuseMultiAccount;

public partial class App : Application
{
    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        FileLog.Initialize(AppPaths.Logs);
        DispatcherUnhandledException += (_, args) =>
        {
            FileLog.Error("Unhandled UI exception", args.Exception);
            MessageBox.Show("Something went wrong:\n\n" + args.Exception.Message +
                "\n\nDetails are in the log folder (Settings > Open data folder).",
                "MultiSpace Browser", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        WebViewEnvironmentManager.ClearOverrides();

        if (!WebViewEnvironmentManager.IsRuntimeInstalled())
        {
            var answer = MessageBox.Show(
                "The Microsoft Edge WebView2 Runtime is not installed. The app needs it to show web pages.\n\n" +
                "Open Microsoft's download page now?", "WebView2 Runtime missing",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
            Shutdown(2);
            return;
        }

        if (e.Args.Contains("--selftest"))
        {
            var test = new SelfTestWindow(exitWhenDone: e.Args.Contains("--exit"));
            MainWindow = test;
            test.Show();
            return;
        }

        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "user";
        bool isFirst;
        try
        {
            _instance = new Mutex(initiallyOwned: true, @"Global\MuseMultiAccountManager-" + sid, out isFirst);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException)
        {
            // Some locked-down accounts cannot create Global objects; per-session still
            // prevents two instances sharing the same profile folders in this session.
            FileLog.Error("Global single-instance mutex unavailable, using a session mutex", ex);
            _instance = new Mutex(initiallyOwned: true, @"Local\MuseMultiAccountManager-" + sid, out isFirst);
        }
        if (!isFirst)
        {
            MessageBox.Show("MultiSpace Browser is already running.", "MultiSpace Browser");
            Shutdown();
            return;
        }

        try
        {
            var accounts = new WorkspaceManager(new ConfigurationService(AppPaths.ConfigFile), AppPaths.Profiles);
            ApplyTheme(accounts.Config.Settings.Theme);
            // Crash detection: the lock is removed only on a clean shutdown. State is
            // saved on every change, so recovery is just reopening what was there.
            var recovered = System.IO.File.Exists(AppPaths.SessionLock);
            System.IO.Directory.CreateDirectory(AppPaths.Base);
            System.IO.File.WriteAllText(AppPaths.SessionLock,
                DateTimeOffset.UtcNow.ToString("u"));
            if (e.Args.Contains("--ci-seed")) SeedForCi(accounts);
            var window = new MainWindow(accounts, recovered,
                ciVerifyRecovery: e.Args.Contains("--ci-verify-recovery"));
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            FileLog.Error("Startup failed", ex);
            MessageBox.Show("The app could not open its data:\n\n" + ex.Message +
                "\n\nNothing was deleted. Check that the folder is available, then start the app again.\n" + AppPaths.Base,
                "MultiSpace Browser", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>CI only: seeds an isolated test workspace through the normal config path.</summary>
    private static void SeedForCi(WorkspaceManager accounts)
    {
        if (accounts.Config.Workspaces.All(w => w.Name != "CrashTest"))
        {
            var workspace = accounts.CreatePending();
            workspace.Name = "CrashTest";
            workspace.Tabs = new System.Collections.Generic.List<BrowserTabState>
            {
                new() { Url = "https://example.com/", Title = "Example" },
                new() { Url = "https://example.org/docs", Title = "Docs" },
            };
            workspace.ActiveTabId = workspace.Tabs[0].Id;
            accounts.Commit(workspace);
        }
        System.IO.File.WriteAllText(
            System.IO.Path.Combine(AppPaths.Base, "ci-ready.txt"), "ready");
    }

    public void ApplyTheme(string theme)
    {
        var name = theme == "Light" ? "Light" : "Dark";
        Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"Resources/{name}.xaml", UriKind.Relative),
        };
    }
}
