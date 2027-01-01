using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.AutoTag;

namespace AcmvDoc.Revit.Services;

/// <summary>
/// Extracts pure Core Auto Tag inputs (transformed 2D curves, inline neighbors through fittings,
/// size/system keys, point anchors) and loaded tag FamilySymbols from Revit documents.
/// </summary>
internal static class AutoTagElementExtractor
{
    public static (int VisibleCount, int UntaggedCount) BuildElementInputs(
        List<(AutoTagElementKey Key, Element Elem, AutoTagCategory Cat)> localElements,
        Dictionary<long, AutoTagCategory> localCategoryById,
        long linkInstanceId,
        Transform modelToHostTransform,
        View? hostViewForBbox,
        AutoTagViewFrame frame,
        AutoTagBox2D? cropBox2D,
        Dictionary<AutoTagElementKey, List<AutoTagPoint2D>> existingTagPositionsByKey,
        List<AutoTagElementInput> inputs,
        Dictionary<AutoTagElementKey, XYZ> pointAnchorsByKey)
    {
        var visibleCount = 0;
        var untaggedCount = 0;
        var scaleFactor = modelToHostTransform.IsIdentity ? 1.0 : modelToHostTransform.BasisX.GetLength();
        if (scaleFactor <= 1e-6)
            scaleFactor = 1.0;

        foreach (var (key, elem, cat) in localElements)
        {
            var info = AutoTagCatalog.Get(cat);
            var alreadyTagged = existingTagPositionsByKey.TryGetValue(key, out var tagPositions);
            IReadOnlyList<AutoTagPoint2D> existingPos =
                tagPositions ?? (IReadOnlyList<AutoTagPoint2D>)Array.Empty<AutoTagPoint2D>();

            if (info.IsLinearCurve && elem.Location is LocationCurve { Curve: { } curve })
            {
                var p0 = modelToHostTransform.OfPoint(curve.GetEndPoint(0));
                var p1 = modelToHostTransform.OfPoint(curve.GetEndPoint(1));
                var len3DMm = (curve.Length * scaleFactor).ToMillimeters();
                var start2D = frame.Project(p0);
                var end2D = frame.Project(p1);
                var sizeKey = ReadSizeKey(elem);
                var systemKey = ReadSystemKey(elem);
                var halfThickMm = ReadCurveHalfThicknessMm(elem, hostViewForBbox, modelToHostTransform, frame, scaleFactor);
                IReadOnlyList<AutoTagElementKey> neighbors = info.IsLinearRun
                    ? FindInlineNeighbors(elem, cat, linkInstanceId, localCategoryById, modelToHostTransform)
                    : Array.Empty<AutoTagElementKey>();

                inputs.Add(new AutoTagElementInput(
                    Key: key,
                    Category: cat,
                    AlreadyTagged: alreadyTagged,
                    ExistingTagPositions: existingPos,
                    IsLinear: true,
                    Start2D: start2D,
                    End2D: end2D,
                    Length3DMm: len3DMm,
                    ElementHalfThicknessMm: halfThickMm,
                    SizeKey: sizeKey,
                    SystemKey: systemKey,
                    InlineNeighborKeys: neighbors));

                visibleCount++;
                if (!alreadyTagged) untaggedCount++;
            }
            else
            {
                var anchor3D = ResolvePointAnchor3D(elem, hostViewForBbox, modelToHostTransform, frame, cropBox2D, out var halfThickMm);
                if (anchor3D is null)
                    continue;

                pointAnchorsByKey[key] = anchor3D;
                var anchor2D = frame.Project(anchor3D);

                inputs.Add(new AutoTagElementInput(
                    Key: key,
                    Category: cat,
                    AlreadyTagged: alreadyTagged,
                    ExistingTagPositions: existingPos,
                    IsLinear: false,
                    Start2D: anchor2D,
                    End2D: anchor2D,
                    Length3DMm: 0,
                    ElementHalfThicknessMm: halfThickMm,
                    SizeKey: string.Empty,
                    SystemKey: string.Empty,
                    InlineNeighborKeys: Array.Empty<AutoTagElementKey>()));

                visibleCount++;
                if (!alreadyTagged) untaggedCount++;
            }
        }

        return (visibleCount, untaggedCount);
    }

