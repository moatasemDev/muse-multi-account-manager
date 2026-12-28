using System.IO;

namespace MuseMultiAccount;

internal static class AppPaths
{
    // Deliberately not "MuseMultiAccount": the earlier browser-extension version used that folder.
    public static string Base { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MuseMultiAccountManager");
    public static string ConfigFile => Path.Combine(Base, "config", "accounts.json");
    public static string Profiles => Path.Combine(Base, "profiles");
    public static string Logs => Path.Combine(Base, "logs");
    public static string SelfTest => Path.Combine(Base, "selftest");
}
