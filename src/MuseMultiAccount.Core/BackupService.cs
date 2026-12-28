using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MuseMultiAccount.Core;

/// <summary>
/// Backup and restore. Two kinds, kept clearly apart:
/// 1. Settings export (plain JSON): names, colours, icons, tabs, bookmarks, app settings.
///    No cookies, no sessions, no passwords, no history. Safe to share.
/// 2. Full workspace backup (.msbackup): the profile folder zipped, then AES-256-GCM
///    encrypted with a key derived from the user's password (PBKDF2-SHA256).
///    Contains sign-in data, so it is never written unencrypted.
/// </summary>
/// <summary>Writing the archive itself failed; no partial archive is ever returned.</summary>
public sealed class BackupWriteException(string message, Exception inner) : Exception(message, inner);

public sealed class BackupIncompleteException(List<string> unreadable)
    : Exception($"Some profile files could not be read: {string.Join(", ", unreadable)}")
{
    public IReadOnlyList<string> Unreadable { get; } = unreadable;
}

public static class BackupService
{
    public const int MaxEntries = 20_000;
    public const long MaxTotalUncompressedBytes = 2L * 1024 * 1024 * 1024;
    public const long MaxSingleFileBytes = 512L * 1024 * 1024;
    public const long MaxBackupFileBytes = 2L * 1024 * 1024 * 1024;
    private static readonly byte[] Magic = "MSBK1"u8.ToArray();
    private const int SaltBytes = 16, NonceBytes = 12, TagBytes = 16, KeyBytes = 32;
    private const int Iterations = 210_000;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    // ----- Settings export / import -----

    public sealed class SettingsExport
    {
        public int Version { get; set; } = 1;
        public DateTimeOffset ExportedUtc { get; set; }
        public AppSettings Settings { get; set; } = new();
        public List<WorkspaceExport> Workspaces { get; set; } = new();
    }

    public sealed class WorkspaceExport
    {
        public string Name { get; set; } = "";
        public string Color { get; set; } = "#306BAC";
        public string Icon { get; set; } = "🌐";
        public List<BrowserTabState> Tabs { get; set; } = new();
        public List<Bookmark> Bookmarks { get; set; } = new();
    }

    public static string ExportSettings(AppConfig config)
    {
        var export = new SettingsExport
        {
            ExportedUtc = DateTimeOffset.UtcNow,
            Settings = config.Settings,
            Workspaces = config.Workspaces.Select(w => new WorkspaceExport
            {
                Name = w.Name, Color = w.Color, Icon = w.Icon,
                Tabs = w.Tabs.Select(t => new BrowserTabState
                    { Url = t.Url, Title = t.Title, Pinned = t.Pinned }).ToList(),
                Bookmarks = w.Bookmarks.Select(b => new Bookmark { Title = b.Title, Url = b.Url }).ToList(),
            }).ToList(),
        };
        return JsonSerializer.Serialize(export, Json);
    }

    /// <summary>
    /// Parses an export into fresh workspaces with new ids and empty profiles, plus the
    /// exported app settings after validation. The profile-storage path is never imported:
    /// a settings file must not redirect where session data lives.
    /// </summary>
    public static (List<Workspace> Workspaces, AppSettings Settings) ImportSettings(string json)
    {
        SettingsExport? export;
        try { export = JsonSerializer.Deserialize<SettingsExport>(json, Json); }
        catch (JsonException ex) { throw new InvalidDataException("This is not a settings export file.", ex); }
        if (export is null || export.Version != 1 || export.Workspaces is null)
            throw new InvalidDataException("This is not a settings export file.");
        var settings = ValidateImportedSettings(export.Settings);
        var workspaces = export.Workspaces.Select(w =>
        {
            var tabs = (w.Tabs ?? new List<BrowserTabState>())
                .Where(t => WebPolicy.IsNavigationAllowed(t.Url))
                .Select(t => new BrowserTabState
                {
                    Url = t.Url,
                    Title = string.IsNullOrWhiteSpace(t.Title) ? "New tab" : t.Title,
                    Pinned = t.Pinned,
                }).ToList();
            if (tabs.Count == 0) tabs.Add(new BrowserTabState());
            return new Workspace
            {
                Id = ProfileStorageService.NewId(),
                Name = string.IsNullOrWhiteSpace(w.Name) ? "Workspace" : w.Name.Trim(),
                Color = string.IsNullOrWhiteSpace(w.Color) ? "#306BAC" : w.Color,
                Icon = string.IsNullOrWhiteSpace(w.Icon) ? "🌐" : w.Icon,
                CreatedUtc = DateTimeOffset.UtcNow,
                IsOpen = true,
                Tabs = tabs,
                ActiveTabId = tabs[0].Id,
                Bookmarks = (w.Bookmarks ?? new List<Bookmark>())
                    .Where(b => WebPolicy.IsNavigationAllowed(b.Url)).ToList(),
            };
        }).ToList();
        return (workspaces, settings);
    }