    public static Dictionary<AutoTagCategory, IReadOnlyList<AutoTagTypeOption>> CollectLoadedTagTypes(Document doc)
    {
        var usageCounts = new Dictionary<(AutoTagCategory Category, long SymbolId), int>();
        var linkDocCache = new Dictionary<long, Document?>();

        var projectTags = doc.CollectElements()
            .OfClass<IndependentTag>()
            .ToElements()
            .OfType<IndependentTag>();

        foreach (var tag in projectTags)
        {
            var symId = tag.GetTypeId();
            if (symId == ElementId.InvalidElementId || tag.Category is null)
                continue;

            var tagBic = tag.Category.BuiltInCategory;
            if (AutoTagRevitCategories.TagCategoryMap.TryGetValue(tagBic, out var directCat))
            {
                var key = (directCat, symId.Value);
                usageCounts[key] = usageCounts.GetValueOrDefault(key) + 1;
            }
            else if (tagBic == BuiltInCategory.OST_MultiCategoryTags)
            {
                try
                {
                    var tagged = tag.GetTaggedElementIds();
                    if (tagged is null)
                        continue;

                    foreach (var lid in tagged)
                    {
                        Element? taggedElem = null;
                        if (lid.HostElementId != ElementId.InvalidElementId)
                        {
                            taggedElem = lid.HostElementId.ToElementOrDefault<Element>(doc);
                        }
                        else if (lid.LinkInstanceId != ElementId.InvalidElementId
                                 && lid.LinkedElementId != ElementId.InvalidElementId)
                        {
                            if (!linkDocCache.TryGetValue(lid.LinkInstanceId.Value, out var linkDoc))
                            {
                                var linkInst = lid.LinkInstanceId.ToElementOrDefault<RevitLinkInstance>(doc);
                                linkDoc = linkInst?.GetLinkDocument();
                                linkDocCache[lid.LinkInstanceId.Value] = linkDoc;
                            }

                            if (linkDoc is not null)
                                taggedElem = lid.LinkedElementId.ToElementOrDefault<Element>(linkDoc);
                        }

                        if (taggedElem?.Category is null)
                            continue;

                        if (AutoTagRevitCategories.HostCategoryMap.TryGetValue(taggedElem.Category.BuiltInCategory, out var hostCat))
                        {
                            var key = (hostCat, symId.Value);
                            usageCounts[key] = usageCounts.GetValueOrDefault(key) + 1;
                        }
                    }
                }
                catch (Exception)
                {
                    // Ignore unreadable project tag references during usage counting.
                }
            }
        }

        var loadedSymbols = doc.CollectElements()
            .OfCategories(AutoTagRevitCategories.AllTagCategories)
            .Types()
            .ToElements()
            .OfType<FamilySymbol>()
            .ToList();

        var specificByCat = new Dictionary<AutoTagCategory, List<FamilySymbol>>();
        foreach (var info in AutoTagCatalog.All)
            specificByCat[info.Category] = [];

        var multiCatSymbols = new List<FamilySymbol>();

        foreach (var sym in loadedSymbols)
        {
            if (sym.Category is null)
                continue;

            var bic = sym.Category.BuiltInCategory;
            if (bic == BuiltInCategory.OST_MultiCategoryTags)
                multiCatSymbols.Add(sym);
            else if (AutoTagRevitCategories.TagCategoryMap.TryGetValue(bic, out var cat))
                specificByCat[cat].Add(sym);
        }

        var result = new Dictionary<AutoTagCategory, IReadOnlyList<AutoTagTypeOption>>();
        foreach (var info in AutoTagCatalog.All)
        {
            var options = new List<AutoTagTypeOption>();

            foreach (var sym in specificByCat[info.Category])
            {
                var key = $"{sym.FamilyName}:{sym.Name}";
                var label = BuildSymbolDisplayName(sym, isMultiCategory: false);
                var count = usageCounts.GetValueOrDefault((info.Category, sym.Id.Value));
                options.Add(new AutoTagTypeOption(sym.Id.Value, key, label, IsMultiCategory: false, ProjectUsageCount: count));
            }

            foreach (var sym in multiCatSymbols)
            {
                var key = $"{sym.FamilyName}:{sym.Name}";
                var label = BuildSymbolDisplayName(sym, isMultiCategory: true);
                var count = usageCounts.GetValueOrDefault((info.Category, sym.Id.Value));
                options.Add(new AutoTagTypeOption(sym.Id.Value, key, label, IsMultiCategory: true, ProjectUsageCount: count));
            }

            result[info.Category] = AutoTagTypeSelector.SortOptions(options);
        }

        return result;
    }

