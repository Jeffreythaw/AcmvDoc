using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.AutoTag;

namespace AcmvDoc.Revit.Services;

internal sealed record ScannedAutoTagElement(
    AutoTagElementKey Key,
    Element Element,
    AutoTagCategory Category,
    RevitLinkInstance? LinkInstance,
    Transform ModelToHostTransform);

internal sealed record AutoTagViewScan(
    View View,
    AutoTagViewFrame Frame,
    AutoTagBox2D? CropBox2D,
    IReadOnlyList<AutoTagElementInput> AllInputs,
    IReadOnlyDictionary<AutoTagElementKey, ScannedAutoTagElement> ElementsByKey,
    IReadOnlyDictionary<AutoTagElementKey, XYZ> PointAnchorsByKey,
    IReadOnlyList<AutoTagBox2D> ExistingTagBoxes,
    IReadOnlyDictionary<AutoTagCategory, IReadOnlyList<AutoTagTypeOption>> TagTypesByCategory,
    IReadOnlySet<AutoTagElementKey> SelectedHostKeys,
    IReadOnlyList<AutoTagModelSource> Models,
    IReadOnlyList<string> LinkNotes)
{
    public bool HasLinkedAcmvElements => Models.Any(m => !m.IsHost && m.TotalVisibleCount > 0);
}

internal sealed record AutoTagExecutionResult(
    AutoTagRunSummary Summary,
    IReadOnlyList<ElementId> CreatedTagIds);

internal static class AutoTagRevitCategories
{
    public static readonly Dictionary<BuiltInCategory, AutoTagCategory> HostCategoryMap = new()
    {
        [BuiltInCategory.OST_DuctCurves] = AutoTagCategory.Ducts,
        [BuiltInCategory.OST_FlexDuctCurves] = AutoTagCategory.FlexDucts,
        [BuiltInCategory.OST_PipeCurves] = AutoTagCategory.Pipes,
        [BuiltInCategory.OST_FlexPipeCurves] = AutoTagCategory.FlexPipes,
        [BuiltInCategory.OST_DuctTerminal] = AutoTagCategory.AirTerminals,
        [BuiltInCategory.OST_MechanicalEquipment] = AutoTagCategory.MechanicalEquipment,
        [BuiltInCategory.OST_DuctAccessory] = AutoTagCategory.DuctAccessories,
        [BuiltInCategory.OST_PipeAccessory] = AutoTagCategory.PipeAccessories
    };

    public static readonly Dictionary<BuiltInCategory, AutoTagCategory> TagCategoryMap = new()
    {
        [BuiltInCategory.OST_DuctTags] = AutoTagCategory.Ducts,
        [BuiltInCategory.OST_FlexDuctTags] = AutoTagCategory.FlexDucts,
        [BuiltInCategory.OST_PipeTags] = AutoTagCategory.Pipes,
        [BuiltInCategory.OST_FlexPipeTags] = AutoTagCategory.FlexPipes,
        [BuiltInCategory.OST_DuctTerminalTags] = AutoTagCategory.AirTerminals,
        [BuiltInCategory.OST_MechanicalEquipmentTags] = AutoTagCategory.MechanicalEquipment,
        [BuiltInCategory.OST_DuctAccessoryTags] = AutoTagCategory.DuctAccessories,
        [BuiltInCategory.OST_PipeAccessoryTags] = AutoTagCategory.PipeAccessories
    };

    public static readonly BuiltInCategory[] AllHostCategories = [.. HostCategoryMap.Keys];

    public static readonly BuiltInCategory[] AllTagCategories =
        [.. TagCategoryMap.Keys, BuiltInCategory.OST_MultiCategoryTags];
}

internal sealed class AutoTagViewFrame
{
    public XYZ Origin { get; }
    public XYZ Right { get; }
    public XYZ Up { get; }
    public XYZ Normal { get; }

    public AutoTagViewFrame(View view)
    {
        Origin = view.Origin;
        Right = view.RightDirection.Normalize();
        Up = view.UpDirection.Normalize();
        Normal = view.ViewDirection.Normalize();
    }

    public AutoTagPoint2D Project(XYZ point)
    {
        var d = point - Origin;
        return new AutoTagPoint2D(
            d.DotProduct(Right).ToMillimeters(),
            d.DotProduct(Up).ToMillimeters());
    }

    public double DepthFeet(XYZ point) => (point - Origin).DotProduct(Normal);

    public XYZ Unproject(AutoTagPoint2D pt, double depthFeet) =>
        Origin
        + Right.Multiply(pt.UMm.FromMillimeters())
        + Up.Multiply(pt.VMm.FromMillimeters())
        + Normal.Multiply(depthFeet);

    public AutoTagBox2D? ProjectBoundingBox(BoundingBoxXYZ? bbox, Transform? modelToHostTransform = null)
    {
        if (bbox is null)
            return null;

        var boxTf = bbox.Transform ?? Transform.Identity;
        var totalTf = modelToHostTransform is null || modelToHostTransform.IsIdentity
            ? boxTf
            : modelToHostTransform.Multiply(boxTf);

        var min = bbox.Min;
        var max = bbox.Max;
        var minU = double.PositiveInfinity;
        var minV = double.PositiveInfinity;
        var maxU = double.NegativeInfinity;
        var maxV = double.NegativeInfinity;

        for (var ix = 0; ix < 2; ix++)
        for (var iy = 0; iy < 2; iy++)
        for (var iz = 0; iz < 2; iz++)
        {
            var corner = new XYZ(
                ix == 0 ? min.X : max.X,
                iy == 0 ? min.Y : max.Y,
                iz == 0 ? min.Z : max.Z);
            var world = totalTf.OfPoint(corner);
            var p2 = Project(world);
            if (p2.UMm < minU) minU = p2.UMm;
            if (p2.UMm > maxU) maxU = p2.UMm;
            if (p2.VMm < minV) minV = p2.VMm;
            if (p2.VMm > maxV) maxV = p2.VMm;
        }

        if (double.IsInfinity(minU) || double.IsInfinity(maxU))
            return null;

        return new AutoTagBox2D(minU, minV, maxU, maxV);
    }
}
