using System.Text.RegularExpressions;

namespace MuseMultiAccount.Core;

/// <summary>Creates and deletes profile folders. Never reads anything a browser wrote.</summary>
public sealed partial class ProfileStorageService
{
    private const string AccountMarker = "account.marker";
    private const string DeleteMarker = "delete.pending";
    private const string Trash = ".deleting";

    public string Root { get; }

    public ProfileStorageService(string root)
    {
        if (!Path.IsPathFullyQualified(root))
            throw new ArgumentException("The profile location must be a full path.", nameof(root));
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (Root == Path.TrimEndingDirectorySeparator(Path.GetPathRoot(Root)!))
            throw new ArgumentException("A drive root cannot hold profiles.", nameof(root));
    }

    [GeneratedRegex(@"\A(account|workspace)-[0-9a-f]{32}\z")]
    private static partial Regex IdPattern();

    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    public static string NewId() => "workspace-" + Guid.NewGuid().ToString("N");
    public static string NewLegacyId() => "account-" + Guid.NewGuid().ToString("N");

    public string GetPath(string id)
    {
        if (!IsValidId(id)) throw new ArgumentException("Invalid account id.", nameof(id));
        return Path.Combine(Root, id);
    }

    public bool Exists(string id) => Directory.Exists(GetPath(id));

    public void CreateNew(string id)
    {
        var path = GetPath(id);
        if (Directory.Exists(path)) throw new IOException("A profile folder with this id already exists.");
        Directory.CreateDirectory(path);
    }

    /// <summary>Marks a profile that was initialised successfully, so it can be recovered.</summary>
    public void MarkAsAccount(string id) => File.WriteAllText(Path.Combine(GetPath(id), AccountMarker), "");

    public void MarkForDeletion(string id)
    {
        if (Exists(id)) File.WriteAllText(Path.Combine(GetPath(id), DeleteMarker), "");
    }

    public bool IsMarkedForDeletion(string id) => File.Exists(Path.Combine(GetPath(id), DeleteMarker));

    /// <summary>
    /// Renames, then deletes: Windows refuses to rename a folder with open files, so a profile
    /// still in use stays whole. Returns false if anything is left for a later attempt.
    /// </summary>
    public bool TryDelete(string id)
    {
        var path = GetPath(id);
        var trash = path + Trash;
        try
        {
            if (Directory.Exists(trash)) DeleteTree(trash);
            if (!Directory.Exists(path)) return true;
            RefuseLink(path);
            Directory.Move(path, trash);
            DeleteTree(trash);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileLog.Error("Profile could not be deleted yet", ex);
            return false;
        }
    }

    /// <summary>
    /// Finishes deletions the user confirmed earlier. A leftover ".deleting" folder is removed
    /// on its own: it must never take a live profile folder of the same id with it.
    /// </summary>
    public void PurgePending()
    {
        foreach (var name in FolderNames())
        {
            if (name.EndsWith(Trash, StringComparison.Ordinal))
            {
                if (IsValidId(name[..^Trash.Length])) TryDeleteTrash(name[..^Trash.Length]);
            }
            else if (IsValidId(name) && IsMarkedForDeletion(name))
            {
                TryDelete(name);
            }
        }
    }

    /// <summary>Deletes only the renamed-away leftover of an interrupted deletion.</summary>
    public bool TryDeleteTrash(string id)
    {
        var trash = GetPath(id) + Trash;
        try
        {
            if (Directory.Exists(trash)) DeleteTree(trash);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileLog.Error("Leftover profile folder could not be deleted yet", ex);
            return false;
        }
    }

    public bool HasPendingDeletions() => FolderNames().Any(n =>
        (n.EndsWith(Trash, StringComparison.Ordinal) && IsValidId(n[..^Trash.Length])) ||
        (IsValidId(n) && IsMarkedForDeletion(n)));

    /// <summary>Profiles of real accounts on disk, whether or not the configuration lists them.</summary>
    public IReadOnlyList<string> FindAccountProfiles() => FolderNames()
        .Where(n => IsValidId(n) && File.Exists(Path.Combine(Root, n, AccountMarker)) && !IsMarkedForDeletion(n))
        .OrderBy(n => Directory.GetCreationTimeUtc(Path.Combine(Root, n)))
        .ToList();

    private IEnumerable<string> FolderNames() =>
        Directory.Exists(Root)
            ? Directory.GetDirectories(Root).Select(d => Path.GetFileName(d)!).ToList()
            : Enumerable.Empty<string>();

    private static void RefuseLink(string path)
    {
        if (new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("The profile folder is a link. It was not deleted.");
    }

    private static void DeleteTree(string path)
    {
        RefuseLink(path);
        Directory.Delete(path, recursive: true); // removes links inside without following them
    }
}
