using System.Globalization;
using System.Text.RegularExpressions;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Schematic;

/// <summary>
/// General MEP schematic classifier and style resolver.
/// - Maps categories / PartTypes / keywords to symbol kinds using config.Schematic.SymbolMappings
///   and never guesses unknown categories (renders GenericBox).
/// - Resolves system colors & lineweights from acmv-doc-config.json first, falling back to
///   the Revit MEPSystemType line color/weight when no config rule matches.
/// - Formats pipe (size + flow + optional drain slope) and duct (W x H or Ø + airflow) labels
///   in project units with strict "TBC" for missing values.
/// </summary>
public static partial class SchematicClassifier
{
    public const string TbcText = "TBC";
    public const string UnknownSystemKey = "__UNKNOWN__";
    public const string StyleKeyEquipment = "__EQPT__";
    public const string StyleKeyGrid = "__GRID__";
    public const string StyleKeyUnknown = "__UNKNOWN__";
    public const string StyleKeyAlert = "__ALERT__";
    public const string CoordinationDisclaimerText = "For coordination only - to be verified by responsible engineer";
    public const string IncompleteBannerText = "INCOMPLETE - see check report";

    [GeneratedRegex(@"[^A-Za-z0-9_]", RegexOptions.Compiled)]
    private static partial Regex NonStyleKeyRegex();

    [GeneratedRegex(@"^([A-Za-z]+)", RegexOptions.Compiled)]
    private static partial Regex LeadingAlphaPrefixRegex();

    public static SchematicSymbolKind ResolveSymbolKind(
        string? builtInCategoryName,
        string? categoryName,
        string? partTypeName,
        string? familyAndType,
        string? mark,
        AcmvDocConfig? config = null)
    {
        var rules = config?.Schematic?.SymbolMappings;
        if (rules is null || rules.Count == 0)
            rules = SchematicConfig.CreateDefault().SymbolMappings;

        var bic = builtInCategoryName?.Trim() ?? string.Empty;
        var cat = categoryName?.Trim() ?? string.Empty;
        var partType = partTypeName?.Trim() ?? string.Empty;
        var descriptor = $"{familyAndType} {mark}".Trim();

        // Pass 1: Specific category + PartType or keyword match (handles Pump / Fan inside OST_MechanicalEquipment before generic Equipment)
        foreach (var rule in rules)
        {
            var categoryMatches = rule.Categories.Count == 0 || MatchesCategory(rule.Categories, bic, cat);
            if (!categoryMatches)
                continue;

            var partTypeMatches = !string.IsNullOrEmpty(partType)
                && rule.PartTypes.Any(pt => string.Equals(pt, partType, StringComparison.OrdinalIgnoreCase));

            var keywordMatches = !string.IsNullOrEmpty(descriptor)
                && rule.Keywords.Any(kw => MatchesKeyword(descriptor, kw));

            if (partTypeMatches || keywordMatches)
            {
                return ParseSymbolKind(rule.Symbol);
            }
        }

        // Pass 2: Category-only match for unambiguous single-purpose MEP categories
        // (e.g. OST_PipeAccessory -> Valve, OST_DuctAccessory -> Damper, OST_DuctTerminal -> AirTerminal,
        //  OST_Sprinklers -> Sprinkler, OST_PlumbingFixtures -> PlumbingFixture, OST_MechanicalEquipment -> Equipment)
        SchematicSymbolKind? fallbackCategoryMatch = null;
        foreach (var rule in rules)
        {
            if (rule.Categories.Count == 0 || !MatchesCategory(rule.Categories, bic, cat))
                continue;

            var parsed = ParseSymbolKind(rule.Symbol);
            // Prefer general Equipment over Pump/Fan when no keyword or PartType matched on OST_MechanicalEquipment
            if (parsed is SchematicSymbolKind.Pump or SchematicSymbolKind.Fan)
            {
                continue;
            }

            fallbackCategoryMatch = parsed;
            break;
        }

        return fallbackCategoryMatch ?? SchematicSymbolKind.GenericBox;
    }

