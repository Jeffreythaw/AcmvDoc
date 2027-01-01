namespace AcmvDoc.Core.Models;

/// <summary>
/// Root editable configuration model persisted in acmv-doc-config.json.
/// Controls Singapore ACMV/MEP view template graphics, Revit link toning,
/// compact Vector PDF export, and AutoCAD CP 83 + CTB-ready 2D DWG export.
/// </summary>
public sealed class AcmvDocConfig
{
    public string SchemaVersion { get; set; } = "1.0";
    public string StandardReference { get; set; } = "Singapore CP 83 (ACMV/MEP Layering) + CTB ACI Pen Mapping";
    public ViewTemplateConfig ViewTemplate { get; set; } = new();
    public LinkOverrideConfig Links { get; set; } = new();
    public List<DisciplineGraphicPreset> NonAcmvMepServices { get; set; } = new();
    public List<AcmvSystemPreset> AcmvSystems { get; set; } = new();
    public PdfExportConfig PdfExport { get; set; } = new();
    public DwgExportConfig DwgExport { get; set; } = new();
    public OutputConfig Output { get; set; } = new();
    public SchematicConfig Schematic { get; set; } = SchematicConfig.CreateDefault();
    public ClashCheckConfig ClashCheck { get; set; } = ClashCheckConfig.CreateDefault();
    /// <summary>Look for a newer release on GitHub once a day when Revit starts.</summary>
    public bool CheckForUpdates { get; set; } = true;
    public ModelCheckConfig ModelCheck { get; set; } = ModelCheckConfig.CreateDefault();
}

public sealed class RgbColor
{
    public byte R { get; set; }
    public byte G { get; set; }
    public byte B { get; set; }

    public RgbColor() { }

    public RgbColor(byte r, byte g, byte b)
    {
        R = r;
        G = g;
        B = b;
    }

    public string ToDisplayString() => $"{R},{G},{B}";
}

public sealed class ViewTemplateConfig
{
    public string TemplateName { get; set; } = "ACMV_Documentation";
    public string DisplayStyle { get; set; } = "HiddenLine";
    public string DetailLevel { get; set; } = "Fine";
    public string Discipline { get; set; } = "Mechanical";
    public int DefaultScale { get; set; } = 100;
    public bool DisableShadows { get; set; } = true;
    public bool DisableDepthCueing { get; set; } = true;
    public bool DisableSketchyLines { get; set; } = true;
    public bool ApplyToFloorAndCeilingPlansWhenNoSelection { get; set; } = true;
}

public sealed class LinkOverrideConfig
{
    public LinkStyleRule Architectural { get; set; } = new()
    {
        DisplayName = "Architectural Link",
        Keywords = ["ARCH", "ARC", "AR_", "-AR-", "_AR_", "ARCHITECTURAL"],
        Halftone = true,
        ProjectionLineWeight = 1,
        CutLineWeight = 1,
        LineweightMm = 0.09,
        AciColor = 8,
        Rgb = new RgbColor(128, 128, 128),
        Cp83LayerBase = "A-BASE-LINK-"
    };

    public LinkStyleRule Structural { get; set; } = new()
    {
        DisplayName = "Structural Link",
        Keywords = ["STR", "STRC", "ST_", "-ST-", "_ST_", "STRUCTURAL", "C&S", "CS_"],
        Halftone = true,
        ProjectionLineWeight = 1,
        CutLineWeight = 1,
        LineweightMm = 0.09,
        AciColor = 8,
        Rgb = new RgbColor(128, 128, 128),
        Cp83LayerBase = "S-STRC-LINK-"
    };

    public LinkStyleRule MepCoordination { get; set; } = new()
    {
        DisplayName = "Other MEP Coordination Link",
        Keywords = ["ELEC", "EL_", "-EL-", "PLBG", "PL_", "-PL-", "SAN", "FIRE", "FP_", "-FP-", "SPRK", "ELV", "BMS"],
        Halftone = true,
        ProjectionLineWeight = 1,
        CutLineWeight = 1,
        LineweightMm = 0.13,
        AciColor = 9,
        Rgb = new RgbColor(168, 168, 168),
        Cp83LayerBase = "M-COOR-LINK-"
    };
}

