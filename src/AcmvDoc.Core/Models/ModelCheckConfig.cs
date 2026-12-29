namespace AcmvDoc.Core.Models;

/// <summary>
/// Editable configuration for the ACMV Model Check add-in persisted in the "ModelCheck"
/// section of acmv-doc-config.json. Older config files without this section automatically
/// fall back to <see cref="CreateDefault"/>.
/// </summary>
public sealed class ModelCheckConfig
{
    public double MinElbowRadiusRatio { get; set; } = 1.5;
    public bool CheckPipeElbows { get; set; } = false;
    public double MaxAspectRatio { get; set; } = 4.0;
    public double SizeMismatchToleranceMm { get; set; } = 1.0;
    public double DisconnectedGapMm { get; set; } = 50.0;
    public double MaxLevelOffsetMm { get; set; } = 6000.0;
    public double DuplicatePositionToleranceMm { get; set; } = 5.0;
    public double DuplicateSizeToleranceMm { get; set; } = 5.0;
    public double SectionBoxPaddingMm { get; set; } = 500.0;
    public string CheckViewName { get; set; } = "ACMV_ModelCheck";

    /// <summary>
    /// Rule 1 (FAMILY) allow-list. Empty by default; when empty, the allow-list check
    /// reports Not Checked (never a pass). Entries match "FamilyName: TypeName" or "FamilyName".
    /// </summary>
    public List<string> AllowedFamilyTypes { get; set; } = new();

    /// <summary>
    /// Rule 7 (PARAMETER) required parameter names per Revit BuiltInCategory key.
    /// Checked on both instance and type parameters.
    /// </summary>
    public Dictionary<string, List<string>> RequiredParametersByCategory { get; set; } = CreateDefaultRequiredParameters();

    /// <summary>
    /// Rule 8 (INSULATION) system classifications that require insulation.
    /// </summary>
    public List<string> InsulatedSystemClassifications { get; set; } =
    [
        "Supply Air",
        "Return Air",
        "Hydronic Supply",
        "Hydronic Return"
    ];

    /// <summary>
    /// Rule 8 (INSULATION) optional minimum duct insulation thickness in mm.
    /// Checked only when supplied (non-null).
    /// </summary>
    public double? MinDuctInsulationThicknessMm { get; set; }

    /// <summary>
    /// Rule 8 (INSULATION) optional minimum pipe insulation thickness in mm.
    /// Checked only when supplied (non-null).
    /// </summary>
    public double? MinPipeInsulationThicknessMm { get; set; }

    /// <summary>
    /// Rule 10 (TAG) ACMV categories expected to be tagged in user-chosen plan views.
    /// </summary>
    public List<string> TaggableCategories { get; set; } =
    [
        "OST_DuctCurves",
        "OST_PipeCurves",
        "OST_DuctTerminal",
        "OST_MechanicalEquipment",
        "OST_DuctAccessory",
        "OST_PipeAccessory"
    ];

    /// <summary>
    /// Rule 12 (MATERIAL) optional allowed material names. Empty by default; when empty,
    /// the allowed-material check reports Not Checked (never a pass).
    /// </summary>
    public List<string> AllowedMaterials { get; set; } = new();

    public static Dictionary<string, List<string>> CreateDefaultRequiredParameters() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["OST_MechanicalEquipment"] = ["Mark", "Type Mark"],
        ["OST_DuctTerminal"] = ["Mark", "Type Mark"],
        ["OST_DuctAccessory"] = ["Mark"],
        ["OST_PipeAccessory"] = ["Mark"]
    };

    public static ModelCheckConfig CreateDefault() => new();
}