    public static AppSettings ValidateImportedSettings(AppSettings? imported)
    {
        var settings = new AppSettings();
        if (imported is null) return settings;
        settings.Theme = imported.Theme is "Dark" or "Light" ? imported.Theme : "Dark";
        settings.SearchEngine = imported.SearchEngine is "DuckDuckGo" or "Google" or "Bing"
            ? imported.SearchEngine : "DuckDuckGo";
        settings.DefaultZoom = double.IsFinite(imported.DefaultZoom)
            ? Math.Clamp(imported.DefaultZoom, 0.5, 2.0) : 1.0;
        settings.AutofillCredentials = imported.AutofillCredentials;
        settings.ProfilesRoot = null; // never imported, by design
        return settings;
    }

    // ----- Full workspace backup (encrypted) -----

    /// <summary>Metadata stored inside the encrypted zip, next to the profile files.</summary>
    public sealed class WorkspaceBackupMetadata
    {
        public string Name { get; set; } = "";
        public string Color { get; set; } = "#306BAC";
        public string Icon { get; set; } = "🌐";
        public List<BrowserTabState> Tabs { get; set; } = new();
        public List<Bookmark> Bookmarks { get; set; } = new();
        public DateTimeOffset BackedUpUtc { get; set; }
    }

    /// <summary>
    /// Zips a closed workspace profile. Files that cannot be read are skipped and counted;
    /// the caller must tell the user if any were skipped.
    /// </summary>
    public static (byte[] Zip, IReadOnlyList<string> Skipped) ZipProfile(
        string profileDirectory, Workspace workspace, bool allowPartial = false) =>
        ZipProfile(profileDirectory, workspace, allowPartial, null, null);

