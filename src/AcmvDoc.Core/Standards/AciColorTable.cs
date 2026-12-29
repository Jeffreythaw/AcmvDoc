using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Standards;

/// <summary>
/// AutoCAD Color Index (ACI 1-255) reference table and Revit-to-CTB lineweight alignment helpers.
/// Ensures consistent visual appearance across Revit Print, Revit Vector PDF, and AutoCAD CTB plots.
/// </summary>
public static class AciColorTable
{
    public const int MinAci = 1;
    public const int MaxAci = 255;
    public const int MinRevitLineWeight = 1;
    public const int MaxRevitLineWeight = 16;

    /// <summary>
    /// Standard AutoCAD ACI to RGB mapping for colors used in Singapore ACMV/MEP CTB documentation.
    /// </summary>
    private static readonly IReadOnlyDictionary<int, RgbColor> KnownAciRgb = new Dictionary<int, RgbColor>
    {
        [1] = new RgbColor(255, 0, 0),       // Red - Smoke Control / Fire-rated ACMV
        [2] = new RgbColor(255, 255, 0),     // Yellow
        [3] = new RgbColor(0, 255, 0),       // Green
        [4] = new RgbColor(0, 255, 255),     // Cyan
        [5] = new RgbColor(0, 0, 255),       // Blue - Chilled Water Supply (CHWS)
        [6] = new RgbColor(255, 0, 255),     // Magenta
        [7] = new RgbColor(0, 0, 0),         // White/Black - ACMV Equipment outline (prints black)
        [8] = new RgbColor(128, 128, 128),   // Dark Grey - Arch/Struct Links (halftone)
        [9] = new RgbColor(192, 192, 192),   // Light Grey - Other MEP Coordination (halftone)
        [30] = new RgbColor(255, 127, 0),    // Orange
        [32] = new RgbColor(165, 82, 0),     // Brown/Ochre - Exhaust Air (EA)
        [42] = new RgbColor(165, 124, 0),    // Olive/Gold - Condensate Drain (CD)
        [82] = new RgbColor(76, 153, 0),     // Olive Green
        [92] = new RgbColor(0, 153, 76),     // Medium Green - Fresh / Outdoor Air (FA/OA)
        [130] = new RgbColor(0, 165, 165),   // Teal - Chilled Water Return (CHWR)
        [140] = new RgbColor(0, 124, 165),   // Steel Cyan - Supply Air Diffusers
        [150] = new RgbColor(0, 127, 255),   // Sky/Azure Blue - Supply Air (SA)
        [170] = new RgbColor(0, 63, 255),    // Deep Blue - Mechanical Ventilation Structure / Plenums
        [210] = new RgbColor(204, 0, 153),   // Deep Magenta - Return Air (RA)
        [220] = new RgbColor(165, 0, 124),   // Plum - Return / Exhaust Diffusers
        [251] = new RgbColor(128, 128, 128), // Greyscale 251
        [252] = new RgbColor(168, 168, 168), // Greyscale 252
        [253] = new RgbColor(192, 192, 192)  // Greyscale 253
    };

    /// <summary>
    /// Standard ISO pen widths (mm) matched to Revit Model Line Weight index 1..16 at 1:100 scale.
    /// Verify against Revit Manage > Additional Settings > Line Weights in your project template.
    /// </summary>
    private static readonly IReadOnlyDictionary<int, double> StandardRevitLineWeightMm = new Dictionary<int, double>
    {
        [1] = 0.09,
        [2] = 0.13,
        [3] = 0.18,
        [4] = 0.25,
        [5] = 0.35,
        [6] = 0.50,
        [7] = 0.70,
        [8] = 1.00,
        [9] = 1.40,
        [10] = 2.00,
        [11] = 2.50,
        [12] = 3.00,
        [13] = 4.00,
        [14] = 5.00,
        [15] = 6.00,
        [16] = 7.00
    };

    public static bool IsValidAci(int aci) => aci >= MinAci && aci <= MaxAci;

    public static bool IsValidRevitLineWeight(int weight) => weight >= MinRevitLineWeight && weight <= MaxRevitLineWeight;

    public static bool TryGetRgb(int aci, out RgbColor rgb)
    {
        if (KnownAciRgb.TryGetValue(aci, out var found))
        {
            rgb = new RgbColor(found.R, found.G, found.B);
            return true;
        }

        rgb = new RgbColor(0, 0, 0);
        return false;
    }

    public static double GetRecommendedLineweightMm(int revitLineWeight)
    {
        return StandardRevitLineWeightMm.TryGetValue(revitLineWeight, out var mm) ? mm : 0.25;
    }

    public static IReadOnlyList<CtbMappingEntry> BuildCtbMappingEntries(AcmvDocConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var entries = new List<CtbMappingEntry>();

        void AddLinkRule(LinkStyleRule rule, string notes)
        {
            entries.Add(new CtbMappingEntry(
                AciColorId: rule.AciColor,
                Rgb: rule.Rgb.ToDisplayString(),
                RevitProjectionLineWeight: rule.ProjectionLineWeight,
                RevitCutLineWeight: rule.CutLineWeight,
                CtbLineweightMm: rule.LineweightMm,
                ScreeningPercent: rule.Halftone ? 50 : 100,
                Halftone: rule.Halftone,
                Cp83LayerName: rule.Cp83LayerBase.TrimEnd('-'),
                SystemOrDiscipline: rule.DisplayName,
                Notes: notes));
        }

        AddLinkRule(config.Links.Architectural, "RevitLinkInstance halftone grey background");
        AddLinkRule(config.Links.Structural, "RevitLinkInstance halftone grey background");
        AddLinkRule(config.Links.MepCoordination, "Other MEP linked models muted for coordination");

        foreach (var otherMep in config.NonAcmvMepServices)
        {
            entries.Add(new CtbMappingEntry(
                AciColorId: otherMep.AciColor,
                Rgb: otherMep.Rgb.ToDisplayString(),
                RevitProjectionLineWeight: otherMep.ProjectionLineWeight,
                RevitCutLineWeight: otherMep.CutLineWeight,
                CtbLineweightMm: otherMep.LineweightMm,
                ScreeningPercent: otherMep.Halftone ? 55 : 100,
                Halftone: otherMep.Halftone,
                Cp83LayerName: otherMep.Cp83LayerBase.TrimEnd('-'),
                SystemOrDiscipline: otherMep.DisplayName,
                Notes: otherMep.Notes));
        }

        foreach (var system in config.AcmvSystems)
        {
            var layerName = Cp83LayerMapper.BuildLayerName(
                system.Cp83LayerBase,
                config.DwgExport.UseSystemClassificationModifier ? system.Cp83SystemModifier : null);

            entries.Add(new CtbMappingEntry(
                AciColorId: system.AciColor,
                Rgb: system.Rgb.ToDisplayString(),
                RevitProjectionLineWeight: system.ProjectionLineWeight,
                RevitCutLineWeight: system.CutLineWeight,
                CtbLineweightMm: system.LineweightMm,
                ScreeningPercent: system.Halftone ? 50 : 100,
                Halftone: system.Halftone,
                Cp83LayerName: layerName,
                SystemOrDiscipline: system.DisplayName,
                Notes: system.Notes));
        }

        return entries;
    }
}

public sealed record CtbMappingEntry(
    int AciColorId,
    string Rgb,
    int RevitProjectionLineWeight,
    int RevitCutLineWeight,
    double CtbLineweightMm,
    int ScreeningPercent,
    bool Halftone,
    string Cp83LayerName,
    string SystemOrDiscipline,
    string Notes);
