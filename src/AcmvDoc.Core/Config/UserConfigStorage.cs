using System.Text;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Models;
using AcmvDoc.Core.Standards;

namespace AcmvDoc.Core.Config;

/// <summary>
/// Shared user configuration directory initializer (%AppData%\AcmvDoc\) used by both
/// AcmvDoc.Revit and AcmvDoc.Schematic so either add-in works independently or together
/// with a single ribbon tab name (tab-name.txt) and shared acmv-doc-config.json.
/// </summary>
public static class UserConfigStorage
{
    public const string ConfigFileName = "acmv-doc-config.json";
    public const string CtbGuideFileName = "CTB_Mapping_Guide.csv";
    public const string TabNameFileName = TabNameResolver.TabNameFileName;

    public static string GetUserConfigDirectory(string? fallbackBaseDir = null)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = !string.IsNullOrWhiteSpace(fallbackBaseDir)
                ? fallbackBaseDir
                : AppContext.BaseDirectory;
        }

        return Path.Combine(appData, "AcmvDoc");
    }

    public static string GetConfigFilePath(string? fallbackBaseDir = null) =>
        Path.Combine(GetUserConfigDirectory(fallbackBaseDir), ConfigFileName);

    public static string GetCtbGuideFilePath(string? fallbackBaseDir = null) =>
        Path.Combine(GetUserConfigDirectory(fallbackBaseDir), CtbGuideFileName);

    public static string GetTabNameFilePath(string? fallbackBaseDir = null) =>
        Path.Combine(GetUserConfigDirectory(fallbackBaseDir), TabNameFileName);

    public static string ResolveRibbonTabName(string? fallbackBaseDir = null) =>
        TabNameResolver.ReadFromFile(GetTabNameFilePath(fallbackBaseDir));

    public static string EnsureInitialized(string? bundledAssemblyDir = null)
    {
        var configDir = GetUserConfigDirectory(bundledAssemblyDir);
        Directory.CreateDirectory(configDir);

        var targetConfigPath = Path.Combine(configDir, ConfigFileName);
        if (!File.Exists(targetConfigPath))
        {
            var baseDir = !string.IsNullOrWhiteSpace(bundledAssemblyDir)
                ? bundledAssemblyDir
                : AppContext.BaseDirectory;
            var bundledPath = Path.Combine(baseDir, "Config", ConfigFileName);

            if (File.Exists(bundledPath))
            {
                File.Copy(bundledPath, targetConfigPath, overwrite: false);
            }
            else
            {
                var defaults = AcmvDocConfigDefaults.CreateDefault();
                AcmvDocConfigLoader.SaveToFile(targetConfigPath, defaults);
            }
        }

        var ctbPath = Path.Combine(configDir, CtbGuideFileName);
        if (!File.Exists(ctbPath))
        {
            var loaded = AcmvDocConfigLoader.LoadFromFile(targetConfigPath);
            var cfg = loaded.IsValid && loaded.Config is not null
                ? loaded.Config
                : AcmvDocConfigDefaults.CreateDefault();

            var entries = AciColorTable.BuildCtbMappingEntries(cfg);
            DrawingRegisterWriter.WriteCtbMappingGuide(ctbPath, entries);
        }

        var tabNamePath = Path.Combine(configDir, TabNameFileName);
        if (!File.Exists(tabNamePath))
        {
            File.WriteAllText(tabNamePath, TabNameResolver.DefaultTabName, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        }

        return targetConfigPath;
    }

    public static ConfigLoadResult LoadActiveConfig(string? bundledAssemblyDir, out string configPath)
    {
        configPath = EnsureInitialized(bundledAssemblyDir);
        return AcmvDocConfigLoader.LoadFromFile(configPath);
    }
}
