using System.Text.RegularExpressions;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Standards;

/// <summary>
/// Singapore CP 83 layer naming mapper for ACMV/MEP Revit-to-AutoCAD 2D DWG export.
/// Produces clean uppercase hyphenated layer names with optional System Classification modifiers.
/// </summary>
public static partial class Cp83LayerMapper
{
    public const string DuctBase = "M-ACON-DUCT-";
    public const string EquipmentBase = "M-ACON-EQPT-";
    public const string SupplyDiffuserBase = "M-ACON-SUDF-";
    public const string ReturnDiffuserBase = "M-ACON-REDF-";
    public const string ChilledWaterBase = "M-CWAT-";
    public const string SmokeControlBase = "M-MEVS-SMOK-";
    public const string MechVentStructureBase = "M-MEVS-STRC-";

    private static readonly char[] IllegalDwgLayerChars = ['<', '>', '/', '\\', '"', ':', ';', '?', '*', '|', '=', '`'];

    [GeneratedRegex(@"[^A-Z0-9\-_]", RegexOptions.Compiled)]
    private static partial Regex NonLayerCharRegex();

    [GeneratedRegex(@"-{2,}", RegexOptions.Compiled)]
    private static partial Regex MultiHyphenRegex();

    /// <summary>
    /// Builds a CP 83 compliant layer name by combining a base prefix (e.g. M-ACON-DUCT-)
    /// and an optional system classification modifier (e.g. SUPP -> M-ACON-DUCT-SUPP).
    /// </summary>
    public static string BuildLayerName(string layerBase, string? systemModifier = null)
    {
        if (string.IsNullOrWhiteSpace(layerBase))
            throw new ArgumentException("CP 83 layer base cannot be empty.", nameof(layerBase));

        var normalizedBase = NormalizeToken(layerBase);
        if (string.IsNullOrWhiteSpace(systemModifier))
        {
            return normalizedBase.TrimEnd('-');
        }

        var normalizedMod = NormalizeToken(systemModifier).Trim('-');
        if (string.IsNullOrEmpty(normalizedMod))
        {
            return normalizedBase.TrimEnd('-');
        }

        var combined = normalizedBase.EndsWith('-')
            ? $"{normalizedBase}{normalizedMod}"
            : $"{normalizedBase}-{normalizedMod}";

        return MultiHyphenRegex().Replace(combined, "-").Trim('-');
    }

    public static bool IsValidDwgLayerName(string layerName)
    {
        if (string.IsNullOrWhiteSpace(layerName) || layerName.Length > 255)
            return false;

        if (layerName.IndexOfAny(IllegalDwgLayerChars) >= 0)
            return false;

        return !layerName.StartsWith('-') && !layerName.EndsWith('-');
    }