    public static SchematicResolvedLineStyle ResolveSystemLineStyle(
        MepSystemDescriptor system,
        AcmvDocConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(system);

        var cfg = config ?? AcmvDocConfigDefaults.CreateDefault();
        var preferLower = IsReturnOrDrainLike(system.SystemName, system.SystemAbbreviation, system.SystemClassification);

        if (string.Equals(system.SystemKey, UnknownSystemKey, StringComparison.Ordinal))
        {
            return new SchematicResolvedLineStyle(
                StyleKey: StyleKeyUnknown,
                LineSubCategoryName: "ACMV_SCHEM_UNKNOWN",
                DisplayName: "Unknown System (TBC)",
                Rgb: new RgbColor(200, 90, 0),
                LineWeight: 3,
                IsFromConfig: false,
                PreferLowerLane: false);
        }

        // 1. Check config/acmv-doc-config.json AcmvSystems rules first
        var matchedPreset = FindMatchingConfigPreset(cfg, system);
        if (matchedPreset is not null)
        {
            return new SchematicResolvedLineStyle(
                StyleKey: system.SystemKey,
                LineSubCategoryName: $"ACMV_SCHEM_{matchedPreset.Key}",
                DisplayName: string.IsNullOrWhiteSpace(system.SystemName) ? matchedPreset.DisplayName : system.SystemName,
                Rgb: new RgbColor(matchedPreset.Rgb.R, matchedPreset.Rgb.G, matchedPreset.Rgb.B),
                LineWeight: Math.Clamp(matchedPreset.ProjectionLineWeight, 1, 16),
                IsFromConfig: true,
                PreferLowerLane: preferLower);
        }

        // 2. Fallback to Revit MEPSystemType line graphics (color + lineweight) if present
        if (system.RevitLineColorRgb is not null || system.RevitLineWeight is > 0)
        {
            var rgb = system.RevitLineColorRgb ?? new RgbColor(80, 80, 80);
            var lw = system.RevitLineWeight is >= 1 and <= 16 ? system.RevitLineWeight.Value : 4;
            return new SchematicResolvedLineStyle(
                StyleKey: system.SystemKey,
                LineSubCategoryName: BuildCustomSubCategoryName(system.SystemName),
                DisplayName: string.IsNullOrWhiteSpace(system.SystemName) ? system.SystemKey : system.SystemName,
                Rgb: new RgbColor(rgb.R, rgb.G, rgb.B),
                LineWeight: lw,
                IsFromConfig: false,
                PreferLowerLane: preferLower);
        }

        // 3. Final neutral fallback when neither config nor Revit system type specifies graphics
        return new SchematicResolvedLineStyle(
            StyleKey: system.SystemKey,
            LineSubCategoryName: BuildCustomSubCategoryName(system.SystemName),
            DisplayName: string.IsNullOrWhiteSpace(system.SystemName) ? system.SystemKey : system.SystemName,
            Rgb: new RgbColor(70, 95, 130),
            LineWeight: 4,
            IsFromConfig: false,
            PreferLowerLane: preferLower);
    }

    public static SchematicResolvedLineStyle BuildEquipmentLineStyle(AcmvDocConfig? config = null)
    {
        var cfg = config ?? AcmvDocConfigDefaults.CreateDefault();
        var eqpt = cfg.AcmvSystems.FirstOrDefault(s => string.Equals(s.Key, "AcmvEquipment", StringComparison.OrdinalIgnoreCase))
            ?? AcmvDocConfigDefaults.CreateDefault().AcmvSystems.First(s => s.Key == "AcmvEquipment");

        return new SchematicResolvedLineStyle(
            StyleKey: StyleKeyEquipment,
            LineSubCategoryName: "ACMV_SCHEM_EQPT",
            DisplayName: "Equipment & Devices",
            Rgb: new RgbColor(eqpt.Rgb.R, eqpt.Rgb.G, eqpt.Rgb.B),
            LineWeight: Math.Clamp(eqpt.ProjectionLineWeight, 1, 16),
            IsFromConfig: true,
            PreferLowerLane: false);
    }

    public static SchematicResolvedLineStyle BuildGridLineStyle(AcmvDocConfig? config = null)
    {
        var cfg = config ?? AcmvDocConfigDefaults.CreateDefault();
        var link = cfg.Links?.Architectural ?? AcmvDocConfigDefaults.CreateDefault().Links.Architectural;

        return new SchematicResolvedLineStyle(
            StyleKey: StyleKeyGrid,
            LineSubCategoryName: "ACMV_SCHEM_GRID",
            DisplayName: "Level Bands & Frame",
            Rgb: new RgbColor(link.Rgb.R, link.Rgb.G, link.Rgb.B),
            LineWeight: Math.Clamp(link.ProjectionLineWeight, 1, 16),
            IsFromConfig: true,
            PreferLowerLane: false);
    }

    public static SchematicResolvedLineStyle BuildAlertLineStyle() =>
        new(
            StyleKey: StyleKeyAlert,
            LineSubCategoryName: "ACMV_SCHEM_ALERT",
            DisplayName: "Incomplete / Check Alert",
            Rgb: new RgbColor(220, 0, 0),
            LineWeight: 6,
            IsFromConfig: false,
            PreferLowerLane: false);

