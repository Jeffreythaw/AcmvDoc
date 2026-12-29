namespace AcmvDoc.Commands;

/// <summary>
/// Local text log next to the settings file (the Config Folder button opens it), so a command that stops
/// without a drawing leaves a trace of the last step it reached. Nothing is sent anywhere.
/// </summary>
public static class CommandLog
{
    private const long MaxBytes = 1_000_000;

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AcmvDoc", "command-log.txt");

    public static void Write(string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes)
                File.Delete(FilePath);
            File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A missing log line must never stop the command itself.
        }
    }
}
