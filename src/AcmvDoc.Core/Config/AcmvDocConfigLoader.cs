using System.Text.Json;
using AcmvDoc.Core.Models;
using AcmvDoc.Core.Standards;

namespace AcmvDoc.Core.Config;

public sealed class ConfigLoadResult
{
    public AcmvDocConfig? Config { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
    public bool IsValid => Config is not null && Errors.Count == 0;
}

/// <summary>
/// Loads, validates, and serializes acmv-doc-config.json without any Revit runtime dependency.
/// </summary>
public static class AcmvDocConfigLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly HashSet<string> ValidMatchModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "SystemClassification", "SystemName", "SystemAbbreviation", "CategoryOnly"
    };

    private static readonly HashSet<string> ValidColorDepths = new(StringComparer.OrdinalIgnoreCase)
    {
        "Color", "GrayScale", "BlackLine"
    };

    private static readonly HashSet<string> ValidRasterQualities = new(StringComparer.OrdinalIgnoreCase)
    {
        "Low", "Medium", "High", "Presentation"
    };

    private static readonly HashSet<string> ValidDwgColorModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "IndexColors", "TrueColor", "TrueColorPerView"
    };

    private static readonly HashSet<string> ValidPropOverrides = new(StringComparer.OrdinalIgnoreCase)
    {
        "ByLayer", "ByEntity", "NewLayer"
    };

    private static readonly HashSet<string> ValidAcadVersions = new(StringComparer.OrdinalIgnoreCase)
    {
        "R2007", "R2010", "R2013", "R2018"
    };

    private static readonly HashSet<string> ValidSchematicSymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "Equipment", "Pump", "Fan", "Valve", "Damper", "AirTerminal", "Sprinkler", "PlumbingFixture",
        "GenericBox",
        // Legacy symbol names from earlier versions with Electrical SLD / BMS Schematic; kept so existing user configs still load.
        "Panel", "ElectricalLoad", "Controller", "BmsPoint"
    };

    public static string Serialize(AcmvDocConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return JsonSerializer.Serialize(config, JsonOptions);
    }

    public static void SaveToFile(string filePath, AcmvDocConfig config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(config);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllText(filePath, Serialize(config));
    }

    public static ConfigLoadResult LoadFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new ConfigLoadResult
            {
                Errors = [$"Configuration file not found: {filePath}"]
            };
        }

        var json = File.ReadAllText(filePath);
        return LoadFromJson(json);
    }

    public static ConfigLoadResult LoadFromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ConfigLoadResult { Errors = ["Configuration JSON is empty."] };
        }

        AcmvDocConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<AcmvDocConfig>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new ConfigLoadResult { Errors = [$"Invalid JSON syntax: {ex.Message}"] };
        }

        if (config is null)
        {
            return new ConfigLoadResult { Errors = ["Deserialized configuration is null."] };
        }

        // Backward compatibility with v0.1.0 / v0.2.0 / v0.3.0 user configs that predate newer sections.
        config.Schematic ??= SchematicConfig.CreateDefault();
        config.ClashCheck ??= ClashCheckConfig.CreateDefault();
        if (string.IsNullOrWhiteSpace(config.ClashCheck.ClashViewName))
            config.ClashCheck.ClashViewName = "ACMV_Clash";
        config.ModelCheck ??= ModelCheckConfig.CreateDefault();
        if (string.IsNullOrWhiteSpace(config.ModelCheck.CheckViewName))
            config.ModelCheck.CheckViewName = "ACMV_ModelCheck";
        config.ModelCheck.AllowedFamilyTypes ??= new List<string>();
        config.ModelCheck.RequiredParametersByCategory ??= ModelCheckConfig.CreateDefaultRequiredParameters();
        config.ModelCheck.InsulatedSystemClassifications ??= new List<string>();
        config.ModelCheck.TaggableCategories ??= ModelCheckConfig.CreateDefault().TaggableCategories;
        config.ModelCheck.AllowedMaterials ??= new List<string>();

        var errors = Validate(config);
        return new ConfigLoadResult
        {
            Config = errors.Count == 0 ? config : null,
            Errors = errors
        };
    }

    public static IReadOnlyList<string> Validate(AcmvDocConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(config.ViewTemplate.TemplateName))
            errors.Add("ViewTemplate.TemplateName is required.");

        if (config.ViewTemplate.DefaultScale <= 0)
            errors.Add("ViewTemplate.DefaultScale must be greater than 0.");

        ValidateLinkRule("Links.Architectural", config.Links.Architectural, errors);
        ValidateLinkRule("Links.Structural", config.Links.Structural, errors);
        ValidateLinkRule("Links.MepCoordination", config.Links.MepCoordination, errors);

        var seenServiceKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var service in config.NonAcmvMepServices)
        {
            if (string.IsNullOrWhiteSpace(service.Key))
                errors.Add("NonAcmvMepServices contains an item with an empty Key.");
            else if (!seenServiceKeys.Add(service.Key))
                errors.Add($"Duplicate NonAcmvMepServices Key: '{service.Key}'.");

            ValidatePenSettings($"NonAcmvMepServices[{service.Key}]", service.AciColor, service.ProjectionLineWeight, service.CutLineWeight, service.LineweightMm, errors);
        }

        if (config.AcmvSystems.Count == 0)
            errors.Add("AcmvSystems must contain at least one ACMV system preset.");

        var seenSystemKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenFilterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sys in config.AcmvSystems)
        {
            var prefix = $"AcmvSystems[{sys.Key}]";
            if (string.IsNullOrWhiteSpace(sys.Key))
                errors.Add("AcmvSystems contains an item with an empty Key.");
            else if (!seenSystemKeys.Add(sys.Key))
                errors.Add($"Duplicate AcmvSystems Key: '{sys.Key}'.");

            if (string.IsNullOrWhiteSpace(sys.FilterName))
                errors.Add($"{prefix}.FilterName is required.");
            else if (!seenFilterNames.Add(sys.FilterName))
                errors.Add($"Duplicate AcmvSystems FilterName: '{sys.FilterName}'.");

            if (!ValidMatchModes.Contains(sys.MatchMode))
                errors.Add($"{prefix}.MatchMode '{sys.MatchMode}' is invalid.");

            if (!string.Equals(sys.MatchMode, "CategoryOnly", StringComparison.OrdinalIgnoreCase) && sys.MatchTokens.Count == 0)
                errors.Add($"{prefix}.MatchTokens must have at least one token when MatchMode is '{sys.MatchMode}'.");

            if (sys.BuiltInCategories.Count == 0)
                errors.Add($"{prefix}.BuiltInCategories must have at least one category.");

            ValidatePenSettings(prefix, sys.AciColor, sys.ProjectionLineWeight, sys.CutLineWeight, sys.LineweightMm, errors);

            if (string.IsNullOrWhiteSpace(sys.Cp83LayerBase))
            {
                errors.Add($"{prefix}.Cp83LayerBase is required.");
            }
            else
            {
                var builtLayer = Cp83LayerMapper.BuildLayerName(sys.Cp83LayerBase, sys.Cp83SystemModifier);
                if (!Cp83LayerMapper.IsValidDwgLayerName(builtLayer))
                    errors.Add($"{prefix} resolves to an invalid DWG layer name: '{builtLayer}'.");
            }
        }

        if (!ValidColorDepths.Contains(config.PdfExport.ColorDepth))
            errors.Add($"PdfExport.ColorDepth '{config.PdfExport.ColorDepth}' is invalid.");

        if (!ValidRasterQualities.Contains(config.PdfExport.RasterQuality))
            errors.Add($"PdfExport.RasterQuality '{config.PdfExport.RasterQuality}' is invalid.");

        if (!config.PdfExport.ExportIndividualSheets && !config.PdfExport.ExportCombinedPack)
            errors.Add("PdfExport must enable ExportIndividualSheets, ExportCombinedPack, or both.");

        if (string.IsNullOrWhiteSpace(config.DwgExport.ExportSetupName))
            errors.Add("DwgExport.ExportSetupName is required.");

        if (!ValidDwgColorModes.Contains(config.DwgExport.ColorMode))
            errors.Add($"DwgExport.ColorMode '{config.DwgExport.ColorMode}' is invalid.");

        if (!ValidPropOverrides.Contains(config.DwgExport.PropOverrides))
            errors.Add($"DwgExport.PropOverrides '{config.DwgExport.PropOverrides}' is invalid.");

        if (!ValidAcadVersions.Contains(config.DwgExport.FileVersion))
            errors.Add($"DwgExport.FileVersion '{config.DwgExport.FileVersion}' is invalid.");

        if (string.IsNullOrWhiteSpace(config.Output.OutputRootSubfolder))
            errors.Add("Output.OutputRootSubfolder is required.");

        if (config.Schematic is not null)
        {
            if (config.Schematic.FlowBalanceTolerancePercent < 0 || config.Schematic.FlowBalanceTolerancePercent > 100)
                errors.Add($"Schematic.FlowBalanceTolerancePercent ({config.Schematic.FlowBalanceTolerancePercent}) must be between 0 and 100.");

            for (var i = 0; i < config.Schematic.SymbolMappings.Count; i++)
            {
                var rule = config.Schematic.SymbolMappings[i];
                if (string.IsNullOrWhiteSpace(rule.Symbol) || !ValidSchematicSymbols.Contains(rule.Symbol))
                    errors.Add($"Schematic.SymbolMappings[{i}].Symbol '{rule.Symbol}' is invalid.");
            }
        }

        if (config.ClashCheck is not null)
        {
            if (config.ClashCheck.ClearanceWarningMaxMm < config.ClashCheck.ClearanceWarningMinMm)
                errors.Add("ClashCheck.ClearanceWarningMaxMm must be >= ClashCheck.ClearanceWarningMinMm.");

            if (config.ClashCheck.LinkAlignmentToleranceMm < 0)
                errors.Add($"ClashCheck.LinkAlignmentToleranceMm ({config.ClashCheck.LinkAlignmentToleranceMm}) must be >= 0.");

            if (config.ClashCheck.AssumedDuctInsulationMm < 0)
                errors.Add($"ClashCheck.AssumedDuctInsulationMm ({config.ClashCheck.AssumedDuctInsulationMm}) must be >= 0.");

            if (config.ClashCheck.NotInsulatedClassifications is not { } patterns ||
                patterns.Any(p => string.IsNullOrWhiteSpace(p) || p.TrimEnd('*').Trim().Length == 0 || p[..^1].Contains('*')))
                errors.Add("ClashCheck.NotInsulatedClassifications needs names with at most one trailing *.");

            if (config.ClashCheck.AssumedPipeInsulationMm < 0)
                errors.Add($"ClashCheck.AssumedPipeInsulationMm ({config.ClashCheck.AssumedPipeInsulationMm}) must be >= 0.");

            if (config.ClashCheck.DuplicatePositionToleranceMm < 0)
                errors.Add($"ClashCheck.DuplicatePositionToleranceMm ({config.ClashCheck.DuplicatePositionToleranceMm}) must be >= 0.");

            if (config.ClashCheck.DuplicateSizeToleranceMm < 0)
                errors.Add($"ClashCheck.DuplicateSizeToleranceMm ({config.ClashCheck.DuplicateSizeToleranceMm}) must be >= 0.");

            if (config.ClashCheck.ClusterDistanceMm < 0)
                errors.Add($"ClashCheck.ClusterDistanceMm ({config.ClashCheck.ClusterDistanceMm}) must be >= 0.");

            if (config.ClashCheck.SectionBoxPaddingMm < 0)
                errors.Add($"ClashCheck.SectionBoxPaddingMm ({config.ClashCheck.SectionBoxPaddingMm}) must be >= 0.");

            if (string.IsNullOrWhiteSpace(config.ClashCheck.ClashViewName))
                errors.Add("ClashCheck.ClashViewName is required.");
        }

        if (config.ModelCheck is not null)
        {
            var mc = config.ModelCheck;
            if (mc.MinElbowRadiusRatio <= 0)
                errors.Add($"ModelCheck.MinElbowRadiusRatio ({mc.MinElbowRadiusRatio}) must be > 0.");

            if (mc.MaxAspectRatio < 1.0)
                errors.Add($"ModelCheck.MaxAspectRatio ({mc.MaxAspectRatio}) must be >= 1.0.");

            if (mc.SizeMismatchToleranceMm < 0)
                errors.Add($"ModelCheck.SizeMismatchToleranceMm ({mc.SizeMismatchToleranceMm}) must be >= 0.");

            if (mc.DisconnectedGapMm < 0)
                errors.Add($"ModelCheck.DisconnectedGapMm ({mc.DisconnectedGapMm}) must be >= 0.");

            if (mc.MaxLevelOffsetMm < 0)
                errors.Add($"ModelCheck.MaxLevelOffsetMm ({mc.MaxLevelOffsetMm}) must be >= 0.");

            if (mc.DuplicatePositionToleranceMm < 0)
                errors.Add($"ModelCheck.DuplicatePositionToleranceMm ({mc.DuplicatePositionToleranceMm}) must be >= 0.");

            if (mc.DuplicateSizeToleranceMm < 0)
                errors.Add($"ModelCheck.DuplicateSizeToleranceMm ({mc.DuplicateSizeToleranceMm}) must be >= 0.");

            if (mc.SectionBoxPaddingMm < 0)
                errors.Add($"ModelCheck.SectionBoxPaddingMm ({mc.SectionBoxPaddingMm}) must be >= 0.");

            if (mc.MinDuctInsulationThicknessMm is < 0)
                errors.Add($"ModelCheck.MinDuctInsulationThicknessMm ({mc.MinDuctInsulationThicknessMm}) must be >= 0.");

            if (mc.MinPipeInsulationThicknessMm is < 0)
                errors.Add($"ModelCheck.MinPipeInsulationThicknessMm ({mc.MinPipeInsulationThicknessMm}) must be >= 0.");

            if (string.IsNullOrWhiteSpace(mc.CheckViewName))
                errors.Add("ModelCheck.CheckViewName is required.");
        }

        return errors;
    }

    private static void ValidateLinkRule(string prefix, LinkStyleRule rule, List<string> errors)
    {
        ValidatePenSettings(prefix, rule.AciColor, rule.ProjectionLineWeight, rule.CutLineWeight, rule.LineweightMm, errors);
        if (string.IsNullOrWhiteSpace(rule.Cp83LayerBase))
            errors.Add($"{prefix}.Cp83LayerBase is required.");
    }

    private static void ValidatePenSettings(
        string prefix,
        int aciColor,
        int projWeight,
        int cutWeight,
        double lineweightMm,
        List<string> errors)
    {
        if (!AciColorTable.IsValidAci(aciColor))
            errors.Add($"{prefix}.AciColor ({aciColor}) must be between {AciColorTable.MinAci} and {AciColorTable.MaxAci}.");

        if (!AciColorTable.IsValidRevitLineWeight(projWeight))
            errors.Add($"{prefix}.ProjectionLineWeight ({projWeight}) must be between {AciColorTable.MinRevitLineWeight} and {AciColorTable.MaxRevitLineWeight}.");

        if (!AciColorTable.IsValidRevitLineWeight(cutWeight))
            errors.Add($"{prefix}.CutLineWeight ({cutWeight}) must be between {AciColorTable.MinRevitLineWeight} and {AciColorTable.MaxRevitLineWeight}.");

        if (lineweightMm <= 0 || lineweightMm > 5.0)
            errors.Add($"{prefix}.LineweightMm ({lineweightMm}) must be > 0 and <= 5.0.");
    }
}
