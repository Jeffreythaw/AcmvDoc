using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.ModelCheck;

public enum ModelCheckScopeKind
{
    WholeModel = 0,
    ActiveView = 1,
    Levels = 2
}

public enum ModelCheckRuleId
{
    FAMILY = 1,
    ELBOW = 2,
    SIZE = 3,
    CONNECTION = 4,
    SYSTEM = 5,
    FLOW = 6,
    PARAMETER = 7,
    INSULATION = 8,
    LEVEL = 9,
    TAG = 10,
    DUPLICATE = 11,
    MATERIAL = 12
}

public enum ModelCheckSeverity
{
    Error = 0,
    Warning = 1,
    Uncertain = 2,
    NotChecked = 3
}

public enum ModelCheckReviewStatus
{
    New = 0,
    Reviewed = 1,
    Accepted = 2
}

public enum RuleCoverageStatus
{
    Checked = 0,
    Partial = 1,
    NotChecked = 2,
    Disabled = 3
}

public enum ModelCheckNotCheckedReason
{
    EmptyScope = 0,
    LinkUnloaded = 1,
    WorksetClosed = 2,
    AllowListEmpty = 3,
    NoTagViewsSelected = 4,
    ConfigEmpty = 5,
    MissingGeometryOrData = 6,
    ExtractionError = 7,
    RuleEvaluationError = 8,
    CancelledByUser = 9,
    NestedLink = 10
}

public enum ConnectorDomainKind
{
    Unknown = 0,
    Hvac = 1,
    Piping = 2,
    Electrical = 3,
    Other = 4
}

public enum ConnectorShapeKind
{
    Unknown = 0,
    Round = 1,
    Rectangular = 2,
    Oval = 3
}

public enum ParameterPresenceKind
{
    DoesNotExist = 0,
    Empty = 1,
    Populated = 2
}

public sealed record ModelCheckRuleInfo(
    ModelCheckRuleId Id,
    string Code,
    string Name,
    string Description,
    bool DefaultEnabled);

public static class ModelCheckRuleCatalog
{
    public static IReadOnlyList<ModelCheckRuleInfo> AllRules { get; } =
    [
        new(ModelCheckRuleId.FAMILY, "FAMILY", "Family & Type Governance", "Checks against configured allow-list (Not Checked when empty) and flags Generic Model or in-place families used as ACMV parts.", true),
        new(ModelCheckRuleId.ELBOW, "ELBOW", "Elbow Bend Radius Ratio", "Checks centreline radius / bend-plane duct width (or round diameter) from connectors. Square elbows report Uncertain ('check turning vanes'). Pipe elbows off by default.", true),
        new(ModelCheckRuleId.SIZE, "SIZE", "Size & Aspect Ratio", "Checks fitting-to-duct/pipe connector size match, aspect ratio above configured limit (Warning), and zero/missing sizes.", true),
        new(ModelCheckRuleId.CONNECTION, "CONNECTION", "Open & Likely Disconnected Connectors", "Checks open HVAC/piping connectors and separately flags pairs within the configured gap as likely disconnected.", true),
        new(ModelCheckRuleId.SYSTEM, "SYSTEM", "System Classification & Naming", "Checks none/undefined system classification, conflicting classifications joined, and missing system name.", true),
        new(ModelCheckRuleId.FLOW, "FLOW", "Air Terminal Flow & Duct Connection", "Checks air terminals for zero/missing airflow (via UnitUtils) and missing duct connection.", true),
        new(ModelCheckRuleId.PARAMETER, "PARAMETER", "Required Parameters", "Checks configured required parameters per category across instance and type, separating 'does not exist' from 'empty'.", true),
        new(ModelCheckRuleId.INSULATION, "INSULATION", "Insulation Presence & Min Thickness", "Checks missing insulation for configured system classifications and optional minimum thickness when supplied.", true),
        new(ModelCheckRuleId.LEVEL, "LEVEL", "Reference Level & Offset", "Checks missing reference level and vertical offset from Level.ProjectElevation exceeding configured limit.", true),
        new(ModelCheckRuleId.TAG, "TAG", "Plan View Tagging", "Checks untagged visible ACMV elements in user-chosen plan views (supports multi-reference tags; Not Checked if no view chosen).", true),
        new(ModelCheckRuleId.DUPLICATE, "DUPLICATE", "Duplicate Elements", "Detects co-located same-category, same-size duplicate elements using Core duplicate detection.", true),
        new(ModelCheckRuleId.MATERIAL, "MATERIAL", "Material Assignment & Allow-List", "Checks missing material where the parameter exists and checks against allowed list only when supplied (else Not Checked).", true)
    ];

