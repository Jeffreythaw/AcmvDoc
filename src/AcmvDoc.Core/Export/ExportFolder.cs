namespace AcmvDoc.Core.Export;

/// <summary>Where generated files go. <see cref="Note"/> is empty unless the model's own folder could not be used.</summary>
public sealed record ExportFolderChoice(string FolderPath, string Note);

/// <summary>
/// Picks the first folder this user can write to: next to the model, then Documents, then local app data.
/// Models opened from Program Files, a read-only share or a cloud path cannot take files beside them.
/// Nothing is created here; the writers create the folder when they have something to save.
/// </summary>
public static class ExportFolder
{
    public const string DefaultSubfolder = "ACMV_Export";

    public static string RunPath(string root, DateTimeOffset now)
    {
        var stamp = now.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var path = Path.Combine(root, stamp);
        for (var suffix = 2; Directory.Exists(path) || File.Exists(path); suffix++)
            path = Path.Combine(root, $"{stamp}_{suffix}");
        return path;
    }

    public static ExportFolderChoice Resolve(string? modelPath, string? subfolder) =>
        Resolve(
            modelPath,
            subfolder,
            [
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            ]);

    public static ExportFolderChoice Resolve(string? modelPath, string? subfolder, IReadOnlyList<string> fallbackRoots)
    {
        ArgumentNullException.ThrowIfNull(fallbackRoots);
        var name = string.IsNullOrWhiteSpace(subfolder) ? DefaultSubfolder : subfolder.Trim();

        var modelDir = string.IsNullOrWhiteSpace(modelPath) ? null : Path.GetDirectoryName(modelPath);
        var hasModelDir = !string.IsNullOrWhiteSpace(modelDir) && Directory.Exists(modelDir);
        if (hasModelDir && CanWrite(Path.Combine(modelDir!, name)))
            return new ExportFolderChoice(Path.Combine(modelDir!, name), string.Empty);

        foreach (var root in fallbackRoots.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            var folder = Path.Combine(root, name);
            if (CanWrite(folder))
                return new ExportFolderChoice(folder, hasModelDir ? $"The model's folder is read-only, so files are saved in {folder}" : string.Empty);
        }

        throw new IOException("No writable folder was found next to the model, in Documents or in local app data.");
    }

    /// <summary>The folder itself, or its closest parent that exists: a save dialog needs an existing folder to open in.</summary>
    public static string? NearestExisting(string? folder)
    {
        var current = folder;
        while (!string.IsNullOrWhiteSpace(current) && !Directory.Exists(current))
            current = Path.GetDirectoryName(current);
        return string.IsNullOrWhiteSpace(current) ? null : current;
    }

    private static bool CanWrite(string folder)
    {
        var existing = NearestExisting(folder);
        if (existing is null)
            return false;

        // Permissions, read-only shares and Windows ransomware protection all show up only on a real write.
        try
        {
            var probe = Path.Combine(existing, $".acmv_{Guid.NewGuid():N}.tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