    private static string BuildSymbolDisplayName(FamilySymbol sym, bool isMultiCategory)
    {
        var baseName = string.Equals(sym.FamilyName, sym.Name, StringComparison.OrdinalIgnoreCase)
            ? sym.Name
            : $"{sym.FamilyName} : {sym.Name}";
        return isMultiCategory ? $"[Multi-Category] {baseName}" : baseName;
    }

    private static IReadOnlyList<AutoTagElementKey> FindInlineNeighbors(
        Element elem,
        AutoTagCategory category,
        long linkInstanceId,
        Dictionary<long, AutoTagCategory> visibleCategoryById,
        Transform modelToHostTransform)
    {
        if (elem is not MEPCurve curve || curve.ConnectorManager?.Connectors is null)
            return Array.Empty<AutoTagElementKey>();

        var fittingBic = category == AutoTagCategory.Ducts
            ? BuiltInCategory.OST_DuctFitting
            : BuiltInCategory.OST_PipeFitting;

        var neighbors = new HashSet<AutoTagElementKey>();

        foreach (Connector conn in curve.ConnectorManager.Connectors)
        {
            if (!conn.IsPhysical() || !conn.IsConnected || conn.Domain is not (Domain.DomainHvac or Domain.DomainPiping))
                continue;

            foreach (Connector other in conn.AllRefs)
            {
                var owner = other.Owner;
                if (owner is null || owner.Id == elem.Id || owner.Category is null)
                    continue;

                if (visibleCategoryById.TryGetValue(owner.Id.Value, out var otherCat) && otherCat == category)
                {
                    neighbors.Add(new AutoTagElementKey(linkInstanceId, owner.Id.Value));
                    continue;
                }

                if (owner.Category.BuiltInCategory == fittingBic && owner is FamilyInstance fitting)
                {
                    AddNeighborsThroughFitting(
                        elem.Id.Value, other, fitting, category, linkInstanceId,
                        visibleCategoryById, modelToHostTransform, neighbors);
                }
            }
        }

        return neighbors.ToList();
    }

    private static void AddNeighborsThroughFitting(
        long sourceId,
        Connector entryConnectorOnFitting,
        FamilyInstance fitting,
        AutoTagCategory expectedCategory,
        long linkInstanceId,
        Dictionary<long, AutoTagCategory> visibleCategoryById,
        Transform modelToHostTransform,
        HashSet<AutoTagElementKey> neighbors)
    {
        var cm = fitting.MEPModel?.ConnectorManager;
        if (cm?.Connectors is null)
            return;

        var physical = new List<Connector>();
        foreach (Connector c in cm.Connectors)
        {
            if (c.IsPhysical() && c.Domain is Domain.DomainHvac or Domain.DomainPiping)
                physical.Add(c);
        }

        if (physical.Count < 2)
            return;

        var entryDir = SafeConnectorDirection(entryConnectorOnFitting, modelToHostTransform);

        foreach (var exitConn in physical)
        {
            if (exitConn.Id == entryConnectorOnFitting.Id || !exitConn.IsConnected)
                continue;

            if (physical.Count >= 3 && entryDir is not null)
            {
                var exitDir = SafeConnectorDirection(exitConn, modelToHostTransform);
                if (exitDir is null || Math.Abs(entryDir.DotProduct(exitDir)) < 0.85)
                    continue;
            }

            foreach (Connector nextRef in exitConn.AllRefs)
            {
                var nextOwner = nextRef.Owner;
                if (nextOwner is null || nextOwner.Id.Value == sourceId || nextOwner.Id == fitting.Id)
                    continue;

                if (visibleCategoryById.TryGetValue(nextOwner.Id.Value, out var nextCat) && nextCat == expectedCategory)
                {
                    neighbors.Add(new AutoTagElementKey(linkInstanceId, nextOwner.Id.Value));
                }
            }
        }
    }

