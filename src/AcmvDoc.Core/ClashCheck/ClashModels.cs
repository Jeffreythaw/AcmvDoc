using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.ClashCheck;

public enum ClashScopeKind
{
    WholeModel = 0,
    ActiveView = 1,
    Levels = 2
}

public enum ClashResultKind
{
    Confirmed = 0,
    Clearance = 1,
    Uncertain = 2,
    NotChecked = 3
}

public enum ClashReviewStatus
{
    New = 0,
    Reviewed = 1,
    Accepted = 2
}

public enum NotCheckedReason
{
    LinkUnloaded = 0,
    WorksetClosed = 1,
    NoSolidGeometry = 2,
    CadImport = 3,
    CancelledByUser = 4,
    GeometryError = 5,
    NestedLink = 6,
    NothingToCompare = 7,
    MisalignedLink = 8
}

public enum LinkAlignmentStatus
{
    Aligned = 0,
    Misaligned = 1,
    CannotVerify = 2,
    Unloaded = 3
}

public enum GeometryCheckMode
{
    SolidVerified = 0,
    BoundingBoxOnly = 1,
    NoSolid = 2
}

public static class ClashCategoryCatalog
{
    public sealed record CategoryOption(string Key, string DisplayName, IReadOnlyList<string> BuiltInCategories, bool DefaultSelected);

    public static IReadOnlyList<CategoryOption> AcmvSideOptions { get; } =
    [
        new("Duct", "Ducts", ["OST_DuctCurves"], true),
        new("DuctFittingAccessory", "Duct Fittings & Accessories", ["OST_DuctFitting", "OST_DuctAccessory"], true),
        new("AirTerminal", "Air Terminals", ["OST_DuctTerminal"], true),
        new("FlexDuct", "Flex Ducts", ["OST_FlexDuctCurves"], true),
        new("AcmvPipe", "Pipes (ACMV)", ["OST_PipeCurves", "OST_FlexPipeCurves"], true),
        new("AcmvPipeFittingAccessory", "Pipe Fittings & Accessories", ["OST_PipeFitting", "OST_PipeAccessory"], true),
        new("MechanicalEquipment", "Mechanical Equipment", ["OST_MechanicalEquipment"], true)
    ];

    public static IReadOnlyList<CategoryOption> TargetSideOptions { get; } =
    [
        new("StructuralFraming", "Structural Framing", ["OST_StructuralFraming"], true),
        new("Column", "Columns (Structural & Architectural)", ["OST_StructuralColumns", "OST_Columns"], true),
        new("Floor", "Floors", ["OST_Floors"], true),
        new("Wall", "Walls", ["OST_Walls"], true),
        new("Ceiling", "Ceilings", ["OST_Ceilings"], true),
        new("Sprinkler", "Sprinklers", ["OST_Sprinklers"], true),
        new("CableTray", "Cable Trays & Fittings", ["OST_CableTray", "OST_CableTrayFitting"], true),
        new("Conduit", "Conduits & Fittings", ["OST_Conduit", "OST_ConduitFitting"], true),
        new("OtherPipe", "Other Pipes & Fittings", ["OST_PipeCurves", "OST_PipeFitting", "OST_PipeAccessory", "OST_FlexPipeCurves"], true),
        new("OtherDuct", "Other Ducts & Fittings", ["OST_DuctCurves", "OST_DuctFitting", "OST_DuctAccessory", "OST_FlexDuctCurves"], true),
        new("OtherEquipment", "Mechanical Equipment", ["OST_MechanicalEquipment"], true),
        new("Electrical", "Electrical Equipment & Lighting", ["OST_ElectricalEquipment", "OST_LightingFixtures"], true),
        new("RoofStair", "Roofs & Stairs", ["OST_Roofs", "OST_Stairs"], true),
        new("GenericModel", "Generic Models (category uncertain)", ["OST_GenericModel"], true)
    ];