    public static IReadOnlyList<string> AcmvBuiltInCategories { get; } =
    [
        "OST_DuctCurves",
        "OST_FlexDuctCurves",
        "OST_DuctFitting",
        "OST_DuctAccessory",
        "OST_DuctTerminal",
        "OST_PipeCurves",
        "OST_FlexPipeCurves",
        "OST_PipeFitting",
        "OST_PipeAccessory",
        "OST_MechanicalEquipment"
    ];

    public const string ReportOnlyNotice =
        "REPORT ONLY: This tool never edits, moves, or auto-fixes model elements. Only the add-in-owned 3D view (ACMV_ModelCheck) and local review statuses in ProjectInformation Extensible Storage are written.";

    public const string ExclusionBaseNotice =
        "Demolished elements and non-primary design options are skipped by design.";

    public static ModelCheckRuleInfo GetInfo(ModelCheckRuleId id) =>
        AllRules.First(r => r.Id == id);
}

public readonly record struct Vector3Mm(double X, double Y, double Z)
{
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

    public Vector3Mm Negate() => new(-X, -Y, -Z);

    public Vector3Mm Subtract(Vector3Mm other) => new(X - other.X, Y - other.Y, Z - other.Z);

    public Vector3Mm AddScaled(Vector3Mm dir, double scalar) =>
        new(X + dir.X * scalar, Y + dir.Y * scalar, Z + dir.Z * scalar);

    public double Dot(Vector3Mm other) => X * other.X + Y * other.Y + Z * other.Z;

    public Vector3Mm Cross(Vector3Mm other) => new(
        Y * other.Z - Z * other.Y,
        Z * other.X - X * other.Z,
        X * other.Y - Y * other.X);

    public double DistanceTo(Vector3Mm other) => Subtract(other).Length;

    public bool TryNormalize(out Vector3Mm unit)
    {
        var len = Length;
        if (len < 1e-9 || double.IsNaN(len) || double.IsInfinity(len))
        {
            unit = default;
            return false;
        }

        unit = new Vector3Mm(X / len, Y / len, Z / len);
        return true;
    }
}

public sealed record ConnectorSnapshot(
    int ConnectorIndex,
    ConnectorDomainKind Domain,
    ConnectorShapeKind Shape,
    Vector3Mm OriginMm,
    Vector3Mm BasisX,
    Vector3Mm BasisY,
    Vector3Mm BasisZ,
    double? WidthMm,
    double? HeightMm,
    double? RadiusMm,
    bool IsConnected,
    bool IsLogical = false,
    string SystemClassification = "",
    string? ConnectedModelKey = null,
    long? ConnectedElementId = null,
    string? ConnectedCategoryKey = null,
    string? ConnectedSystemClassification = null,
    ConnectorShapeKind ConnectedShape = ConnectorShapeKind.Unknown,
    double? ConnectedWidthMm = null,
    double? ConnectedHeightMm = null,
    double? ConnectedRadiusMm = null)
{
    public double? DiameterMm => RadiusMm.HasValue ? RadiusMm.Value * 2.0 : null;
    public double? ConnectedDiameterMm => ConnectedRadiusMm.HasValue ? ConnectedRadiusMm.Value * 2.0 : null;
}

public sealed record ParameterCheckSnapshot(
    string ParameterName,
    ParameterPresenceKind Presence,
    string FoundOnScope,
    string ValueSummary);

public sealed record PlanViewTagSnapshot(
    long ViewId,
    string ViewName,
    IReadOnlyCollection<string> VisibleElementIdKeys,
    IReadOnlyCollection<string> TaggedElementIdKeys);

public sealed record ModelCheckElementSnapshot(
    long ElementId,
    string UniqueId,
    string ModelKey,
    string ModelDisplayName,
    string CategoryKey,
    string CategoryDisplayName,
    string FamilyName,
    string TypeName,
    string FamilyAndType,
    bool IsInPlaceFamily = false,
    bool IsGenericModel = false,
    bool IsElbow = false,
    bool IsSquareElbow = false,
    string SystemClassification = "",
    string SystemName = "",
    string SizeDisplay = "",
    double? NominalSizeMm = null,
    double? WidthMm = null,
    double? HeightMm = null,
    double? DiameterMm = null,
    ConnectorShapeKind Shape = ConnectorShapeKind.Unknown,
    double? FlowLps = null,
    bool HasLevel = false,
    string LevelName = "Unassigned",
    double? LevelProjectElevationMm = null,
    BoundingBoxMm? BoundingBoxMm = null,
    bool HasInsulation = false,
    double InsulationThicknessMm = 0.0,
    bool HasMaterialParameter = false,
    string MaterialName = "",
    IReadOnlyList<ConnectorSnapshot>? Connectors = null,
    IReadOnlyList<ParameterCheckSnapshot>? RequiredParameters = null);

