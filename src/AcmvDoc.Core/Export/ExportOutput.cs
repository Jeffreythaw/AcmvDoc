namespace AcmvDoc.Core.Export;

public static class ExportOutput
{
    public static void Write(string path, Func<string, bool> export)
    {
        if (File.Exists(path))
            throw new IOException($"File already exists: {path}");

        var folder = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            if (!export(folder))
                throw new IOException($"Revit returned false exporting {path}");

            var output = Path.Combine(folder, Path.GetFileName(path));
            if (!File.Exists(output) || new FileInfo(output).Length == 0)
                throw new IOException($"Missing or empty export: {path}");

            // Move the main file last. Keep DWG references beside it.
            foreach (var file in Directory.GetFiles(folder))
                if (!string.Equals(file, output, StringComparison.OrdinalIgnoreCase))
                    File.Move(file, Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileName(file)));
            File.Move(output, path);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