public sealed class LinkStyleRule
{
    public string DisplayName { get; set; } = string.Empty;
    public List<string> Keywords { get; set; } = new();
    public bool Halftone { get; set; } = true;
    public int ProjectionLineWeight { get; set; } = 1;
    public int CutLineWeight { get; set; } = 1;
    public double LineweightMm { get; set; } = 0.09;
    public int AciColor { get; set; } = 8;
    public RgbColor Rgb { get; set; } = new(128, 128, 128);
    public string Cp83LayerBase { get; set; } = "A-BASE-LINK-";
}

public sealed class DisciplineGraphicPreset
{
    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public List<string> BuiltInCategories { get; set; } = new();
    public bool Halftone { get; set; } = true;
    public int ProjectionLineWeight { get; set; } = 1;
    public int CutLineWeight { get; set; } = 1;
    public double LineweightMm { get; set; } = 0.13;
    public int AciColor { get; set; } = 9;
    public RgbColor Rgb { get; set; } = new(168, 168, 168);
    public string Cp83LayerBase { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
}

public sealed class AcmvSystemPreset
{
    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string FilterName { get; set; } = string.Empty;

    /// <summary>
    /// Supported values: SystemClassification, SystemName, SystemAbbreviation, CategoryOnly.
    /// </summary>
    public string MatchMode { get; set; } = "SystemClassification";

    public List<string> MatchTokens { get; set; } = new();
    public List<string> BuiltInCategories { get; set; } = new();
    public bool Halftone { get; set; }
    public int ProjectionLineWeight { get; set; } = 4;
    public int CutLineWeight { get; set; } = 5;
    public double LineweightMm { get; set; } = 0.35;
    public int AciColor { get; set; } = 150;
    public RgbColor Rgb { get; set; } = new(0, 127, 255);
    public string Cp83LayerBase { get; set; } = "M-ACON-DUCT-";
    public string Cp83SystemModifier { get; set; } = "SUPP";
    public string Notes { get; set; } = string.Empty;
}

public sealed class PdfExportConfig
{
    public bool AlwaysUseRaster { get; set; }
    public string ColorDepth { get; set; } = "Color";
    public string RasterQuality { get; set; } = "Medium";
    public bool HideReferencePlane { get; set; } = true;
    public bool HideCropBoundaries { get; set; } = true;
    public bool HideScopeBoxes { get; set; } = true;
    public bool HideUnreferencedViewTags { get; set; } = true;
    public bool MaskCoincidentLines { get; set; } = true;
    public bool ExportIndividualSheets { get; set; } = true;
    public bool ExportCombinedPack { get; set; } = true;
    public string CombinedFileName { get; set; } = "ACMV_Combined_Pack";
}

public sealed class DwgExportConfig
{
    public string ExportSetupName { get; set; } = "ACMV_CP83_CTB";
    public string ColorMode { get; set; } = "IndexColors";
    public string PropOverrides { get; set; } = "ByLayer";
    public string FileVersion { get; set; } = "R2018";
    public bool MergedViews { get; set; } = true;
    public string TargetUnit { get; set; } = "Millimeter";
    public bool UseSystemClassificationModifier { get; set; } = true;
}

public sealed class OutputConfig
{
    public string OutputRootSubfolder { get; set; } = "ACMV_Export";
    public string PdfSubfolder { get; set; } = "PDF";
    public string DwgSubfolder { get; set; } = "DWG";
    public string DrawingRegisterFileName { get; set; } = "Drawing_Register.csv";
    public string CtbMappingFileName { get; set; } = "CTB_Mapping_Guide.csv";
    public string FileNamePattern { get; set; } = "{SheetNumber}_{SheetName}_{Revision}";
}

public sealed class SchematicConfig
{
    public bool GroupRepeatedTerminalsByDefault { get; set; } = true;
    public double FlowBalanceTolerancePercent { get; set; } = 5.0;
    public List<SchematicSymbolRule> SymbolMappings { get; set; } = new();