    public static bool IsDrainOrSanitarySystem(string? systemName, string? systemAbbreviation, string? systemClassification)
    {
        var combined = $"{systemName} {systemAbbreviation} {systemClassification}";
        return combined.Contains("Drain", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Sanitary", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Condensate", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Waste", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Soil", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Storm", StringComparison.OrdinalIgnoreCase)
            || MatchesShortToken(combined, "CD")
            || MatchesShortToken(combined, "SAN")
            || MatchesShortToken(combined, "SP")
            || MatchesShortToken(combined, "WP")
            || MatchesShortToken(combined, "RWP");
    }

    public static bool IsReturnOrDrainLike(string? systemName, string? systemAbbreviation, string? systemClassification)
    {
        if (IsDrainOrSanitarySystem(systemName, systemAbbreviation, systemClassification))
            return true;

        var combined = $"{systemName} {systemAbbreviation} {systemClassification}";
        return combined.Contains("Return", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Exhaust", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Extract", StringComparison.OrdinalIgnoreCase)
            || MatchesShortToken(combined, "CHWR")
            || MatchesShortToken(combined, "CWR")
            || MatchesShortToken(combined, "RA")
            || MatchesShortToken(combined, "EA");
    }

    public static string NormalizeTagOrTbc(string? mark) =>
        string.IsNullOrWhiteSpace(mark) ? TbcText : mark.Trim();

    public static string BuildTerminalGroupPrefix(string? mark, string? familyAndType, SchematicSymbolKind kind)
    {
        if (!string.IsNullOrWhiteSpace(mark))
        {
            var trimmed = mark.Trim();
            // Extract leading prefix before '-' / '_' / ' ' / digits: e.g. "SAD-01" -> "SAD", "SPR_12" -> "SPR", "FCU1" -> "FCU"
            var match = LeadingAlphaPrefixRegex().Match(trimmed);
            if (match.Success && match.Groups[1].Value.Length >= 2)
                return match.Groups[1].Value.ToUpperInvariant();
        }

        if (!string.IsNullOrWhiteSpace(familyAndType))
        {
            var colonIdx = familyAndType.IndexOf(':');
            var primary = colonIdx > 0 ? familyAndType[..colonIdx].Trim() : familyAndType.Trim();
            if (!string.IsNullOrWhiteSpace(primary))
                return primary.Length <= 18 ? primary : primary[..18].Trim();
        }

        return kind switch
        {
            SchematicSymbolKind.AirTerminal => "AT",
            SchematicSymbolKind.Sprinkler => "SPR",
            SchematicSymbolKind.PlumbingFixture => "FIX",
            _ => "TERM"
        };
    }

    public static string FormatEdgeCallout(SchematicGraphEdge edge)
    {
        if (!string.IsNullOrWhiteSpace(edge.CustomCallout))
            return edge.CustomCallout.Trim();

        var sysPrefix = string.IsNullOrWhiteSpace(edge.SystemDisplayName)
            ? $"SYS:{TbcText}"
            : edge.SystemDisplayName.Trim();

        var sizeText = !string.IsNullOrWhiteSpace(edge.SizeDisplay)
            ? edge.SizeDisplay.Trim()
            : $"Size:{TbcText}";

        var flowLabel = edge.Medium == MepMedium.Ductwork ? "Airflow" : "Flow";
        var flowText = !string.IsNullOrWhiteSpace(edge.FlowDisplay)
            ? edge.FlowDisplay.Trim()
            : $"{flowLabel}:{TbcText}";

        if (edge.Medium == MepMedium.Piping && !string.IsNullOrWhiteSpace(edge.SlopeDisplay))
        {
            return $"{sysPrefix} {sizeText} | {flowText} | Slope {edge.SlopeDisplay.Trim()}";
        }

        if (edge.Medium == MepMedium.Piping && edge.IsDrainSystem)
        {
            return $"{sysPrefix} {sizeText} | {flowText} | Slope:{TbcText}";
        }

        return $"{sysPrefix} {sizeText} | {flowText}";
    }

    public static string FormatNodeFlowDisplay(SchematicGraphNode node)
    {
        if (!string.IsNullOrWhiteSpace(node.FlowDisplay))
            return node.FlowDisplay.Trim();

        return FormatFlow(node.FlowNumeric, node.FlowUnitLabel) ?? TbcText;
    }

    internal static string? FormatFlow(double? value, string? unit)
    {
        return value is > 0 && !string.IsNullOrWhiteSpace(unit)
            ? $"{value.Value.ToString("0.####", CultureInfo.InvariantCulture)} {unit.Trim()}"
            : null;
    }

    public static string NormalizeSystemKey(string? systemName, string? systemClassification)
    {
        if (string.IsNullOrWhiteSpace(systemName))
            return UnknownSystemKey;

        return systemName.Trim();
    }

    private static AcmvSystemPreset? FindMatchingConfigPreset(AcmvDocConfig config, MepSystemDescriptor system)
    {
        // Evaluate SystemName / SystemAbbreviation specific rules before broad SystemClassification rules
        var orderedPresets = config.AcmvSystems
            .Where(s => !string.Equals(s.MatchMode, "CategoryOnly", StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => string.Equals(s.MatchMode, "SystemName", StringComparison.OrdinalIgnoreCase) ? 0
                : string.Equals(s.MatchMode, "SystemAbbreviation", StringComparison.OrdinalIgnoreCase) ? 1
                : 2)
            .ToList();

        foreach (var preset in orderedPresets)
        {
            if (!PresetMatchesMedium(preset, system.Medium))
                continue;

            var candidate = preset.MatchMode.ToUpperInvariant() switch
            {
                "SYSTEMCLASSIFICATION" => system.SystemClassification,
                "SYSTEMABBREVIATION" => system.SystemAbbreviation,
                "SYSTEMNAME" or _ => $"{system.SystemName} {system.SystemAbbreviation}".Trim()
            };

            // Also test SystemName when SystemClassification is empty or vice versa
            if (MatchesAnyToken(candidate, preset.MatchTokens)
                || MatchesAnyToken(system.SystemName, preset.MatchTokens)
                || MatchesAnyToken(system.SystemAbbreviation, preset.MatchTokens))
            {
                return preset;
            }
        }

        return null;
    }

    private static bool PresetMatchesMedium(AcmvSystemPreset preset, MepMedium medium)
    {
        if (medium == MepMedium.Unknown || preset.BuiltInCategories.Count == 0)
            return true;

        var hasPipeCat = preset.BuiltInCategories.Any(c => c.Contains("Pipe", StringComparison.OrdinalIgnoreCase));
        var hasDuctCat = preset.BuiltInCategories.Any(c => c.Contains("Duct", StringComparison.OrdinalIgnoreCase));

        return medium switch
        {
            MepMedium.Piping => hasPipeCat,
            MepMedium.Ductwork => hasDuctCat,
            _ => true
        };
    }

    private static bool MatchesCategory(List<string> ruleCategories, string builtInCategory, string displayCategory)
    {
        foreach (var cat in ruleCategories)
        {
            if (string.IsNullOrWhiteSpace(cat))
                continue;

            if (string.Equals(cat, builtInCategory, StringComparison.OrdinalIgnoreCase)
                || string.Equals(cat, displayCategory, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesKeyword(string descriptor, string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
            return false;

        return MatchesAnyToken(descriptor, [keyword]);
    }

    private static bool MatchesAnyToken(string? candidate, IEnumerable<string> tokens)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return false;

        var trimmed = candidate.Trim();
        foreach (var rawToken in tokens)
        {
            if (string.IsNullOrWhiteSpace(rawToken))
                continue;

            foreach (var (text, match) in FilterToken.Patterns(rawToken.Trim()))
            {
                var ok = match switch
                {
                    StringMatch.EqualsText => trimmed.Equals(text, StringComparison.OrdinalIgnoreCase),
                    StringMatch.Begins => trimmed.StartsWith(text, StringComparison.OrdinalIgnoreCase),
                    StringMatch.Ends => trimmed.EndsWith(text, StringComparison.OrdinalIgnoreCase),
                    _ => trimmed.Contains(text, StringComparison.OrdinalIgnoreCase)
                };
                if (ok)
                    return true;
            }
        }

        return false;
    }

    private static bool MatchesShortToken(string text, string token) =>
        MatchesAnyToken(text, [token]);

    private static SchematicSymbolKind ParseSymbolKind(string? symbol) => symbol?.Trim().ToUpperInvariant() switch
    {
        "EQUIPMENT" => SchematicSymbolKind.Equipment,
        "PUMP" => SchematicSymbolKind.Pump,
        "FAN" => SchematicSymbolKind.Fan,
        "VALVE" => SchematicSymbolKind.Valve,
        "DAMPER" => SchematicSymbolKind.Damper,
        "AIRTERMINAL" => SchematicSymbolKind.AirTerminal,
        "SPRINKLER" => SchematicSymbolKind.Sprinkler,
        "PLUMBINGFIXTURE" => SchematicSymbolKind.PlumbingFixture,
        _ => SchematicSymbolKind.GenericBox
    };

    private static string BuildCustomSubCategoryName(string? systemName)
    {
        var raw = string.IsNullOrWhiteSpace(systemName) ? "CUSTOM" : systemName.Trim();
        var cleaned = NonStyleKeyRegex().Replace(raw.Replace(' ', '_').Replace('-', '_'), string.Empty);
        if (string.IsNullOrEmpty(cleaned))
            cleaned = "CUSTOM";
        if (cleaned.Length > 28)
            cleaned = cleaned[..28];
        return $"ACMV_SCHEM_{cleaned}";
    }
}
