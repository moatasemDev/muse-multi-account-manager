namespace MuseMultiAccount.Core;

public sealed class MuseAccount
{
    /// <summary>"account-" + 32 hex characters. Also the profile folder name.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastOpenedUtc { get; set; }
    /// <summary>False when the tab was closed. The profile is kept.</summary>
    public bool IsOpen { get; set; } = true;
}

public sealed class AppSettings
{
    public string Theme { get; set; } = "Dark";
    public double DefaultZoom { get; set; } = 1.0;
    /// <summary>Null means the default folder under %LOCALAPPDATA%.</summary>
    public string? ProfilesRoot { get; set; }
}

public sealed class AppConfig
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    public AppSettings Settings { get; set; } = new();
    public List<MuseAccount> Accounts { get; set; } = new();
    public string? ActiveAccountId { get; set; }
}
