namespace MuseMultiAccount.Core;

/// <summary>Account metadata and the rules for creating and removing accounts.</summary>
public sealed class AccountManager
{
    public const int MaxNameLength = 40;
    private readonly ConfigurationService _configuration;
    private readonly HashSet<string> _pendingNames = new(StringComparer.OrdinalIgnoreCase);

    public AppConfig Config { get; }
    public ProfileStorageService Profiles { get; private set; }
    public string DefaultProfilesRoot { get; }
    public ConfigLoadStatus LoadStatus { get; }

    public AccountManager(ConfigurationService configuration, string defaultProfilesRoot)
    {
        _configuration = configuration;
        DefaultProfilesRoot = defaultProfilesRoot;
        (Config, LoadStatus) = configuration.Load();
        Profiles = new ProfileStorageService(Config.Settings.ProfilesRoot ?? defaultProfilesRoot);

        // A removal interrupted before the configuration was saved. Check before purging,
        // because the marker disappears with the folder.
        var removed = Config.Accounts.RemoveAll(a => Profiles.IsMarkedForDeletion(a.Id));
        Profiles.PurgePending();
        if (removed > 0 || LoadStatus == ConfigLoadStatus.RecoveredFromBackup) Save();
    }

    public void Save() => _configuration.Save(Config);

    public MuseAccount Find(string id) =>
        Config.Accounts.FirstOrDefault(a => a.Id == id) ?? throw new KeyNotFoundException("Unknown account.");

    public string NextDefaultName()
    {
        for (var n = 1; ; n++)
        {
            var name = $"Muse {n}";
            if (!_pendingNames.Contains(name) &&
                !Config.Accounts.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
                return name;
        }
    }

    /// <summary>Creates the folder only. Nothing is saved until <see cref="Commit"/>.</summary>
    public MuseAccount CreatePending()
    {
        var account = new MuseAccount
        {
            Id = ProfileStorageService.NewId(),
            Name = NextDefaultName(),
            CreatedUtc = DateTimeOffset.UtcNow,
        };
        Profiles.CreateNew(account.Id);
        _pendingNames.Add(account.Name);
        return account;
    }

    public void Commit(MuseAccount account)
    {
        Profiles.MarkAsAccount(account.Id);
        _pendingNames.Remove(account.Name);
        Config.Accounts.Add(account);
        Config.ActiveAccountId = account.Id;
        Save();
    }

    /// <summary>Abandons an account that never initialised. Refuses saved accounts.</summary>
    public void Discard(MuseAccount account)
    {
        if (Config.Accounts.Any(a => a.Id == account.Id))
            throw new InvalidOperationException("A saved account cannot be discarded.");
        _pendingNames.Remove(account.Name);
        Profiles.MarkForDeletion(account.Id);
        Profiles.TryDelete(account.Id);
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

    public void SetOpen(string id, bool open)
    {
        Find(id).IsOpen = open;
        if (!open && Config.ActiveAccountId == id) Config.ActiveAccountId = null;
        Save();
    }

    public void SetActive(string id)
    {
        var account = Find(id);
        account.IsOpen = true;
        account.LastOpenedUtc = DateTimeOffset.UtcNow;
        Config.ActiveAccountId = id;
        Save();
    }

    /// <summary>
    /// The caller must have confirmed with the user and closed this account's browser.
    /// Returns false if the files are still locked; they are deleted at a later start.
    /// </summary>
    public bool Remove(string id)
    {
        var account = Find(id);
        Profiles.MarkForDeletion(id);
        Config.Accounts.Remove(account);
        if (Config.ActiveAccountId == id) Config.ActiveAccountId = null;
        Save();
        return Profiles.TryDelete(id);
    }

    public int CountRecoverable() => Recoverable().Count;

    public int RecoverProfiles()
    {
        var found = Recoverable();
        foreach (var id in found)
            Config.Accounts.Add(new MuseAccount
            {
                Id = id,
                Name = NextDefaultName(),
                CreatedUtc = new DateTimeOffset(Directory.GetCreationTimeUtc(Profiles.GetPath(id))),
                IsOpen = true,
            });
        if (found.Count > 0) Save();
        return found.Count;
    }

    private List<string> Recoverable() =>
        Profiles.FindAccountProfiles().Where(id => Config.Accounts.All(a => a.Id != id)).ToList();

    /// <summary>Only while there are no accounts: the app never moves session data around.</summary>
    public void ChangeProfilesRoot(string? newRoot)
    {
        if (Config.Accounts.Count > 0 || _pendingNames.Count > 0)
            throw new InvalidOperationException("Remove all accounts before changing the storage location.");
        // Deletions the user confirmed must finish before this folder is forgotten.
        Profiles.PurgePending();
        if (Profiles.HasPendingDeletions())
            throw new InvalidOperationException("Some removed accounts still have locked files. Restart the app, then try again.");
        var candidate = new ProfileStorageService(newRoot ?? DefaultProfilesRoot);
        Directory.CreateDirectory(candidate.Root);
        var previous = Config.Settings.ProfilesRoot;
        Config.Settings.ProfilesRoot = newRoot is null ? null : candidate.Root;
        try { Save(); }
        catch { Config.Settings.ProfilesRoot = previous; throw; } // memory must match the file
        Profiles = candidate;
    }
}
