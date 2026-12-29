using AcmvDoc.Core.Models;
using AcmvDoc.Core.Standards;

namespace AcmvDoc.Core.Config;

/// <summary>
/// Provides the turnkey Singapore ACMV/MEP documentation preset configuration.
/// All values are persisted to acmv-doc-config.json and can be edited without recompiling.
/// </summary>
public static class AcmvDocConfigDefaults
{
    public static AcmvDocConfig CreateDefault()
    {
        var ductCategories = new List<string>
        {
            "OST_DuctCurves",
            "OST_DuctFitting",
            "OST_DuctAccessory",
            "OST_DuctTerminal",
            "OST_FlexDuctCurves",
            "OST_DuctInsulations",
            "OST_DuctLinings",
            "OST_PlaceHolderDucts"
        };

        var pipeCategories = new List<string>
        {
            "OST_PipeCurves",
            "OST_PipeFitting",
            "OST_PipeAccessory",
            "OST_FlexPipeCurves",
            "OST_PipeInsulations",
            "OST_PlaceHolderPipes"
        };

        return new AcmvDocConfig
        {
            SchemaVersion = "1.0",
            StandardReference = "Singapore CP 83 (ACMV/MEP Layering) + ISO/CTB ACI Pen Table",
            ViewTemplate = new ViewTemplateConfig
            {
                TemplateName = "ACMV_Documentation",
                DisplayStyle = "HiddenLine",
                DetailLevel = "Fine",
                Discipline = "Mechanical",
                DefaultScale = 100,
                DisableShadows = true,
                DisableDepthCueing = true,
                DisableSketchyLines = true,
                ApplyToFloorAndCeilingPlansWhenNoSelection = true
            },
            Links = new LinkOverrideConfig(),
            NonAcmvMepServices =
            [
                new DisciplineGraphicPreset
                {
                    Key = "Electrical",
                    DisplayName = "Electrical Services (Coordination)",
                    BuiltInCategories =
                    [
                        "OST_CableTray",
                        "OST_CableTrayFitting",
                        "OST_Conduit",
                        "OST_ConduitFitting",
                        "OST_ElectricalEquipment",
                        "OST_ElectricalFixtures",
                        "OST_LightingFixtures",
                        "OST_LightingDevices",
                        "OST_DataDevices",
                        "OST_CommunicationDevices"
                    ],
                    Halftone = true,
                    ProjectionLineWeight = 1,
                    CutLineWeight = 1,
                    LineweightMm = 0.13,
                    AciColor = 9,
                    Rgb = new RgbColor(168, 168, 168),
                    Cp83LayerBase = "E-POWR-",
                    Notes = "Muted light grey halftone for ceiling/riser coordination"
                },
                new DisciplineGraphicPreset
                {
                    Key = "Plumbing",
                    DisplayName = "Plumbing & Sanitary Services (Coordination)",
                    BuiltInCategories =
                    [
                        "OST_PlumbingFixtures",
                        "OST_PlumbingEquipment"
                    ],
                    Halftone = true,
                    ProjectionLineWeight = 1,
                    CutLineWeight = 1,
                    LineweightMm = 0.13,
                    AciColor = 9,
                    Rgb = new RgbColor(168, 168, 168),
                    Cp83LayerBase = "P-PLBG-",
                    Notes = "Muted light grey halftone; sanitary/water pipes muted via links or non-CHW systems"
                },
                new DisciplineGraphicPreset
                {
                    Key = "FireProtection",
                    DisplayName = "Fire Protection Services (Coordination)",
                    BuiltInCategories =
                    [
                        "OST_Sprinklers",
                        "OST_FireAlarmDevices",
                        "OST_FireProtection"
                    ],
                    Halftone = true,
                    ProjectionLineWeight = 1,
                    CutLineWeight = 1,
                    LineweightMm = 0.13,
                    AciColor = 9,
                    Rgb = new RgbColor(168, 168, 168),
                    Cp83LayerBase = "F-FIRE-",
                    Notes = "Muted light grey halftone so ACMV & Smoke Control stand out clearly"
                }
            ],
            AcmvSystems =
            [
                new AcmvSystemPreset
                {
                    Key = "SupplyAir",
                    DisplayName = "Supply Air (SA)",
                    FilterName = "ACMV_SupplyAir",
                    MatchMode = "SystemClassification",
                    MatchTokens = ["Supply Air", "SA"],
                    BuiltInCategories = new List<string>(ductCategories),
                    Halftone = false,
                    ProjectionLineWeight = 5,
                    CutLineWeight = 6,
                    LineweightMm = 0.35,
                    AciColor = 150,
                    Rgb = new RgbColor(0, 127, 255),
                    Cp83LayerBase = Cp83LayerMapper.DuctBase,
                    Cp83SystemModifier = "SUPP",
                    Notes = "Supply air ductwork & fittings (Azure Blue, 0.35 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "SupplyDiffusers",
                    DisplayName = "Supply Air Diffusers (SAD)",
                    FilterName = "ACMV_SupplyDiffusers",
                    MatchMode = "SystemClassification",
                    MatchTokens = ["Supply Air"],
                    BuiltInCategories = ["OST_DuctTerminal"],
                    Halftone = false,
                    ProjectionLineWeight = 4,
                    CutLineWeight = 4,
                    LineweightMm = 0.25,
                    AciColor = 140,
                    Rgb = new RgbColor(0, 124, 165),
                    Cp83LayerBase = Cp83LayerMapper.SupplyDiffuserBase,
                    Cp83SystemModifier = "DIFF",
                    Notes = "Supply air diffusers & linear slot diffusers (0.25 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "ReturnAir",
                    DisplayName = "Return Air (RA)",
                    FilterName = "ACMV_ReturnAir",
                    MatchMode = "SystemClassification",
                    MatchTokens = ["Return Air", "RA"],
                    BuiltInCategories = new List<string>(ductCategories),
                    Halftone = false,
                    ProjectionLineWeight = 5,
                    CutLineWeight = 6,
                    LineweightMm = 0.35,
                    AciColor = 210,
                    Rgb = new RgbColor(204, 0, 153),
                    Cp83LayerBase = Cp83LayerMapper.DuctBase,
                    Cp83SystemModifier = "RETN",
                    Notes = "Return air ductwork & fittings (Deep Magenta, 0.35 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "ReturnDiffusers",
                    DisplayName = "Return / Exhaust Air Grilles (RAG/EAG)",
                    FilterName = "ACMV_ReturnDiffusers",
                    MatchMode = "SystemClassification",
                    MatchTokens = ["Return Air", "Exhaust Air"],
                    BuiltInCategories = ["OST_DuctTerminal"],
                    Halftone = false,
                    ProjectionLineWeight = 4,
                    CutLineWeight = 4,
                    LineweightMm = 0.25,
                    AciColor = 220,
                    Rgb = new RgbColor(165, 0, 124),
                    Cp83LayerBase = Cp83LayerMapper.ReturnDiffuserBase,
                    Cp83SystemModifier = "GRIL",
                    Notes = "Return & exhaust grilles / registers (0.25 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "ExhaustAir",
                    DisplayName = "Exhaust Air (EA)",
                    FilterName = "ACMV_ExhaustAir",
                    MatchMode = "SystemClassification",
                    MatchTokens = ["Exhaust Air", "EA", "Toilet Exhaust", "Kitchen Exhaust"],
                    BuiltInCategories = new List<string>(ductCategories),
                    Halftone = false,
                    ProjectionLineWeight = 5,
                    CutLineWeight = 6,
                    LineweightMm = 0.35,
                    AciColor = 32,
                    Rgb = new RgbColor(165, 82, 0),
                    Cp83LayerBase = Cp83LayerMapper.DuctBase,
                    Cp83SystemModifier = "EXHT",
                    Notes = "General/toilet/kitchen exhaust ductwork (Ochre Brown, 0.35 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "FreshAir",
                    DisplayName = "Fresh / Outdoor Air (FA/OA)",
                    FilterName = "ACMV_FreshAir",
                    MatchMode = "SystemName",
                    MatchTokens = ["Fresh Air", "Outdoor Air", "FA", "OA", "Makeup Air", "MAU"],
                    BuiltInCategories = new List<string>(ductCategories),
                    Halftone = false,
                    ProjectionLineWeight = 5,
                    CutLineWeight = 6,
                    LineweightMm = 0.35,
                    AciColor = 92,
                    Rgb = new RgbColor(0, 153, 76),
                    Cp83LayerBase = Cp83LayerMapper.DuctBase,
                    Cp83SystemModifier = "FRSH",
                    Notes = "Fresh / outdoor air intake & makeup air ductwork (Medium Green, 0.35 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "SmokeControl",
                    DisplayName = "Smoke Control / Pressurization (SCDF)",
                    FilterName = "ACMV_SmokeControl",
                    MatchMode = "SystemName",
                    MatchTokens = ["Smoke", "SMK", "SED", "SPD", "Pressurization", "Purge"],
                    BuiltInCategories = new List<string>(ductCategories),
                    Halftone = false,
                    ProjectionLineWeight = 6,
                    CutLineWeight = 7,
                    LineweightMm = 0.50,
                    AciColor = 1,
                    Rgb = new RgbColor(255, 0, 0),
                    Cp83LayerBase = Cp83LayerMapper.SmokeControlBase,
                    Cp83SystemModifier = "SMOK",
                    Notes = "Engineered smoke control, staircase pressurization & smoke purge (Red, bold 0.50 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "MechVentStructure",
                    DisplayName = "Mechanical Ventilation Plenums & Supports",
                    FilterName = "ACMV_MechVentStructure",
                    MatchMode = "SystemName",
                    MatchTokens = ["MV", "Plenum", "Shaft", "Ventilation"],
                    BuiltInCategories = ["OST_DuctCurves", "OST_DuctFitting", "OST_DuctAccessory"],
                    Halftone = false,
                    ProjectionLineWeight = 4,
                    CutLineWeight = 5,
                    LineweightMm = 0.25,
                    AciColor = 170,
                    Rgb = new RgbColor(0, 63, 255),
                    Cp83LayerBase = Cp83LayerMapper.MechVentStructureBase,
                    Cp83SystemModifier = "STRC",
                    Notes = "Mechanical ventilation shafts, plenums & structural framing elements (0.25 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "ChilledWaterSupply",
                    DisplayName = "Chilled Water Supply (CHWS)",
                    FilterName = "ACMV_ChilledWaterSupply",
                    MatchMode = "SystemName",
                    MatchTokens = ["Chilled Water Supply", "CHWS", "CWS"],
                    BuiltInCategories = new List<string>(pipeCategories),
                    Halftone = false,
                    ProjectionLineWeight = 5,
                    CutLineWeight = 6,
                    LineweightMm = 0.35,
                    AciColor = 5,
                    Rgb = new RgbColor(0, 0, 255),
                    Cp83LayerBase = Cp83LayerMapper.ChilledWaterBase,
                    Cp83SystemModifier = "CHWS",
                    Notes = "Chilled water supply piping & valves (Blue, 0.35 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "ChilledWaterReturn",
                    DisplayName = "Chilled Water Return (CHWR)",
                    FilterName = "ACMV_ChilledWaterReturn",
                    MatchMode = "SystemName",
                    MatchTokens = ["Chilled Water Return", "CHWR", "CWR"],
                    BuiltInCategories = new List<string>(pipeCategories),
                    Halftone = false,
                    ProjectionLineWeight = 5,
                    CutLineWeight = 6,
                    LineweightMm = 0.35,
                    AciColor = 130,
                    Rgb = new RgbColor(0, 165, 165),
                    Cp83LayerBase = Cp83LayerMapper.ChilledWaterBase,
                    Cp83SystemModifier = "CHWR",
                    Notes = "Chilled water return piping & valves (Teal, 0.35 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "CondensateDrain",
                    DisplayName = "Condensate Drain (CD)",
                    FilterName = "ACMV_CondensateDrain",
                    MatchMode = "SystemName",
                    MatchTokens = ["Condensate", "CD", "Drain"],
                    BuiltInCategories = new List<string>(pipeCategories),
                    Halftone = false,
                    ProjectionLineWeight = 4,
                    CutLineWeight = 5,
                    LineweightMm = 0.25,
                    AciColor = 42,
                    Rgb = new RgbColor(165, 124, 0),
                    Cp83LayerBase = Cp83LayerMapper.ChilledWaterBase,
                    Cp83SystemModifier = "COND",
                    Notes = "ACMV condensate drain piping (Olive Gold, 0.25 mm)"
                },
                new AcmvSystemPreset
                {
                    Key = "AcmvEquipment",
                    DisplayName = "ACMV Equipment (AHU / FCU / Chiller / Fans)",
                    FilterName = "ACMV_Equipment",
                    MatchMode = "CategoryOnly",
                    MatchTokens = [],
                    BuiltInCategories = ["OST_MechanicalEquipment"],
                    Halftone = false,
                    ProjectionLineWeight = 5,
                    CutLineWeight = 6,
                    LineweightMm = 0.50,
                    AciColor = 7,
                    Rgb = new RgbColor(0, 0, 0),
                    Cp83LayerBase = Cp83LayerMapper.EquipmentBase,
                    Cp83SystemModifier = "EQPT",
                    Notes = "AHU, FCU, PAU, Chillers, Cooling Towers, Fans & Pumps (Black/White ACI 7, 0.50 mm)"
                }
            ],
            PdfExport = new PdfExportConfig
            {
                AlwaysUseRaster = false,
                ColorDepth = "Color",
                RasterQuality = "Medium",
                HideReferencePlane = true,
                HideCropBoundaries = true,
                HideScopeBoxes = true,
                HideUnreferencedViewTags = true,
                MaskCoincidentLines = true,
                ExportIndividualSheets = true,
                ExportCombinedPack = true,
                CombinedFileName = "ACMV_Combined_Pack"
            },
            DwgExport = new DwgExportConfig
            {
                ExportSetupName = "ACMV_CP83_CTB",
                ColorMode = "IndexColors",
                PropOverrides = "ByLayer",
                FileVersion = "R2018",
                MergedViews = true,
                TargetUnit = "Millimeter",
                UseSystemClassificationModifier = true
            },
            Output = new OutputConfig
            {
                OutputRootSubfolder = "ACMV_Export",
                PdfSubfolder = "PDF",
                DwgSubfolder = "DWG",
                DrawingRegisterFileName = "Drawing_Register.csv",
                CtbMappingFileName = "CTB_Mapping_Guide.csv",
                FileNamePattern = "{SheetNumber}_{SheetName}_{Revision}"
            },
            Schematic = SchematicConfig.CreateDefault(),
            ClashCheck = ClashCheckConfig.CreateDefault(),
            ModelCheck = ModelCheckConfig.CreateDefault()
        };
    }
}
