namespace MuseMultiAccount.Core;

/// <summary>Workspace metadata, tab state, and the rules for creating and removing workspaces.</summary>
public sealed class WorkspaceManager
{
    public const int MaxNameLength = 40;
    public const int MaxHistoryEntries = 1000;
    private static readonly string[] Palette =
        { "#306BAC", "#6F9CEB", "#918EF4", "#2E9E7B", "#E08A2E", "#D65C7A", "#4FA3A5", "#8A6FD6" };
    private readonly ConfigurationService _configuration;
    private readonly HashSet<string> _pendingNames = new(StringComparer.OrdinalIgnoreCase);

    public AppConfig Config { get; }
    public ProfileStorageService Profiles { get; private set; }
    public string DefaultProfilesRoot { get; }
    public ConfigLoadStatus LoadStatus { get; }

    public WorkspaceManager(ConfigurationService configuration, string defaultProfilesRoot)
    {
        _configuration = configuration;
        DefaultProfilesRoot = defaultProfilesRoot;
        (Config, LoadStatus) = configuration.Load();
        Profiles = new ProfileStorageService(Config.Settings.ProfilesRoot ?? defaultProfilesRoot);

        // A removal interrupted before the configuration was saved. Check before purging,
        // because the marker disappears with the folder.
        var removed = Config.Workspaces.RemoveAll(w => Profiles.IsMarkedForDeletion(w.Id));
        Profiles.PurgePending();
        if (removed > 0 || LoadStatus is ConfigLoadStatus.RecoveredFromBackup or ConfigLoadStatus.Migrated)
            Save();
    }

    public void Save() => _configuration.Save(Config);

    public Workspace Find(string id) =>
        Config.Workspaces.FirstOrDefault(w => w.Id == id) ?? throw new KeyNotFoundException("Unknown workspace.");

