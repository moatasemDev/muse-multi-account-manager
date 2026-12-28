namespace MuseMultiAccount.Core;

/// <summary>Diagnostic log. Callers must never pass cookies, tokens or full URLs.</summary>
public static class FileLog
{
    private static readonly object Gate = new();
    private static string? _directory;

    public static void Initialize(string directory)
    {
        _directory = directory;
        try
        {
            Directory.CreateDirectory(directory);
            foreach (var old in Directory.GetFiles(directory, "app-*.log"))
                if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-14))
                    File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception ex) =>
        Write("ERROR", $"{message}: {ex.GetType().Name} 0x{ex.HResult:X8} {Redact(ex.Message)}\n{ex.StackTrace}");

    /// <summary>Removes query strings and fragments, where sign-in codes travel.</summary>
    public static string Redact(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"(https?://[^\s?#]+)[?#]\S*", "$1?[removed]");

    private static void Write(string level, string message)
    {
        if (_directory is null) return;
        try
        {
            lock (Gate)
                File.AppendAllText(Path.Combine(_directory, $"app-{DateTime.UtcNow:yyyyMMdd}.log"),
                    $"{DateTime.UtcNow:O} {level} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex.Message); // logging must never crash the app
        }
    }
}
