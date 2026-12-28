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
public static class BackupService
{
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

    /// <summary>Parses an export into fresh workspaces with new ids and empty profiles.</summary>
    public static List<Workspace> ImportSettings(string json)
    {
        SettingsExport? export;
        try { export = JsonSerializer.Deserialize<SettingsExport>(json, Json); }
        catch (JsonException ex) { throw new InvalidDataException("This is not a settings export file.", ex); }
        if (export is null || export.Version != 1 || export.Workspaces is null)
            throw new InvalidDataException("This is not a settings export file.");
        return export.Workspaces.Select(w =>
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
    public static (byte[] Zip, int Skipped) ZipProfile(string profileDirectory, Workspace workspace)
    {
        using var memory = new MemoryStream();
        var skipped = 0;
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
                try
                {
                    using var source = new FileStream(file, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    var fileEntry = zip.CreateEntry("profile/" + relative, CompressionLevel.Fastest);
                    using var target = fileEntry.Open();
                    source.CopyTo(target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped++;
                    FileLog.Info($"Backup skipped a locked file: {relative}");
                }
            }
        }
        return (memory.ToArray(), skipped);
    }

    /// <summary>
    /// Extracts a decrypted backup into a fresh profile folder. Entries that would escape
    /// the folder are refused. Returns the stored metadata.
    /// </summary>
    public static WorkspaceBackupMetadata UnzipProfile(byte[] zipBytes, string profileDirectory)
    {
        Directory.CreateDirectory(profileDirectory);
        var root = Path.GetFullPath(profileDirectory);
        WorkspaceBackupMetadata? metadata = null;
        using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName == "workspace.json")
            {
                using var reader = new StreamReader(entry.Open());
                metadata = JsonSerializer.Deserialize<WorkspaceBackupMetadata>(reader.ReadToEnd(), Json);
                continue;
            }
            if (!entry.FullName.StartsWith("profile/", StringComparison.Ordinal)) continue;
            var relative = entry.FullName["profile/".Length..];
            if (relative.Length == 0 || relative.EndsWith('/')) continue;
            var destination = Path.GetFullPath(Path.Combine(root, relative));
            if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("The backup contains a path outside the profile folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var source = entry.Open();
            using var target = new FileStream(destination, FileMode.Create, FileAccess.Write);
            source.CopyTo(target);
        }
        return metadata ?? throw new InvalidDataException("The backup has no workspace metadata.");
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
