namespace AcmvDoc.Core.AutoTag;

public enum AutoTagCategory
{
    Ducts = 0,
    FlexDucts = 1,
    Pipes = 2,
    FlexPipes = 3,
    AirTerminals = 4,
    MechanicalEquipment = 5,
    DuctAccessories = 6,
    PipeAccessories = 7
}

/// <summary>
/// Stable key identifying an element across the host model and every RevitLinkInstance.
/// Host elements use <see cref="HostLinkInstanceId"/> (0); linked elements use the host RevitLinkInstance Id.
/// Two instances of the same linked file get distinct keys because their LinkInstanceId differs.
/// </summary>
public readonly record struct AutoTagElementKey(long LinkInstanceId, long ElementId) : IComparable<AutoTagElementKey>
{
    public const long HostLinkInstanceId = 0;

    public bool IsHost => LinkInstanceId == HostLinkInstanceId;

    public static AutoTagElementKey Host(long elementId) => new(HostLinkInstanceId, elementId);

    public static AutoTagElementKey Linked(long linkInstanceId, long linkedElementId) =>
        new(linkInstanceId, linkedElementId);

    public int CompareTo(AutoTagElementKey other)
    {
        var cmp = LinkInstanceId.CompareTo(other.LinkInstanceId);
        return cmp != 0 ? cmp : ElementId.CompareTo(other.ElementId);
    }

    public override string ToString() => IsHost ? $"Host:{ElementId}" : $"Link({LinkInstanceId}):{ElementId}";
}

public sealed record AutoTagModelSource(
    long LinkInstanceId,
    string DisplayName,
    int UntaggedCount,
    int TotalVisibleCount,
    bool IsHost)
{
    public bool DefaultChecked => UntaggedCount > 0;
}

public sealed record AutoTagCategoryInfo(
    AutoTagCategory Category,
    string Key,
    string DisplayName,
    bool DefaultEnabled,
    bool IsLinearRun,
    bool IsLinearCurve,
    string BlankParameterHint);

public static class AutoTagCatalog
{
    public const string NoTagLoadedMessage = "No tag loaded. Insert > Load Family > Annotations";

    public static IReadOnlyList<AutoTagCategoryInfo> All { get; } =
    [
        new(AutoTagCategory.Ducts, "Ducts", "Ducts", DefaultEnabled: true, IsLinearRun: true, IsLinearCurve: true,
            BlankParameterHint: "Size / System Abbreviation / Flow (Mechanical or Dimensions parameters)"),
        new(AutoTagCategory.FlexDucts, "FlexDucts", "Flex ducts", DefaultEnabled: true, IsLinearRun: false, IsLinearCurve: true,
            BlankParameterHint: "Size / System Abbreviation / Flow (Mechanical or Dimensions parameters)"),
        new(AutoTagCategory.Pipes, "Pipes", "Pipes", DefaultEnabled: true, IsLinearRun: true, IsLinearCurve: true,
            BlankParameterHint: "Size / System Abbreviation / Slope (Mechanical or Dimensions parameters)"),
        new(AutoTagCategory.FlexPipes, "FlexPipes", "Flex pipes", DefaultEnabled: true, IsLinearRun: false, IsLinearCurve: true,
            BlankParameterHint: "Size / System Abbreviation (Mechanical or Dimensions parameters)"),
        new(AutoTagCategory.AirTerminals, "AirTerminals", "Air terminals", DefaultEnabled: true, IsLinearRun: false, IsLinearCurve: false,
            BlankParameterHint: "Mark / Type Mark / Flow (Identity Data or Mechanical parameters)"),
        new(AutoTagCategory.MechanicalEquipment, "MechanicalEquipment", "Mechanical equipment", DefaultEnabled: true, IsLinearRun: false, IsLinearCurve: false,
            BlankParameterHint: "Mark / Type Mark (Identity Data parameters)"),
        new(AutoTagCategory.DuctAccessories, "DuctAccessories", "Duct accessories", DefaultEnabled: false, IsLinearRun: false, IsLinearCurve: false,
            BlankParameterHint: "Mark / Type Mark / Size (Identity Data or Dimensions parameters)"),
        new(AutoTagCategory.PipeAccessories, "PipeAccessories", "Pipe accessories", DefaultEnabled: false, IsLinearRun: false, IsLinearCurve: false,
            BlankParameterHint: "Mark / Type Mark / Size (Identity Data or Dimensions parameters)")
    ];

    public static AutoTagCategoryInfo Get(AutoTagCategory category) =>
        All.First(c => c.Category == category);
}

public sealed record AutoTagTypeOption(
    long SymbolId,
    string Key,
    string DisplayName,
    bool IsMultiCategory,
    int ProjectUsageCount);

