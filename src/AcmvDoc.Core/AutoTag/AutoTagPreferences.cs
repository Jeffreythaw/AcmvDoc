using System.Text.Json;
using AcmvDoc.Core.Config;

namespace AcmvDoc.Core.AutoTag;

/// <summary>
/// Per-user Auto Tag choices stored separately from acmv-doc-config.json under %AppData%\AcmvDoc\auto-tag-prefs.json.
/// </summary>
public sealed class AutoTagPreferences
{
    public Dictionary<string, bool> CategoryEnabled { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> SelectedTagTypeByCategory { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class AutoTagPreferencesStore
{
    public const string FileName = "auto-tag-prefs.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string GetFilePath(string? fallbackBaseDir = null) =>
        Path.Combine(UserConfigStorage.GetUserConfigDirectory(fallbackBaseDir), FileName);

    public static AutoTagPreferences Load(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new AutoTagPreferences();

        try
        {
            var json = File.ReadAllText(filePath);
            return Parse(json);
        }
        catch (Exception)
        {
            // Missing permissions or unreadable file must fall back to defaults.
            return new AutoTagPreferences();
        }
    }

    public static AutoTagPreferences Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new AutoTagPreferences();

        try
        {
            var parsed = JsonSerializer.Deserialize<AutoTagPreferences>(json, JsonOptions);
            if (parsed is null)
                return new AutoTagPreferences();

            var normalized = new AutoTagPreferences();
            if (parsed.CategoryEnabled is not null)
            {
                foreach (var (k, v) in parsed.CategoryEnabled)
                {
                    if (!string.IsNullOrWhiteSpace(k))
                        normalized.CategoryEnabled[k.Trim()] = v;
                }
            }

            if (parsed.SelectedTagTypeByCategory is not null)
            {
                foreach (var (k, v) in parsed.SelectedTagTypeByCategory)
                {
                    if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                        normalized.SelectedTagTypeByCategory[k.Trim()] = v.Trim();
                }
            }

            return normalized;
        }
        catch (Exception)
        {
            // Any damaged or malformed preferences file falls back cleanly to defaults.
            return new AutoTagPreferences();
        }
    }

    public static void Save(string filePath, AutoTagPreferences preferences)
    {
        if (string.IsNullOrWhiteSpace(filePath) || preferences is null)
            return;

        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(preferences, JsonOptions);
            File.WriteAllText(filePath, json);
        }
        catch (Exception)
        {
            // Saving preferences must never stop or fail the tagging command.
        }
    }
}

public static class AutoTagTypeSelector
{
    /// <summary>
    /// Orders available tag types with category-specific tags before multi-category tags, sorted alphabetically.
    /// </summary>
    public static IReadOnlyList<AutoTagTypeOption> SortOptions(IEnumerable<AutoTagTypeOption> options) =>
        options
            .OrderBy(o => o.IsMultiCategory ? 1 : 0)
            .ThenBy(o => o.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(o => o.SymbolId)
            .ToList();

    /// <summary>
    /// Picks preselected tag type index: last used in prefs -> most used in project -> first loaded.
    /// Returns -1 if no tag type is available.
    /// </summary>
    public static int ChooseDefaultTagTypeIndex(
        IReadOnlyList<AutoTagTypeOption> options,
        string? lastUsedKey)
    {
        if (options.Count == 0)
            return -1;

        if (!string.IsNullOrWhiteSpace(lastUsedKey))
        {
            for (var i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i].Key, lastUsedKey.Trim(), StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }

        var bestIndex = -1;
        var bestCount = 0;
        for (var i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            if (opt.ProjectUsageCount <= 0)
                continue;

            if (bestIndex < 0
                || opt.ProjectUsageCount > bestCount
                || (opt.ProjectUsageCount == bestCount && !opt.IsMultiCategory && options[bestIndex].IsMultiCategory))
            {
                bestIndex = i;
                bestCount = opt.ProjectUsageCount;
            }
        }

        return bestIndex >= 0 ? bestIndex : 0;
    }

    public static bool ComputeInitialChecked(
        AutoTagCategoryInfo info,
        int untaggedCount,
        bool hasTagLoaded,
        AutoTagPreferences preferences)
    {
        if (!hasTagLoaded || untaggedCount <= 0)
            return false;

        if (preferences.CategoryEnabled.TryGetValue(info.Key, out var saved))
            return saved;

        return info.DefaultEnabled;
    }
}