public sealed record ModelCheckNotCheckedItem(
    ModelCheckNotCheckedReason Reason,
    ModelCheckRuleId? RuleId,
    string ModelName,
    long ElementId,
    string UniqueId,
    string Category,
    string Details);

public sealed record ModelCheckStatusRecord(
    string FindingKey,
    ModelCheckReviewStatus Status,
    string UpdatedBy,
    DateTimeOffset UpdatedAtUtc,
    string Reason,
    string MeasuredSignature);

public sealed class ModelCheckStatusStore
{
    public string SchemaVersion { get; set; } = "1.0";
    public Dictionary<string, ModelCheckStatusRecord> Entries { get; set; } = new(StringComparer.Ordinal);
}

public sealed record ModelCheckFinding(
    string FindingKey,
    string GroupId,
    ModelCheckRuleId RuleId,
    ModelCheckSeverity Severity,
    ModelCheckReviewStatus Status,
    bool StatusResetDueToChange,
    string UpdatedBy,
    DateTimeOffset? UpdatedAtUtc,
    string StatusReason,
    string ModelKey,
    string ModelDisplayName,
    long ElementId,
    string UniqueId,
    long? SecondaryElementId,
    string? SecondaryModelDisplayName,
    string CategoryKey,
    string CategoryDisplayName,
    string FamilyAndType,
    string LevelName,
    string GridLocation,
    string IssueCode,
    string MeasuredValue,
    string MeasuredSignature,
    string Message,
    BoundingBoxMm? RegionBoxMm);

public sealed record ModelCheckGroup(
    string GroupId,
    ModelCheckRuleId RuleId,
    string CategoryDisplayName,
    string FamilyAndType,
    ModelCheckSeverity WorstSeverity,
    int Count,
    IReadOnlyList<ModelCheckFinding> Findings);

public sealed record RuleCoverageRecord(
    ModelCheckRuleId RuleId,
    string RuleCode,
    string RuleName,
    bool Enabled,
    RuleCoverageStatus Status,
    int ElementsInScope,
    int ElementsChecked,
    int ElementsNotChecked,
    int ErrorCount,
    int WarningCount,
    int UncertainCount,
    IReadOnlyList<string> Reasons);

public sealed record ModelCheckCoverageSummary(
    int TotalElementsInScope,
    int EnabledRulesCount,
    int CheckedRulesCount,
    int PartialOrNotCheckedRulesCount,
    int UnloadedLinkCount,
    int ClosedWorksetCount,
    int SkippedDemolishedCount,
    int SkippedNonPrimaryDesignOptionCount,
    bool WasCancelled,
    int ErrorCount,
    int WarningCount,
    int UncertainCount,
    int NotCheckedItemCount,
    IReadOnlyList<RuleCoverageRecord> RuleCoverages,
    IReadOnlyDictionary<ModelCheckNotCheckedReason, int> NotCheckedByReason,
    string Headline)
{
    public bool IsFullCoverage =>
        TotalElementsInScope > 0
        && EnabledRulesCount > 0
        && PartialOrNotCheckedRulesCount == 0
        && NotCheckedItemCount == 0
        && UnloadedLinkCount == 0
        && ClosedWorksetCount == 0
        && !WasCancelled;

    public int TotalIssueCount => ErrorCount + WarningCount + UncertainCount;
}

public sealed record ModelCheckRunOptions(
    IReadOnlySet<ModelCheckRuleId> EnabledRules,
    ModelCheckScopeKind Scope,
    string ScopeDescription,
    ModelCheckConfig Config);

public sealed record ModelCheckInput(
    IReadOnlyList<ModelCheckElementSnapshot> Elements,
    IReadOnlyList<GridLineSnapshot> HostGrids,
    IReadOnlyList<PlanViewTagSnapshot> SelectedPlanViews,
    IReadOnlyList<ModelCheckNotCheckedItem> PreExistingNotChecked,
    int SkippedDemolishedCount = 0,
    int SkippedNonPrimaryDesignOptionCount = 0);

public sealed record ModelCheckReport(
    DateTimeOffset GeneratedAtUtc,
    ModelCheckRunOptions Options,
    ModelCheckCoverageSummary Coverage,
    IReadOnlyList<ModelCheckFinding> Findings,
    IReadOnlyList<ModelCheckGroup> Groups,
    IReadOnlyList<ModelCheckNotCheckedItem> NotCheckedItems);
