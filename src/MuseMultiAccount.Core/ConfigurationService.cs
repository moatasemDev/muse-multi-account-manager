using System.Text.Json;

namespace MuseMultiAccount.Core;

public enum ConfigLoadStatus { Ok, FirstRun, RecoveredFromBackup, Corrupted }

public sealed class ConfigurationService
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;

    public ConfigurationService(string path) => _path = Path.GetFullPath(path);

    private string Backup => _path + ".bak";

    /// <summary>
    /// A damaged file is copied aside, never discarded. Read errors such as a locked file
    /// are thrown, so that the caller does not overwrite a good configuration.
    /// </summary>
    public (AppConfig Config, ConfigLoadStatus Status) Load()
    {
        var mainExists = File.Exists(_path);
        if (mainExists && TryParse(_path, out var config)) return (config, ConfigLoadStatus.Ok);

        if (mainExists)
        {
            File.Copy(_path, $"{_path}.corrupt-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}", overwrite: true);
            File.Delete(_path); // so that the next Save does not move it over the good backup
        }
        if (File.Exists(Backup) && TryParse(Backup, out var backup))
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

    private static bool TryParse(string path, out AppConfig config)
    {
        config = new AppConfig();
        try
        {
            var parsed = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), Json);
            if (parsed is null || parsed.Version != AppConfig.CurrentVersion ||
                parsed.Accounts is null || parsed.Settings is null) return false;
            // An invalid or duplicated id could point two tabs at one profile: reject the file.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var account in parsed.Accounts)
                if (account is null || !ProfileStorageService.IsValidId(account.Id) || !seen.Add(account.Id))
                    return false;
            foreach (var account in parsed.Accounts)
                if (string.IsNullOrWhiteSpace(account.Name)) account.Name = "Muse";
            if (!double.IsFinite(parsed.Settings.DefaultZoom)) parsed.Settings.DefaultZoom = 1.0;
            parsed.Settings.DefaultZoom = Math.Clamp(parsed.Settings.DefaultZoom, 0.5, 2.0);
            if (parsed.Settings.Theme is not ("Dark" or "Light")) parsed.Settings.Theme = "Dark";
            config = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            FileLog.Error("Configuration file is not valid JSON", ex);
            return false;
        }
    }
}
