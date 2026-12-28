namespace MuseMultiAccount.Core;

/// <summary>Safe download file names: sanitised, never overwriting an existing file.</summary>
public static class DownloadNaming
{
    public static string Sanitize(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? "").Trim());
        foreach (var c in "<>:\"/\\|?*") name = name.Replace(c, '_');
        name = new string(name.Select(c => char.IsControl(c) ? '_' : c).ToArray());
        name = name.Trim().TrimEnd('.');
        if (name.Length == 0) name = "download";
        if (name.Length > 120)
        {
            var ext = Path.GetExtension(name);
            name = name[..(120 - ext.Length)] + ext;
        }
        return name;
    }

    public static string UniquePath(string directory, string fileName, Func<string, bool> exists)
    {
        var safe = Sanitize(fileName);
        var candidate = Path.Combine(directory, safe);
        if (!exists(candidate)) return candidate;
        var stem = Path.GetFileNameWithoutExtension(safe);
        var ext = Path.GetExtension(safe);
        for (var n = 1; ; n++)
        {
            candidate = Path.Combine(directory, $"{stem} ({n}){ext}");
            if (!exists(candidate)) return candidate;
        }
    }

    /// <summary>Workspace names become download subfolders, so they need the same care.</summary>
    public static string FolderName(string? workspaceName)
    {
        var name = (workspaceName ?? "").Trim();
        foreach (var c in "<>:\"/\\|?*") name = name.Replace(c, '_');
        name = new string(name.Select(c => char.IsControl(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return name.Length == 0 ? "Workspace" : name;
    }
}
