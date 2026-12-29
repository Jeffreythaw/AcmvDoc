using System.Reflection;
using AcmvDoc.Core.Config;

namespace AcmvDoc.Revit.Services;

/// <summary>
/// Resolves and initializes the editable acmv-doc-config.json, CTB_Mapping_Guide.csv,
/// and tab-name.txt in %AppData%\AcmvDoc\ by delegating to AcmvDoc.Core.Config.UserConfigStorage.
/// </summary>
public static class ConfigPathResolver
{
    public const string ConfigFileName = UserConfigStorage.ConfigFileName;
    public const string CtbGuideFileName = UserConfigStorage.CtbGuideFileName;
    public const string TabNameFileName = UserConfigStorage.TabNameFileName;

    private static string? GetAssemblyDirectory() =>
        Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

    public static string GetUserConfigDirectory() =>
        UserConfigStorage.GetUserConfigDirectory(GetAssemblyDirectory());

    public static string GetConfigFilePath() =>
        UserConfigStorage.GetConfigFilePath(GetAssemblyDirectory());

    public static string GetCtbGuideFilePath() =>
        UserConfigStorage.GetCtbGuideFilePath(GetAssemblyDirectory());

    public static string GetTabNameFilePath() =>
        UserConfigStorage.GetTabNameFilePath(GetAssemblyDirectory());

    public static string ResolveRibbonTabName() =>
        UserConfigStorage.ResolveRibbonTabName(GetAssemblyDirectory());

    public static string EnsureConfigInitialized() =>
        UserConfigStorage.EnsureInitialized(GetAssemblyDirectory());

    public static ConfigLoadResult LoadActiveConfig(out string configPath) =>
        UserConfigStorage.LoadActiveConfig(GetAssemblyDirectory(), out configPath);
}