    private static XYZ? SafeConnectorDirection(Connector connector, Transform modelToHostTransform)
    {
        try
        {
            var dir = connector.CoordinateSystem?.BasisZ;
            if (dir is null || dir.GetLength() <= 1e-6)
                return null;

            var transformed = modelToHostTransform.IsIdentity ? dir : modelToHostTransform.OfVector(dir);
            return transformed.GetLength() > 1e-6 ? transformed.Normalize() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string ReadSizeKey(Element elem)
    {
        var sizeParam = elem.FindParameter(BuiltInParameter.RBS_CALCULATED_SIZE);
        var raw = sizeParam?.AsString();
        if (string.IsNullOrWhiteSpace(raw))
            raw = sizeParam?.AsValueString();
        return raw?.Trim() ?? string.Empty;
    }

    private static string ReadSystemKey(Element elem)
    {
        if (elem is MEPCurve curve && !string.IsNullOrWhiteSpace(curve.MEPSystem?.Name))
            return curve.MEPSystem.Name.Trim();

        var sysName = elem.FindParameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString();
        if (!string.IsNullOrWhiteSpace(sysName))
            return sysName.Trim();

        var ductSys = elem.FindParameter(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM)?.AsValueString();
        if (!string.IsNullOrWhiteSpace(ductSys))
            return ductSys.Trim();

        var pipeSys = elem.FindParameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsValueString();
        if (!string.IsNullOrWhiteSpace(pipeSys))
            return pipeSys.Trim();

        return string.Empty;
    }

    private static double ReadCurveHalfThicknessMm(
        Element elem,
        View? hostViewForBbox,
        Transform modelToHostTransform,
        AutoTagViewFrame frame,
        double scaleFactor)
    {
        double? sizeFeet =
            TryPositiveDouble(elem.FindParameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM))
            ?? TryPositiveDouble(elem.FindParameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM))
            ?? TryPositiveDouble(elem.FindParameter(BuiltInParameter.RBS_PIPE_OUTER_DIAMETER))
            ?? TryPositiveDouble(elem.FindParameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM));

        if (sizeFeet is > 0)
            return Math.Clamp((sizeFeet.Value * scaleFactor).ToMillimeters() * 0.5, 15.0, 1500.0);

        var bbox2D = frame.ProjectBoundingBox(elem.get_BoundingBox(hostViewForBbox), modelToHostTransform);
        if (bbox2D is not null)
            return Math.Clamp(Math.Min(bbox2D.WidthMm, bbox2D.HeightMm) * 0.5, 15.0, 1500.0);

        return 100.0;
    }

    private static double? TryPositiveDouble(Parameter? param)
    {
        if (param is null || param.StorageType != StorageType.Double)
            return null;
        var v = param.AsDouble();
        return v > 1e-6 ? v : null;
    }

    private static XYZ? ResolvePointAnchor3D(
        Element elem,
        View? hostViewForBbox,
        Transform modelToHostTransform,
        AutoTagViewFrame frame,
        AutoTagBox2D? cropBox2D,
        out double halfThicknessMm)
    {
        halfThicknessMm = 150.0;

        var rawBbox = elem.get_BoundingBox(hostViewForBbox);
        var bbox2D = frame.ProjectBoundingBox(rawBbox, modelToHostTransform);
        if (bbox2D is not null && rawBbox is not null)
        {
            halfThicknessMm = Math.Clamp(Math.Min(bbox2D.WidthMm, bbox2D.HeightMm) * 0.5, 50.0, 1200.0);

            var center2D = bbox2D.Center;
            if (cropBox2D is not null)
            {
                var minU = Math.Max(bbox2D.MinUMm, cropBox2D.MinUMm);
                var maxU = Math.Min(bbox2D.MaxUMm, cropBox2D.MaxUMm);
                var minV = Math.Max(bbox2D.MinVMm, cropBox2D.MinVMm);
                var maxV = Math.Min(bbox2D.MaxVMm, cropBox2D.MaxVMm);
                if (minU <= maxU && minV <= maxV)
                    center2D = new AutoTagPoint2D((minU + maxU) * 0.5, (minV + maxV) * 0.5);
            }

            var boxTf = rawBbox.Transform ?? Transform.Identity;
            var totalTf = modelToHostTransform.IsIdentity
                ? boxTf
                : modelToHostTransform.Multiply(boxTf);
            var midWorld = totalTf.OfPoint((rawBbox.Min + rawBbox.Max) * 0.5);
            return frame.Unproject(center2D, frame.DepthFeet(midWorld));
        }

        if (elem.Location is LocationPoint { Point: { } pt })
            return modelToHostTransform.OfPoint(pt);

        var modelBbox = elem.get_BoundingBox(null);
        if (modelBbox is not null)
        {
            var boxTf = modelBbox.Transform ?? Transform.Identity;
            var totalTf = modelToHostTransform.IsIdentity
                ? boxTf
                : modelToHostTransform.Multiply(boxTf);
            return totalTf.OfPoint((modelBbox.Min + modelBbox.Max) * 0.5);
        }

        return null;
    }
}