    public string NextDefaultName()
    {
        for (var n = 1; ; n++)
        {
            var name = $"Workspace {n}";
            if (!_pendingNames.Contains(name) &&
                !Config.Workspaces.Any(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)))
                return name;
        }
    }

    /// <summary>Creates the folder only. Nothing is saved until <see cref="Commit"/>.</summary>
    public Workspace CreatePending()
    {
        var tab = new BrowserTabState();
        var workspace = new Workspace
        {
            Id = ProfileStorageService.NewId(),
            Name = NextDefaultName(),
            Color = Palette[Config.Workspaces.Count % Palette.Length],
            CreatedUtc = DateTimeOffset.UtcNow,
            Tabs = new List<BrowserTabState> { tab },
            ActiveTabId = tab.Id,
        };
        Profiles.CreateNew(workspace.Id);
        _pendingNames.Add(workspace.Name);
        return workspace;
    }

    public void Commit(Workspace workspace)
    {
        Profiles.MarkAsAccount(workspace.Id);
        _pendingNames.Remove(workspace.Name);
        Config.Workspaces.Add(workspace);
        Config.ActiveWorkspaceId = workspace.Id;
        Save();
    }

    /// <summary>Abandons a workspace that never initialised. Refuses saved workspaces.</summary>
    /// <summary>Adds an imported/restored workspace whose profile folder already exists.</summary>
    public void Adopt(Workspace workspace)
    {
        Profiles.MarkAsAccount(workspace.Id);
        Config.Workspaces.Add(workspace);
        Config.ActiveWorkspaceId = workspace.Id;
        Save();
    }

    public void Discard(Workspace workspace)
    {
        if (Config.Workspaces.Any(w => w.Id == workspace.Id))
            throw new InvalidOperationException("A saved workspace cannot be discarded.");
        _pendingNames.Remove(workspace.Name);
        Profiles.MarkForDeletion(workspace.Id);
        Profiles.TryDelete(workspace.Id);
    }

    public bool Rename(string id, string? newName)
    {
        var name = new string((newName ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0) return false;
        if (name.Length > MaxNameLength) name = name[..MaxNameLength].TrimEnd();
        Find(id).Name = name;
        Save();
        return true;
    }

    public void SetAppearance(string id, string? color, string? icon)
    {
        var workspace = Find(id);
        if (!string.IsNullOrWhiteSpace(color)) workspace.Color = color;
        if (!string.IsNullOrWhiteSpace(icon)) workspace.Icon = icon.Trim();
        Save();
    }

    public void SetOpen(string id, bool open)
    {
        Find(id).IsOpen = open;
        if (!open && Config.ActiveWorkspaceId == id) Config.ActiveWorkspaceId = null;
        Save();
    }

    public void SetActive(string id)
    {
        var workspace = Find(id);
        workspace.IsOpen = true;
        workspace.LastOpenedUtc = DateTimeOffset.UtcNow;
        Config.ActiveWorkspaceId = id;
        Save();
    }

    // ----- Tabs (state only; the UI owns the live WebView2 controls) -----

    public BrowserTabState AddTab(string workspaceId, string url = "about:blank", string title = "New tab")
    {
        var workspace = Find(workspaceId);
        var tab = new BrowserTabState
        {
            Url = WebPolicy.IsNavigationAllowed(url) ? url : "about:blank",
            Title = string.IsNullOrWhiteSpace(title) ? "New tab" : title,
        };
        workspace.Tabs.Add(tab);
        workspace.ActiveTabId = tab.Id;
        Save();
        return tab;
    }

    public void CloseTab(string workspaceId, string tabId)
    {
        var workspace = Find(workspaceId);
        var index = workspace.Tabs.FindIndex(t => t.Id == tabId);
        if (index < 0) return;
        workspace.Tabs.RemoveAt(index);
        if (workspace.Tabs.Count == 0)
        {
            var tab = new BrowserTabState();
            workspace.Tabs.Add(tab);
            workspace.ActiveTabId = tab.Id;
        }
        else if (workspace.ActiveTabId == tabId)
        {
            workspace.ActiveTabId = workspace.Tabs[Math.Min(index, workspace.Tabs.Count - 1)].Id;
        }
        Save();
    }

    public void SetActiveTab(string workspaceId, string tabId)
    {
        var workspace = Find(workspaceId);
        if (workspace.Tabs.Any(t => t.Id == tabId))
        {
            workspace.ActiveTabId = tabId;
            Save();
        }
    }

    public void UpdateTab(string workspaceId, string tabId, string url, string title)
    {
        var workspace = Find(workspaceId);
        var tab = workspace.Tabs.FirstOrDefault(t => t.Id == tabId);
        if (tab is null) return;
        if (WebPolicy.IsNavigationAllowed(url)) tab.Url = url;
        if (!string.IsNullOrWhiteSpace(title)) tab.Title = title.Trim();
        Save();
    }

    public void RecordHistory(string workspaceId, string url, string title)
    {
        if (!WebPolicy.IsNavigationAllowed(url) || url == "about:blank") return;
        var workspace = Find(workspaceId);
        workspace.History.RemoveAll(h => h.Url == url);
        workspace.History.Insert(0, new HistoryEntry
        {
            Url = url,
            Title = string.IsNullOrWhiteSpace(title) ? url : title.Trim(),
            VisitedUtc = DateTimeOffset.UtcNow,
        });
        if (workspace.History.Count > MaxHistoryEntries)
            workspace.History.RemoveRange(MaxHistoryEntries, workspace.History.Count - MaxHistoryEntries);
        Save();
    }

    // ----- Bookmarks and history -----

    public bool ToggleBookmark(string workspaceId, string url, string title)
    {
        var workspace = Find(workspaceId);
        var existing = workspace.Bookmarks.FirstOrDefault(b => b.Url == url);
        if (existing is not null) workspace.Bookmarks.Remove(existing);
        else workspace.Bookmarks.Add(new Bookmark
        {
            Url = url,
            Title = string.IsNullOrWhiteSpace(title) ? url : title.Trim(),
        });
        Save();
        return existing is null;
    }

    public void RemoveBookmark(string workspaceId, string url)
    {
        Find(workspaceId).Bookmarks.RemoveAll(b => b.Url == url);
        Save();
    }

    public bool IsBookmarked(string workspaceId, string url) =>
        Find(workspaceId).Bookmarks.Any(b => b.Url == url);

    public void ClearHistory(string workspaceId)
    {
        Find(workspaceId).History.Clear();
        Save();
    }

    public void SetTabPinned(string workspaceId, string tabId, bool pinned)
    {
        var workspace = Find(workspaceId);
        var tab = workspace.Tabs.FirstOrDefault(t => t.Id == tabId);
        if (tab is null) return;
        tab.Pinned = pinned;
        // Pinned tabs stay first, keeping their relative order.
        workspace.Tabs = workspace.Tabs.OrderByDescending(t => t.Pinned).ToList();
        Save();
    }

    public void ReorderTab(string workspaceId, string tabId, int newIndex)
    {
        var workspace = Find(workspaceId);
        var oldIndex = workspace.Tabs.FindIndex(t => t.Id == tabId);
        if (oldIndex < 0) return;
        var tab = workspace.Tabs[oldIndex];
        workspace.Tabs.RemoveAt(oldIndex);
        newIndex = Math.Clamp(newIndex, 0, workspace.Tabs.Count);
        // A tab may not cross the pinned boundary by dragging.
        var pinnedCount = workspace.Tabs.Count(t => t.Pinned);
        newIndex = tab.Pinned ? Math.Min(newIndex, pinnedCount) : Math.Max(newIndex, pinnedCount);
        workspace.Tabs.Insert(newIndex, tab);
        Save();
    }

    /// <summary>
    /// The caller must have confirmed with the user and closed this workspace's browsers.
    /// Returns false if the files are still locked; they are deleted at a later start.
    /// </summary>
    public bool Remove(string id)
    {
        var workspace = Find(id);
        Profiles.MarkForDeletion(id);
        Config.Workspaces.Remove(workspace);
        if (Config.ActiveWorkspaceId == id) Config.ActiveWorkspaceId = null;
        Save();
        return Profiles.TryDelete(id);
    }

    public int CountRecoverable() => Recoverable().Count;

    public int RecoverProfiles()
    {
        var found = Recoverable();
        foreach (var id in found)
        {
            var tab = new BrowserTabState { Url = "https://muse.ai/", Title = "Muse" };
            Config.Workspaces.Add(new Workspace
            {
                Id = id,
                Name = NextDefaultName(),
                CreatedUtc = new DateTimeOffset(Directory.GetCreationTimeUtc(Profiles.GetPath(id))),
                IsOpen = true,
                Tabs = new List<BrowserTabState> { tab },
                ActiveTabId = tab.Id,
            });
        }
        if (found.Count > 0) Save();
        return found.Count;
    }

    private List<string> Recoverable() =>
        Profiles.FindAccountProfiles().Where(id => Config.Workspaces.All(w => w.Id != id)).ToList();

    /// <summary>Only while there are no workspaces: the app never moves session data around.</summary>
    public void ChangeProfilesRoot(string? newRoot)
    {
        if (Config.Workspaces.Count > 0 || _pendingNames.Count > 0)
            throw new InvalidOperationException("Remove all workspaces before changing the storage location.");
        // Deletions the user confirmed must finish before this folder is forgotten.
        Profiles.PurgePending();
        if (Profiles.HasPendingDeletions())
            throw new InvalidOperationException("Some removed workspaces still have locked files. Restart the app, then try again.");
        var candidate = new ProfileStorageService(newRoot ?? DefaultProfilesRoot);
        Directory.CreateDirectory(candidate.Root);
        var previous = Config.Settings.ProfilesRoot;
        Config.Settings.ProfilesRoot = newRoot is null ? null : candidate.Root;
        try { Save(); }
        catch { Config.Settings.ProfilesRoot = previous; throw; } // memory must match the file
        Profiles = candidate;
    }
}