public sealed record AutoTagCategoryRowState(
    AutoTagCategoryInfo Info,
    int UntaggedCountAll,
    int UntaggedCountSelected,
    IReadOnlyList<AutoTagTypeOption> AvailableTagTypes,
    int InitialSelectedTagTypeIndex,
    bool InitialChecked,
    IReadOnlyDictionary<long, int>? UntaggedCountByModel = null)
{
    public bool HasTagLoaded => AvailableTagTypes.Count > 0;

    public int CountForModels(IReadOnlyCollection<long> selectedModelIds)
    {
        if (UntaggedCountByModel is null || UntaggedCountByModel.Count == 0)
            return selectedModelIds.Count == 0 ? 0 : UntaggedCountAll;

        var total = 0;
        foreach (var modelId in selectedModelIds)
        {
            if (UntaggedCountByModel.TryGetValue(modelId, out var c))
                total += c;
        }
        return total;
    }
}

public sealed record AutoTagCategoryChoice(
    AutoTagCategory Category,
    long SymbolId,
    string TagTypeKey);

public sealed record AutoTagPoint2D(double UMm, double VMm)
{
    public double DistanceTo(AutoTagPoint2D other)
    {
        var du = other.UMm - UMm;
        var dv = other.VMm - VMm;
        return Math.Sqrt(du * du + dv * dv);
    }
}

public sealed record AutoTagBox2D(double MinUMm, double MinVMm, double MaxUMm, double MaxVMm)
{
    public double WidthMm => Math.Max(0, MaxUMm - MinUMm);
    public double HeightMm => Math.Max(0, MaxVMm - MinVMm);
    public AutoTagPoint2D Center => new((MinUMm + MaxUMm) * 0.5, (MinVMm + MaxVMm) * 0.5);

    public static AutoTagBox2D FromCenterSize(AutoTagPoint2D center, double widthMm, double heightMm)
    {
        var hw = Math.Max(0, widthMm) * 0.5;
        var hh = Math.Max(0, heightMm) * 0.5;
        return new AutoTagBox2D(center.UMm - hw, center.VMm - hh, center.UMm + hw, center.VMm + hh);
    }

    public AutoTagBox2D Inflated(double marginMm) =>
        new(MinUMm - marginMm, MinVMm - marginMm, MaxUMm + marginMm, MaxVMm + marginMm);

    public bool ContainsPoint(AutoTagPoint2D pt, double toleranceMm = 1e-3) =>
        pt.UMm >= MinUMm - toleranceMm && pt.UMm <= MaxUMm + toleranceMm
        && pt.VMm >= MinVMm - toleranceMm && pt.VMm <= MaxVMm + toleranceMm;

    public bool ContainsBox(AutoTagBox2D inner, double toleranceMm = 1e-3) =>
        inner.MinUMm >= MinUMm - toleranceMm && inner.MaxUMm <= MaxUMm + toleranceMm
        && inner.MinVMm >= MinVMm - toleranceMm && inner.MaxVMm <= MaxVMm + toleranceMm;

    public bool Intersects(AutoTagBox2D other, double toleranceMm = 1e-3) =>
        MinUMm < other.MaxUMm - toleranceMm
        && MaxUMm > other.MinUMm + toleranceMm
        && MinVMm < other.MaxVMm - toleranceMm
        && MaxVMm > other.MinVMm + toleranceMm;

    public double IntersectionArea(AutoTagBox2D other)
    {
        var du = Math.Min(MaxUMm, other.MaxUMm) - Math.Max(MinUMm, other.MinUMm);
        var dv = Math.Min(MaxVMm, other.MaxVMm) - Math.Max(MinVMm, other.MinVMm);
        return du > 0 && dv > 0 ? du * dv : 0;
    }

    public double AreaOutside(AutoTagBox2D container)
    {
        var total = WidthMm * HeightMm;
        if (total <= 0)
            return 0;
        return Math.Max(0, total - IntersectionArea(container));
    }
}

public enum AutoTagSkipReason
{
    AlreadyTagged = 0,
    Short = 1,
    Vertical = 2,
    SameRun = 3
}

public sealed record AutoTagElementInput(
    AutoTagElementKey Key,
    AutoTagCategory Category,
    bool AlreadyTagged,
    IReadOnlyList<AutoTagPoint2D> ExistingTagPositions,
    bool IsLinear,
    AutoTagPoint2D Start2D,
    AutoTagPoint2D End2D,
    double Length3DMm,
    double ElementHalfThicknessMm,
    string SizeKey,
    string SystemKey,
    IReadOnlyList<AutoTagElementKey> InlineNeighborKeys)
{
    public long ElementId => Key.ElementId;
    public long LinkInstanceId => Key.LinkInstanceId;
}

public sealed record AutoTagTarget(
    AutoTagElementKey Key,
    AutoTagCategory Category,
    AutoTagPoint2D Anchor2D,
    double NormalizedParameter,
    AutoTagPoint2D Tangent2D,
    bool PreferModelOrientation,
    double ElementHalfThicknessMm)
{
    public long ElementId => Key.ElementId;
    public long LinkInstanceId => Key.LinkInstanceId;
}

public sealed record AutoTagPlanResult(
    IReadOnlyList<AutoTagTarget> Targets,
    IReadOnlyDictionary<AutoTagSkipReason, int> SkippedCounts);

public sealed record ExistingTagMeasurement(
    long TypeId,
    bool HasLeader,
    AutoTagPoint2D? HeadPosition2D,
    AutoTagBox2D? FullBoundingBox2D);