    /// <summary>
    /// Maps a Revit BuiltInCategory name (e.g. OST_DuctCurves) to its Revit DWG ExportLayerKey
    /// category name and Singapore CP 83 layer entry.
    /// </summary>
    public static IReadOnlyList<DwgLayerMappingRule> BuildDwgExportLayerRules(AcmvDocConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var rules = new List<DwgLayerMappingRule>
        {
            // ACMV Ductwork
            new("Ducts", "", DuctBase, "SUPP", 150, 150, config.DwgExport.UseSystemClassificationModifier, "ACMV Ductwork (System Classification modifier appended)"),
            new("Duct Fittings", "", DuctBase, "FITT", 150, 150, config.DwgExport.UseSystemClassificationModifier, "ACMV Duct Fittings"),
            new("Duct Accessories", "", DuctBase, "ACCS", 150, 150, config.DwgExport.UseSystemClassificationModifier, "Dampers, VCDs, fire dampers, attenuators"),
            new("Flex Ducts", "", DuctBase, "FLEX", 150, 150, config.DwgExport.UseSystemClassificationModifier, "Flexible Ducts"),
            new("Duct Insulations", "", DuctBase, "INSL", 150, 150, config.DwgExport.UseSystemClassificationModifier, "Duct Insulation"),
            new("Duct Linings", "", DuctBase, "LINR", 150, 150, config.DwgExport.UseSystemClassificationModifier, "Duct Acoustic Lining"),
            new("Duct Placeholders", "", DuctBase, "PLHD", 150, 150, config.DwgExport.UseSystemClassificationModifier, "Duct Placeholders"),

            // ACMV Air Terminals (Supply & Return Diffusers)
            new("Air Terminals", "", SupplyDiffuserBase, "DIFF", 140, 140, config.DwgExport.UseSystemClassificationModifier, "Supply Air Diffusers / Terminals"),
            new("Air Terminals", "Return", ReturnDiffuserBase, "GRIL", 220, 220, config.DwgExport.UseSystemClassificationModifier, "Return / Exhaust Air Grilles"),

            // ACMV Equipment & Mechanical Ventilation Structure
            new("Mechanical Equipment", "", EquipmentBase, "EQPT", 7, 7, false, "AHU, FCU, Chiller, Fans, Pumps"),
            new("Mechanical Equipment", "Hidden Lines", MechVentStructureBase, "HIDN", 170, 170, false, "Mechanical Ventilation Plenums / Supports / Hidden"),

            // Chilled Water & Condensate Piping
            new("Pipes", "", ChilledWaterBase, "PIPE", 5, 5, config.DwgExport.UseSystemClassificationModifier, "Chilled Water & Condensate Piping"),
            new("Pipe Fittings", "", ChilledWaterBase, "FITT", 5, 5, config.DwgExport.UseSystemClassificationModifier, "CHW / Condensate Pipe Fittings"),
            new("Pipe Accessories", "", ChilledWaterBase, "VALV", 5, 5, config.DwgExport.UseSystemClassificationModifier, "CHW Valves, Strainers, PICVs"),
            new("Pipe Insulations", "", ChilledWaterBase, "INSL", 130, 130, config.DwgExport.UseSystemClassificationModifier, "CHW Pipe Insulation"),
            new("Flex Pipes", "", ChilledWaterBase, "FLEX", 5, 5, config.DwgExport.UseSystemClassificationModifier, "Flexible Pipe Connections"),

            // Smoke Control dedicated category override / sub-layer
            new("Duct Systems", "Smoke", SmokeControlBase, "SMOK", 1, 1, config.DwgExport.UseSystemClassificationModifier, "SCDF Smoke Control / Extract Ductwork"),

            // Muted Architectural / Structural background
            new("Walls", "", config.Links.Architectural.Cp83LayerBase, "WALL", config.Links.Architectural.AciColor, config.Links.Architectural.AciColor, false, "Architectural Walls (muted)"),
            new("Doors", "", config.Links.Architectural.Cp83LayerBase, "DOOR", config.Links.Architectural.AciColor, config.Links.Architectural.AciColor, false, "Architectural Doors (muted)"),
            new("Windows", "", config.Links.Architectural.Cp83LayerBase, "WIND", config.Links.Architectural.AciColor, config.Links.Architectural.AciColor, false, "Architectural Windows (muted)"),
            new("Ceilings", "", config.Links.Architectural.Cp83LayerBase, "CEIL", config.Links.Architectural.AciColor, config.Links.Architectural.AciColor, false, "Reflected Ceilings (muted)"),
            new("Floors", "", config.Links.Architectural.Cp83LayerBase, "FLOR", config.Links.Architectural.AciColor, config.Links.Architectural.AciColor, false, "Architectural Floors (muted)"),
            new("Structural Columns", "", config.Links.Structural.Cp83LayerBase, "COLS", config.Links.Structural.AciColor, config.Links.Structural.AciColor, false, "Structural Columns (muted)"),
            new("Structural Framing", "", config.Links.Structural.Cp83LayerBase, "BEAM", config.Links.Structural.AciColor, config.Links.Structural.AciColor, false, "Structural Beams/Framing (muted)"),
            new("Grids", "", "A-GRID-", "LINE", 8, 8, false, "Structural / Architectural Gridlines"),

            // Muted Non-ACMV MEP Coordination Services
            new("Cable Trays", "", "E-POWR-TRAY-", "", 9, 9, false, "Electrical Cable Trays (muted coordination)"),
            new("Conduits", "", "E-POWR-COND-", "", 9, 9, false, "Electrical Conduits (muted coordination)"),
            new("Electrical Equipment", "", "E-POWR-EQPT-", "", 9, 9, false, "Electrical Equipment (muted coordination)"),
            new("Electrical Fixtures", "", "E-POWR-FIXT-", "", 9, 9, false, "Electrical Fixtures (muted coordination)"),
            new("Lighting Fixtures", "", "E-LTNG-FIXT-", "", 9, 9, false, "Lighting Fixtures (muted coordination)"),
            new("Plumbing Fixtures", "", "P-PLBG-FIXT-", "", 9, 9, false, "Plumbing Fixtures (muted coordination)"),
            new("Sprinklers", "", "F-FIRE-SPRK-", "", 9, 9, false, "Fire Protection Sprinklers (muted coordination)"),
            new("Fire Alarm Devices", "", "F-FIRE-ALRM-", "", 9, 9, false, "Fire Alarm Devices (muted coordination)")
        };

        // Allow user-edited ACMV system presets to override ACI color of key base layers
        var acmvByBase = config.AcmvSystems
            .GroupBy(s => s.Cp83LayerBase, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (acmvByBase.TryGetValue(rule.Cp83LayerBase, out var preset))
            {
                rules[i] = rule with
                {
                    ProjectionAciColor = preset.AciColor,
                    CutAciColor = preset.AciColor
                };
            }
        }

        // Schematic Drafting View line subcategories -> CP 83 layers & exact ACI colors from config
        foreach (var sysPreset in config.AcmvSystems)
        {
            if (string.IsNullOrWhiteSpace(sysPreset.Key) || string.IsNullOrWhiteSpace(sysPreset.Cp83LayerBase))
                continue;

            var subCatName = $"ACMV_SCHEM_{sysPreset.Key}";
            rules.Add(new DwgLayerMappingRule(
                "Lines",
                subCatName,
                sysPreset.Cp83LayerBase,
                sysPreset.Cp83SystemModifier,
                sysPreset.AciColor,
                sysPreset.AciColor,
                false,
                $"Schematic Lines ({sysPreset.DisplayName})"));
        }

        var eqptAci = config.AcmvSystems
            .FirstOrDefault(s => string.Equals(s.Key, "AcmvEquipment", StringComparison.OrdinalIgnoreCase))?.AciColor ?? 7;
        var gridAci = config.Links.Architectural.AciColor;

        rules.Add(new DwgLayerMappingRule("Lines", "ACMV_SCHEM_EQPT", EquipmentBase, "EQPT", eqptAci, eqptAci, false, "Schematic Equipment & Device Symbols"));
        rules.Add(new DwgLayerMappingRule("Lines", "ACMV_SCHEM_GRID", "A-GRID-", "LINE", gridAci, gridAci, false, "Schematic Level Bands & Legend Frame"));

        return rules;
    }