    public const string ExclusionNotice =
        "Not reported: air terminal against ceiling (they are meant to meet), elements connected to each other, clearance (not overlap) between parts joined through the same duct, pipe or fitting, demolished elements, and non-primary design options. Gaps to curved surfaces are measured on a triangulated surface and can differ by a few mm.";

    public const string ModelLimitationNotice =
        "LIMITATION: This tool checks only geometry modeled in Revit. Unmodeled items (hangers, supports, brackets, access clearances, flanges, late design revisions, or site as-built deviations) are unknown to this tool and must still be verified during coordination and on site.";
}

public sealed record BoundingBoxMm(
    double MinX,
    double MinY,
    double MinZ,
    double MaxX,
    double MaxY,
    double MaxZ)
{
    public double CenterX => (MinX + MaxX) * 0.5;
    public double CenterY => (MinY + MaxY) * 0.5;
    public double CenterZ => (MinZ + MaxZ) * 0.5;
    public double SizeX => Math.Max(0, MaxX - MinX);
    public double SizeY => Math.Max(0, MaxY - MinY);
    public double SizeZ => Math.Max(0, MaxZ - MinZ);

    public BoundingBoxMm Expand(double marginMm)
    {
        var m = Math.Max(0, marginMm);
        return new BoundingBoxMm(MinX - m, MinY - m, MinZ - m, MaxX + m, MaxY + m, MaxZ + m);
    }

    public bool Intersects(BoundingBoxMm other) =>
        MinX <= other.MaxX && MaxX >= other.MinX
        && MinY <= other.MaxY && MaxY >= other.MinY
        && MinZ <= other.MaxZ && MaxZ >= other.MinZ;

    public double DistanceTo(BoundingBoxMm other)
    {
        var dx = Math.Max(0, Math.Max(MinX - other.MaxX, other.MinX - MaxX));
        var dy = Math.Max(0, Math.Max(MinY - other.MaxY, other.MinY - MaxY));
        var dz = Math.Max(0, Math.Max(MinZ - other.MaxZ, other.MinZ - MaxZ));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    public BoundingBoxMm? IntersectBox(BoundingBoxMm other)
    {
        if (!Intersects(other))
            return null;

        return new BoundingBoxMm(
            Math.Max(MinX, other.MinX),
            Math.Max(MinY, other.MinY),
            Math.Max(MinZ, other.MinZ),
            Math.Min(MaxX, other.MaxX),
            Math.Min(MaxY, other.MaxY),
            Math.Min(MaxZ, other.MaxZ));
    }

    public BoundingBoxMm Union(BoundingBoxMm other) =>
        new(
            Math.Min(MinX, other.MinX),
            Math.Min(MinY, other.MinY),
            Math.Min(MinZ, other.MinZ),
            Math.Max(MaxX, other.MaxX),
            Math.Max(MaxY, other.MaxY),
            Math.Max(MaxZ, other.MaxZ));

    public double CenterDistanceTo(BoundingBoxMm other)
    {
        var dx = CenterX - other.CenterX;
        var dy = CenterY - other.CenterY;
        var dz = CenterZ - other.CenterZ;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

public sealed record GridLineSnapshot(
    string Name,
    double StartXMm,
    double StartYMm,
    double EndXMm,
    double EndYMm);

public sealed record LevelSnapshot(
    string Name,
    double ElevationMm);

public static class LevelScope
{
    public static (double Bottom, double Top)[] Bands(IReadOnlyList<LevelSnapshot> levels, ISet<string> selected)
    {
        var heights = levels.Select(l => l.ElevationMm).Distinct().Order().ToArray();
        return levels.Where(l => selected.Contains(l.Name))
            .Select(l => (l.ElevationMm, heights.FirstOrDefault(h => h > l.ElevationMm, double.PositiveInfinity)))
            .ToArray();
    }

    // Keep unknown bounds so the geometry checks can report missing data.
    public static bool Intersects((double Bottom, double Top)[] bands, BoundingBoxMm? box) =>
        box is null || bands.Length == 0 || bands.Any(b => box.MaxZ >= b.Bottom && box.MinZ <= b.Top);
}

public sealed record WorksetSnapshot(
    int WorksetId,
    string Name,
    bool IsOpen,
    string ModelName);

public sealed record LinkModelSnapshot(
    long LinkInstanceId,
    string LinkUniqueId,
    string LinkName,
    string FileName,
    DateTimeOffset? LastModifiedUtc,
    bool IsLoaded,
    IReadOnlyList<GridLineSnapshot> Grids,
    IReadOnlyList<LevelSnapshot> Levels,
    IReadOnlyList<WorksetSnapshot> Worksets,
    IReadOnlyList<string>? NestedLinkNames = null);

public sealed record ClashElementSnapshot(
    long ElementId,
    string UniqueId,
    string ModelKey,
    string ModelDisplayName,
    string CategoryKey,
    string CategoryDisplayName,
    string FamilyAndType,
    string SystemName,
    string LevelName,
    string SizeDisplay,
    double? NominalSizeMm,
    BoundingBoxMm? BoundingBoxMm,
    bool HasSolid,
    bool IsCadImport = false,
    bool IsGenericModel = false,
    bool IsInsulationElement = false,
    long? InsulationHostElementId = null,
    string? InsulationHostUniqueId = null,
    bool HasModeledInsulation = false,
    double ModeledInsulationThicknessMm = 0.0,
    bool ExpectsInsulation = false,
    bool IsPipeCategory = false,
    bool IsDuctCategory = false,
    IReadOnlyCollection<string>? ConnectedElementKeys = null,
    IReadOnlyCollection<string>? JoiningElementKeys = null,
    string SystemClassification = "",
    string SystemAbbreviation = "",
    bool ClearedByBounds = false);

public sealed record PairGeometryMeasurement(
    GeometryCheckMode Mode,
    bool IsIntersecting,
    double PenetrationMm,
    double SurfaceGapMm,
    BoundingBoxMm? ClashRegionMm,
    string? Notes = null);

public sealed record LinkConfirmationInfo(
    string LinkUniqueId,
    string LinkName,
    string FileName,
    DateTimeOffset? LastModifiedUtc,
    bool IsLoaded);

public sealed record LinkAlignmentResult(
    string LinkUniqueId,
    string LinkName,
    string FileName,
    LinkAlignmentStatus Status,
    int MatchedGridCount,
    int MatchedLevelCount,
    double MaxGridOffsetMm,
    double MaxLevelOffsetMm,
    string Details);

public sealed record ClashPreCheckWarning(
    string Code,
    bool IsBlocking,
    string ModelName,
    string Details);

public sealed record ClashPreCheckReport(
    IReadOnlyList<LinkConfirmationInfo> Links,
    IReadOnlyList<LinkAlignmentResult> LinkAlignments,
    IReadOnlyList<ClashPreCheckWarning> Warnings,
    IReadOnlyList<NotCheckedItem> PreCheckNotCheckedItems,
    HashSet<string> MisalignedLinkKeys)
{
    public bool HasMisalignedLinks => MisalignedLinkKeys.Count > 0;
    public bool HasBlockingIssues => Warnings.Any(w => w.IsBlocking);
    public int UnloadedLinkCount => PreCheckNotCheckedItems.Count(i => i.Reason == NotCheckedReason.LinkUnloaded);
    public int ClosedWorksetCount => PreCheckNotCheckedItems.Count(i => i.Reason == NotCheckedReason.WorksetClosed);
}

public sealed record NotCheckedItem(
    NotCheckedReason Reason,
    string ModelName,
    long ElementId,
    string UniqueId,
    string Category,
    string Details);

public sealed record ClashElementGeometryRef(
    string ModelKey,
    string UniqueId,
    string SizeDisplay,
    BoundingBoxMm BoundsMm);

public sealed record ClashGeometrySnapshot(
    ClashElementGeometryRef First,
    ClashElementGeometryRef Second);

public sealed record ClashStatusRecord(
    string ClashKey,
    [property: System.Text.Json.Serialization.JsonRequired] ClashReviewStatus Status,
    [property: System.Text.Json.Serialization.JsonRequired] string UpdatedBy,
    [property: System.Text.Json.Serialization.JsonRequired] DateTimeOffset UpdatedAtUtc,
    [property: System.Text.Json.Serialization.JsonRequired] string Reason,
    ClashGeometrySnapshot Geometry);

public sealed class ClashStatusStore
{
    public string SchemaVersion { get; set; } = "1.0";
    [System.Text.Json.Serialization.JsonRequired]
    public Dictionary<string, ClashStatusRecord> Entries { get; set; } = new(StringComparer.Ordinal);
}

public sealed record ClashFinding(
    string ClashKey,
    string GroupId,
    ClashResultKind ResultKind,
    ClashReviewStatus Status,
    bool StatusResetDueToChange,
    string UpdatedBy,
    DateTimeOffset? UpdatedAtUtc,
    string StatusReason,
    string LevelName,
    string GridLocation,
    ClashElementSnapshot ElementA,
    ClashElementSnapshot ElementB,
    double PenetrationMm,
    double SurfaceGapMm,
    double RequiredClearanceMm,
    double ClearanceShortfallMm,
    BoundingBoxMm ClashBoxMm,
    bool IsAssumedInsulation,
    bool IsGenericModelInvolved,
    bool IsFromMisalignedLink,
    bool IsBoxOnly,
    string Notes,
    ClashGeometrySnapshot GeometrySnapshot);

public sealed record ClashDuplicateFinding(
    string DuplicateKey,
    string LevelName,
    string GridLocation,
    string CategoryDisplayName,
    string SizeDisplay,
    ClashElementSnapshot ElementA,
    ClashElementSnapshot ElementB,
    double CenterOffsetMm,
    BoundingBoxMm RegionBoxMm,
    string Details);

public sealed record ClashGroup(
    string GroupId,
    string LevelName,
    string GridLocation,
    string CauseSummary,
    ClashResultKind WorstResultKind,
    IReadOnlyList<ClashFinding> Findings);

public sealed record ClashCoverageSummary(
    int TotalElementsInScope,
    int CheckedElementsCount,
    int NotCheckedElementsCount,
    int UnloadedLinkCount,
    int ClosedWorksetCount,
    bool WasCancelled,
    int ConfirmedCount,
    int ClearanceCount,
    int UncertainCount,
    int DuplicateCount,
    IReadOnlyDictionary<NotCheckedReason, int> NotCheckedByReason,
    string Headline)
{
    public bool IsFullCoverage =>
        NotCheckedByReason.Count == 0
        && !WasCancelled;

    public int TotalIssueCount => ConfirmedCount + ClearanceCount + UncertainCount;
}

public sealed record ClashRunOptions(
    double ClearanceMm,
    bool ContinueOnMisalignedLinks,
    ClashScopeKind Scope,
    string ScopeDescription,
    ClashCheckConfig Config);

public sealed record ClashCheckReport(
    DateTimeOffset GeneratedAtUtc,
    ClashRunOptions Options,
    ClashPreCheckReport PreCheck,
    ClashCoverageSummary Coverage,
    IReadOnlyList<ClashFinding> Findings,
    IReadOnlyList<ClashGroup> Groups,
    IReadOnlyList<ClashDuplicateFinding> Duplicates,
    IReadOnlyList<NotCheckedItem> NotCheckedItems,
    bool BlockedByMisalignedLinks,
    int ExcludedSideACount = 0,
    int BoundsOnlyCount = 0);