    /// <param name="openFile">Test hook: replaces how profile files are opened.</param>
    /// <param name="wrapEntryStream">Test hook: wraps the ZIP entry stream.</param>
    internal static (byte[] Zip, IReadOnlyList<string> Skipped) ZipProfile(
        string profileDirectory, Workspace workspace, bool allowPartial,
        Func<string, Stream>? openFile, Func<Stream, Stream>? wrapEntryStream)
    {
        using var memory = new MemoryStream();
        var skipped = new List<string>();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            var metadata = new WorkspaceBackupMetadata
            {
                Name = workspace.Name, Color = workspace.Color, Icon = workspace.Icon,
                Tabs = workspace.Tabs, Bookmarks = workspace.Bookmarks,
                BackedUpUtc = DateTimeOffset.UtcNow,
            };
            var entry = zip.CreateEntry("workspace.json");
            using (var writer = new StreamWriter(entry.Open()))
                writer.Write(JsonSerializer.Serialize(metadata, Json));

            foreach (var file in Directory.EnumerateFiles(profileDirectory, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(profileDirectory, file).Replace('\\', '/');
                var tempFile = Path.Combine(Path.GetTempPath(),
                    "multispace-backup-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    // Read the file completely BEFORE creating its zip entry, so a
                    // mid-read failure can never leave a partial entry in the archive.
                    using (var source = openFile?.Invoke(file) ?? new FileStream(file,
                               FileMode.Open, FileAccess.Read,
                               FileShare.ReadWrite | FileShare.Delete))
                    using (var temp = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write))
                        source.CopyTo(temp);
                    // Writing into the archive is a different failure class from reading
                    // the source: if it fails after the entry exists, the whole archive
                    // is aborted so no partial entry can ever be restored.
                    try
                    {
                        var fileEntry = zip.CreateEntry("profile/" + relative, CompressionLevel.Fastest);
                        using var staged = new FileStream(tempFile, FileMode.Open, FileAccess.Read);
                        using var rawTarget = fileEntry.Open();
                        using var target = wrapEntryStream?.Invoke(rawTarget) ?? rawTarget;
                        staged.CopyTo(target);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        throw new BackupWriteException(
                            $"Writing the backup archive failed at {relative}; no backup was produced.", ex);
                    }
                }
                catch (BackupWriteException) { throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped.Add(relative);
                    FileLog.Info($"Backup could not read: {relative}");
                }
                finally
                {
                    try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { /* best effort */ }
                }
            }
        }
        if (skipped.Count > 0 && !allowPartial)
            throw new BackupIncompleteException(skipped);
        return (memory.ToArray(), skipped);
    }

    /// <summary>
    /// Extracts a decrypted backup into a fresh profile folder. Entries that would escape
    /// the folder are refused. Returns the stored metadata.
    /// </summary>
    public static WorkspaceBackupMetadata UnzipProfile(byte[] zipBytes, string profileDirectory,
        int maxEntries = MaxEntries, long maxTotalBytes = MaxTotalUncompressedBytes,
        long maxSingleFileBytes = MaxSingleFileBytes)
    {
        if (zipBytes.LongLength > MaxBackupFileBytes)
            throw new InvalidDataException("The backup file is too large.");
        Directory.CreateDirectory(profileDirectory);
        var root = Path.GetFullPath(profileDirectory);
        WorkspaceBackupMetadata? metadata = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        ZipArchive zip;
        try { zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read); }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("The backup archive is corrupt.", ex);
        }
        using (zip)
        {
        if (zip.Entries.Count > maxEntries)
            throw new InvalidDataException("The backup contains too many files.");
        foreach (var entry in zip.Entries)
        {
            if (!seen.Add(entry.FullName))
                throw new InvalidDataException($"The backup contains a duplicate entry: {entry.FullName}");
            // Unix symlink entries carry the file type in external attributes.
            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                throw new InvalidDataException("The backup contains a symbolic link, which is refused.");
            if (entry.Length > maxSingleFileBytes)
                throw new InvalidDataException($"A backup file is too large: {entry.FullName}");
            total += entry.Length;
            if (total > maxTotalBytes)
                throw new InvalidDataException("The backup extracts to too much data.");
            if (entry.FullName == "workspace.json")
            {
                using var reader = new StreamReader(entry.Open());
                metadata = JsonSerializer.Deserialize<WorkspaceBackupMetadata>(reader.ReadToEnd(), Json);
                continue;
            }
            if (entry.FullName.Contains("\\") ||
                entry.FullName.StartsWith('/') ||
                entry.FullName.StartsWith("\\\\", StringComparison.Ordinal) ||
                (entry.FullName.Length > 1 && entry.FullName[1] == ':'))
                throw new InvalidDataException($"The backup contains an unsafe path: {entry.FullName}");
            if (!entry.FullName.StartsWith("profile/", StringComparison.Ordinal))
                throw new InvalidDataException($"Unexpected entry in backup: {entry.FullName}");
            var relative = entry.FullName["profile/".Length..];
            if (relative.Length == 0 || relative.EndsWith('/')) continue;
            if (relative.Split('/').Any(part => part is ".." or "."))
                throw new InvalidDataException("The backup contains a path outside the profile folder.");
            var destination = Path.GetFullPath(Path.Combine(root, relative));
            if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("The backup contains a path outside the profile folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var source = entry.Open();
            using var target = new FileStream(destination, FileMode.Create, FileAccess.Write);
            source.CopyTo(target);
        }
        }
        return metadata ?? throw new InvalidDataException("The backup has no workspace metadata.");
    }

    /// <summary>Writes via a temp file in the same folder, then moves atomically.</summary>
    public static void WriteAtomically(string destinationPath, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(destinationPath))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, ".multispace-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, destinationPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
        }
    }

    public static byte[] Encrypt(byte[] plain, string password)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("A backup password is required.", nameof(password));
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeyBytes);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagBytes];
        using (var aes = new AesGcm(key, TagBytes))
            aes.Encrypt(nonce, plain, cipher, tag);
        CryptographicOperations.ZeroMemory(key);
        using var memory = new MemoryStream();
        memory.Write(Magic);
        memory.Write(salt);
        memory.Write(nonce);
        memory.Write(tag);
        memory.Write(cipher);
        return memory.ToArray();
    }

    /// <summary>Throws <see cref="CryptographicException"/> on a wrong password or tampering.</summary>
    public static byte[] Decrypt(byte[] data, string password)
    {
        var header = Magic.Length + SaltBytes + NonceBytes + TagBytes;
        if (data.Length < header || !data.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("This is not a MultiSpace workspace backup (.msbackup).");
        var salt = data.AsSpan(Magic.Length, SaltBytes).ToArray();
        var nonce = data.AsSpan(Magic.Length + SaltBytes, NonceBytes).ToArray();
        var tag = data.AsSpan(Magic.Length + SaltBytes + NonceBytes, TagBytes).ToArray();
        var cipher = data.AsSpan(header).ToArray();
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeyBytes);
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, cipher, tag, plain);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        return plain;
    }
}
