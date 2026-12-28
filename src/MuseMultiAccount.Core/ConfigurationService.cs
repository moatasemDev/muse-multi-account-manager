using System.Text.Json;

namespace MuseMultiAccount.Core;

public enum ConfigLoadStatus { Ok, FirstRun, RecoveredFromBackup, Corrupted, Migrated }

public sealed class ConfigurationService
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;

    public ConfigurationService(string path) => _path = Path.GetFullPath(path);

    private string Backup => _path + ".bak";

    /// <summary>
    /// A damaged file is copied aside, never discarded. Read errors such as a locked file
    /// are thrown, so that the caller does not overwrite a good configuration.
    /// A version 1 file (Muse accounts) is migrated in memory; profile folders are
    /// neither moved nor renamed, so every saved session survives.
    /// </summary>
    public (AppConfig Config, ConfigLoadStatus Status) Load()
    {
        var mainExists = File.Exists(_path);
        if (mainExists && TryParse(_path, out var config, out var migrated))
            return (config, migrated ? ConfigLoadStatus.Migrated : ConfigLoadStatus.Ok);

        if (mainExists)
        {
            File.Copy(_path, $"{_path}.corrupt-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}", overwrite: true);
            File.Delete(_path); // so that the next Save does not move it over the good backup
        }
        if (File.Exists(Backup) && TryParse(Backup, out var backup, out _))
            return (backup, ConfigLoadStatus.RecoveredFromBackup);

        return (new AppConfig(), mainExists ? ConfigLoadStatus.Corrupted : ConfigLoadStatus.FirstRun);
    }

    public void Save(AppConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, config, Json);
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(_path)) File.Replace(temp, _path, Backup);
        else File.Move(temp, _path);
    }

    private static bool TryParse(string path, out AppConfig config, out bool migrated)
    {
        config = new AppConfig();
        migrated = false;
        try
        {
            var text = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(text);
            var version = doc.RootElement.TryGetProperty("Version", out var v) && v.TryGetInt32(out var n) ? n : 0;
            if (version == 1)
            {
                var legacy = JsonSerializer.Deserialize<LegacyAppConfig>(text, Json);
                if (legacy is null || legacy.Accounts is null || legacy.Settings is null) return false;
                config = Migrate(legacy);
                migrated = true;
                return Validate(config);
            }
            if (version != AppConfig.CurrentVersion) return false;
            var parsed = JsonSerializer.Deserialize<AppConfig>(text, Json);
            if (parsed is null || parsed.Workspaces is null || parsed.Settings is null) return false;
            config = parsed;
            return Validate(config);
        }
        catch (JsonException ex)
        {
            FileLog.Error("Configuration file is not valid JSON", ex);
            return false;
        }
    }

    private static AppConfig Migrate(LegacyAppConfig legacy)
    {
        var config = new AppConfig { Settings = legacy.Settings, ActiveWorkspaceId = legacy.ActiveAccountId };
        foreach (var account in legacy.Accounts)
        {
            var tab = new BrowserTabState { Url = "https://muse.ai/", Title = "Muse" };
            config.Workspaces.Add(new Workspace
            {
                Id = account.Id, // same id, same profile folder: the session is preserved
                Name = account.Name,
                CreatedUtc = account.CreatedUtc,
                LastOpenedUtc = account.LastOpenedUtc,
                IsOpen = account.IsOpen,
                Tabs = new List<BrowserTabState> { tab },
                ActiveTabId = tab.Id,
            });
        }
        return config;
    }

    private static bool Validate(AppConfig config)
    {
        // An invalid or duplicated id could point two workspaces at one profile: reject the file.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var workspace in config.Workspaces)
        {
            if (workspace is null || !ProfileStorageService.IsValidId(workspace.Id) || !seen.Add(workspace.Id))
                return false;
            workspace.Tabs ??= new List<BrowserTabState>();
            workspace.Bookmarks ??= new List<Bookmark>();
            workspace.History ??= new List<HistoryEntry>();
            if (string.IsNullOrWhiteSpace(workspace.Name)) workspace.Name = "Workspace";
            if (string.IsNullOrWhiteSpace(workspace.Color)) workspace.Color = "#306BAC";
            if (string.IsNullOrWhiteSpace(workspace.Icon)) workspace.Icon = "🌐";
            var tabIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tab in workspace.Tabs)
            {
                if (tab is null) return false;
                if (string.IsNullOrWhiteSpace(tab.Id) || !tabIds.Add(tab.Id))
                    tab.Id = Guid.NewGuid().ToString("N");
                if (!WebPolicy.IsNavigationAllowed(tab.Url)) tab.Url = "about:blank";
                if (string.IsNullOrWhiteSpace(tab.Title)) tab.Title = "New tab";
            }
            if (workspace.Tabs.Count == 0)
            {
                var tab = new BrowserTabState();
                workspace.Tabs.Add(tab);
                workspace.ActiveTabId = tab.Id;
            }
            if (workspace.ActiveTabId is null || workspace.Tabs.All(t => t.Id != workspace.ActiveTabId))
                workspace.ActiveTabId = workspace.Tabs[0].Id;
        }
        if (!double.IsFinite(config.Settings.DefaultZoom)) config.Settings.DefaultZoom = 1.0;
        config.Settings.DefaultZoom = Math.Clamp(config.Settings.DefaultZoom, 0.5, 2.0);
        if (config.Settings.Theme is not ("Dark" or "Light")) config.Settings.Theme = "Dark";
        if (config.Settings.SearchEngine is not ("DuckDuckGo" or "Google" or "Bing"))
            config.Settings.SearchEngine = "DuckDuckGo";
        return true;
    }
}
