namespace MuseMultiAccount.Core;

/// <summary>One browser tab inside a workspace. Url/Title only — never session secrets.</summary>
public sealed class BrowserTabState
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = "about:blank";
    public string Title { get; set; } = "New tab";
    public bool Pinned { get; set; }
}

public sealed class Bookmark
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed class HistoryEntry
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTimeOffset VisitedUtc { get; set; }
}

/// <summary>
/// An isolated browser identity: its own permanent WebView2 profile folder, its own
/// cookies/sessions/storage, and multiple tabs sharing that profile.
/// Migrated v1 accounts keep their "account-..." id and folder, so sessions survive.
/// </summary>
public sealed class Workspace
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#306BAC";
    public string Icon { get; set; } = "🌐";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastOpenedUtc { get; set; }
    /// <summary>False when the workspace was closed. Profile and tabs are kept.</summary>
    public bool IsOpen { get; set; } = true;
    public List<BrowserTabState> Tabs { get; set; } = new();
    public string? ActiveTabId { get; set; }
    public List<Bookmark> Bookmarks { get; set; } = new();
    public List<HistoryEntry> History { get; set; } = new();
}

public sealed class AppSettings
{
    public string Theme { get; set; } = "Dark";
    public double DefaultZoom { get; set; } = 1.0;
    /// <summary>Null means the default folder under %LOCALAPPDATA%.</summary>
    public string? ProfilesRoot { get; set; }
    /// <summary>DuckDuckGo, Google or Bing — used when address-bar text is not a URL.</summary>
    public string SearchEngine { get; set; } = "DuckDuckGo";
    public bool AutofillCredentials { get; set; }
}

public sealed class AppConfig
{
    public const int CurrentVersion = 2;
    public int Version { get; set; } = CurrentVersion;
    public AppSettings Settings { get; set; } = new();
    public List<Workspace> Workspaces { get; set; } = new();
    public string? ActiveWorkspaceId { get; set; }
}

/// <summary>Version 1 shape (Muse accounts), read only for one-time migration.</summary>
internal sealed class LegacyAppConfig
{
    public int Version { get; set; }
    public AppSettings Settings { get; set; } = new();
    public List<LegacyAccount> Accounts { get; set; } = new();
    public string? ActiveAccountId { get; set; }
}

internal sealed class LegacyAccount
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastOpenedUtc { get; set; }
    public bool IsOpen { get; set; } = true;
}
