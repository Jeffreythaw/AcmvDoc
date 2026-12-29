using System.Reflection;
using System.Text;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Models;
using AcmvDoc.Core.Standards;

namespace AcmvDoc.Revit.Services;

/// <summary>
/// Resolves and initializes the editable acmv-doc-config.json and CTB_Mapping_Guide.csv folder.
/// Uses %AppData%\AcmvDoc\ so users can tweak colors/lineweights without touching Program Files.
/// </summary>
public static class ConfigPathResolver
{
    public const string ConfigFileName = "acmv-doc-config.json";
    public const string CtbGuideFileName = "CTB_Mapping_Guide.csv";
    public const string TabNameFileName = TabNameResolver.TabNameFileName;

    public static string GetUserConfigDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
        }

        return Path.Combine(appData, "AcmvDoc");
    }

    public static string GetConfigFilePath() => Path.Combine(GetUserConfigDirectory(), ConfigFileName);

    public static string GetCtbGuideFilePath() => Path.Combine(GetUserConfigDirectory(), CtbGuideFileName);

    public static string GetTabNameFilePath() => Path.Combine(GetUserConfigDirectory(), TabNameFileName);

    public static string ResolveRibbonTabName() => TabNameResolver.ReadFromFile(GetTabNameFilePath());

    public static string EnsureConfigInitialized()
    {
        var configDir = GetUserConfigDirectory();
        Directory.CreateDirectory(configDir);

        var targetConfigPath = Path.Combine(configDir, ConfigFileName);
        if (!File.Exists(targetConfigPath))
        {
            var bundledPath = Path.Combine(
                Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory,
                "Config",
                ConfigFileName);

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

    public static ConfigLoadResult LoadActiveConfig(out string configPath)
    {
        configPath = EnsureConfigInitialized();
        return AcmvDocConfigLoader.LoadFromFile(configPath);
    }
}