    private static string NormalizeToken(string raw)
    {
        var upper = raw.Trim().ToUpperInvariant().Replace(' ', '-');
        var cleaned = NonLayerCharRegex().Replace(upper, string.Empty);
        return MultiHyphenRegex().Replace(cleaned, "-");
    }
}

public sealed record DwgLayerMappingRule(
    string RevitCategoryName,
    string RevitSubCategoryName,
    string Cp83LayerBase,
    string DefaultModifier,
    int ProjectionAciColor,
    int CutAciColor,
    bool AppendSystemClassificationModifier,
    string Description)
{
    public string ResolvedLayerName => Cp83LayerMapper.BuildLayerName(
        Cp83LayerBase,
        AppendSystemClassificationModifier ? null : DefaultModifier);

    /// <summary>
    /// Modifiers in export order. Revit's ExportLayerTable refuses a layer without a Category modifier,
    /// so it is always first, also when no system classification follows.
    /// </summary>
    public IReadOnlyList<DwgLayerModifier> LayerModifiers => AppendSystemClassificationModifier
        ? [new(DwgLayerModifierKind.Category, "-"), new(DwgLayerModifierKind.SystemClassification, string.Empty)]
        : [new(DwgLayerModifierKind.Category, string.Empty)];
}

public enum DwgLayerModifierKind
{
    Category,
    SystemClassification
}

/// <param name="Separator">Text that follows this modifier in the layer name.</param>
public sealed record DwgLayerModifier(DwgLayerModifierKind Kind, string Separator);