    public static SchematicConfig CreateDefault() => new()
    {
        GroupRepeatedTerminalsByDefault = true,
        FlowBalanceTolerancePercent = 5.0,
        SymbolMappings =
        [
            new SchematicSymbolRule
            {
                Symbol = "Pump",
                Categories = ["OST_MechanicalEquipment", "OST_PlumbingEquipment"],
                PartTypes = ["Pump"],
                Keywords = ["PUMP", "CHWP", "PCHWP", "SCHWP", "CWP", "BOOSTER"]
            },
            new SchematicSymbolRule
            {
                Symbol = "Fan",
                Categories = ["OST_MechanicalEquipment"],
                PartTypes = ["Fan"],
                Keywords = ["FAN", "EAF", "SAF", "FAF", "SEF", "JET FAN", "EXHAUST FAN", "SUPPLY FAN"]
            },
            new SchematicSymbolRule
            {
                Symbol = "Equipment",
                Categories = ["OST_MechanicalEquipment"],
                PartTypes = ["Normal", "Equipment"],
                Keywords = ["CHILLER", "AHU", "FCU", "PAU", "MAU", "BOILER", "COOLING TOWER", "HEAT EXCHANGER", "VRF", "VRV", "CU", "CONDENSER"]
            },
            new SchematicSymbolRule
            {
                Symbol = "Valve",
                Categories = ["OST_PipeAccessory"],
                PartTypes = ["Valve", "ValveBreaksInto", "ValveNormal", "PipeAccessory"],
                Keywords = ["VALVE", "STRAINER", "PICV", "DRV", "NRV", "BFV", "BV", "GV", "CHECK VALVE", "PRV"]
            },
            new SchematicSymbolRule
            {
                Symbol = "Damper",
                Categories = ["OST_DuctAccessory"],
                PartTypes = ["Damper", "DuctAccessory"],
                Keywords = ["DAMPER", "VCD", "FD", "MD", "MSD", "FSD", "ATTENUATOR"]
            },
            new SchematicSymbolRule
            {
                Symbol = "AirTerminal",
                Categories = ["OST_DuctTerminal"],
                PartTypes = ["AirTerminal"],
                Keywords = ["DIFFUSER", "GRILLE", "LOUVRE", "LOUVER", "TERMINAL", "SAD", "RAG", "EAG", "FAD"]
            },
            new SchematicSymbolRule
            {
                Symbol = "Sprinkler",
                Categories = ["OST_Sprinklers"],
                PartTypes = ["Sprinkler"],
                Keywords = ["SPRINKLER"]
            },
            new SchematicSymbolRule
            {
                Symbol = "PlumbingFixture",
                Categories = ["OST_PlumbingFixtures", "OST_PlumbingEquipment"],
                PartTypes = ["PlumbingFixture"],
                Keywords = ["WC", "BASIN", "SINK", "URINAL", "FLOOR TRAP", "GULLY", "FIXTURE", "TAP", "SHOWER"]
            }
        ]
    };
}

public sealed class SchematicSymbolRule
{
    /// <summary>
    /// Supported values: Equipment, Pump, Fan, Valve, Damper, AirTerminal, Sprinkler, PlumbingFixture, GenericBox.
    /// </summary>
    public string Symbol { get; set; } = "GenericBox";
    public List<string> Categories { get; set; } = new();
    public List<string> PartTypes { get; set; } = new();
    public List<string> Keywords { get; set; } = new();
}

public sealed class ClashCheckConfig
{
    public double DefaultClearanceMm { get; set; } = 50.0;
    public double ClearanceWarningMinMm { get; set; } = 0.0;
    public double ClearanceWarningMaxMm { get; set; } = 300.0;
    public double LinkAlignmentToleranceMm { get; set; } = 5.0;
    public double AssumedDuctInsulationMm { get; set; } = 25.0;
    public List<string> NotInsulatedClassifications { get; set; } = ["Exhaust Air", "Fire Protection*", "Sanitary", "Vent"];
    public double AssumedPipeInsulationMm { get; set; } = 25.0;
    public double DuplicatePositionToleranceMm { get; set; } = 5.0;
    public double DuplicateSizeToleranceMm { get; set; } = 5.0;
    public double ClusterDistanceMm { get; set; } = 500.0;
    public double SectionBoxPaddingMm { get; set; } = 500.0;
    public string ClashViewName { get; set; } = "ACMV_Clash";

    public static ClashCheckConfig CreateDefault() => new();
}
