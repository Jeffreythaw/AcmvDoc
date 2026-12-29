using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.ClashCheck;
using RevitView = Autodesk.Revit.DB.View;

namespace AcmvDoc.ClashCheck.Services;

public sealed record LinkSelectionItem(
    long LinkInstanceId,
    string LinkUniqueId,
    string LinkName,
    string FileName,
    DateTimeOffset? LastModifiedUtc,
    bool IsLoaded);

public sealed record ClashExtractionContext(
    IReadOnlyList<GridLineSnapshot> HostGrids,
    IReadOnlyList<LevelSnapshot> HostLevels,
    IReadOnlyList<WorksetSnapshot> HostWorksets,
    IReadOnlyList<LinkModelSnapshot> SelectedLinks,
    IReadOnlyList<ClashElementSnapshot> SideAElements,
    IReadOnlyList<ClashElementSnapshot> SideBElements,
    IReadOnlyDictionary<string, IReadOnlyList<Solid>> SolidsByElementKey);

/// <summary>
/// Extracts host and linked model metadata (grids, levels, worksets, link filenames/dates)
/// and world-transformed element snapshots + outer solids (including modeled insulation)
/// using Nice3point.Revit.Extensions fluent collectors and parameter accessors.
/// </summary>
public static class ClashModelExtractor
{
    public static IReadOnlyList<LevelSnapshot> ListHostLevels(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return document.CollectElements()
            .OfClass<Level>()
            .ToElements()
            .OfType<Level>()
            .OrderBy(l => l.Elevation)
            .Select(l => new LevelSnapshot(l.Name, Math.Round(l.ProjectElevation.ToMillimeters(), 1)))
            .ToList();
    }

    public static IReadOnlyList<LinkSelectionItem> ListRevitLinks(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var links = document.CollectElements()
            .OfClass<RevitLinkInstance>()
            .ToElements()
            .OfType<RevitLinkInstance>();

        var result = new List<LinkSelectionItem>();
        foreach (var inst in links)
        {
            var (fileName, lastModUtc, isLoaded) = ReadLinkFileInfo(document, inst);
            result.Add(new LinkSelectionItem(
                LinkInstanceId: inst.Id.Value,
                LinkUniqueId: inst.UniqueId,
                LinkName: inst.Name,
                FileName: fileName,
                LastModifiedUtc: lastModUtc,
                IsLoaded: isLoaded));
        }

        return result.OrderBy(l => l.LinkName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static ClashExtractionContext Extract(
        Document hostDoc,
        RevitView? activeView,
        bool includeHostModel,
        IReadOnlyCollection<string> selectedLinkUniqueIds,
        IReadOnlyCollection<string> sideACategories,
        IReadOnlyCollection<string> sideBCategories,
        ClashScopeKind scope,
        IReadOnlyCollection<string> selectedLevelNames,
        double searchMarginMm)
    {
        ArgumentNullException.ThrowIfNull(hostDoc);

        var hostGrids = ExtractGrids(hostDoc, Transform.Identity);
        var hostLevels = ListHostLevels(hostDoc);
        var hostWorksets = ExtractWorksets(hostDoc, "Host");

        var sideABic = ParseCategories(sideACategories);
        var sideBBic = ParseCategories(sideBCategories);
        var levelFilter = new HashSet<string>(selectedLevelNames, StringComparer.OrdinalIgnoreCase);
        var activeViewLinkBoundsMm = scope == ClashScopeKind.ActiveView
            ? TryGetActiveViewWorldBoundsMm(activeView)
            : null;
        var activeViewLevelName = scope == ClashScopeKind.ActiveView && activeView?.GenLevel is not null
            ? activeView.GenLevel.Name
            : null;

        var sideA = new List<ClashElementSnapshot>();
        var sideB = new List<ClashElementSnapshot>();
        var solidsMap = new Dictionary<string, IReadOnlyList<Solid>>(StringComparer.Ordinal);

        var models = new List<ModelSource>();
        if (includeHostModel)
            models.Add(new ModelSource(hostDoc, ClashKeyGenerator.HostModelKey, "Host", Transform.Identity, levelFilter));

        // Extract selected RevitLinkInstance models (including unloaded ones so pre-check catches them!)
        var linkSnapshots = new List<LinkModelSnapshot>();
        var linkInstances = hostDoc.CollectElements()
            .OfClass<RevitLinkInstance>()
            .ToElements()
            .OfType<RevitLinkInstance>();

        foreach (var linkInst in linkInstances)
        {
            if (!selectedLinkUniqueIds.Contains(linkInst.UniqueId))
                continue;

            var (fileName, lastModUtc, isLoaded) = ReadLinkFileInfo(hostDoc, linkInst);
            var linkDoc = linkInst.GetLinkDocument();

            if (!isLoaded || linkDoc is null)
            {
                linkSnapshots.Add(new LinkModelSnapshot(
                    LinkInstanceId: linkInst.Id.Value,
                    LinkUniqueId: linkInst.UniqueId,
                    LinkName: linkInst.Name,
                    FileName: fileName,
                    LastModifiedUtc: lastModUtc,
                    IsLoaded: false,
                    Grids: Array.Empty<GridLineSnapshot>(),
                    Levels: Array.Empty<LevelSnapshot>(),
                    Worksets: Array.Empty<WorksetSnapshot>()));
                continue;
            }

            var totalTransform = linkInst.GetTotalTransform();
            var linkGrids = ExtractGrids(linkDoc, totalTransform);
            var linkLevels = ExtractLevels(linkDoc, totalTransform);
            var linkWorksets = ExtractWorksets(linkDoc, linkInst.Name);

            linkSnapshots.Add(new LinkModelSnapshot(
                LinkInstanceId: linkInst.Id.Value,
                LinkUniqueId: linkInst.UniqueId,
                LinkName: linkInst.Name,
                FileName: fileName,
                LastModifiedUtc: lastModUtc,
                IsLoaded: true,
                Grids: linkGrids,
                Levels: linkLevels,
                Worksets: linkWorksets,
                NestedLinkNames: ListNestedLinkNames(linkDoc)));

            models.Add(new ModelSource(
                linkDoc,
                linkInst.UniqueId,
                string.IsNullOrWhiteSpace(fileName) ? linkInst.Name : fileName,
                totalTransform,
                ResolveLinkLevelNames(linkLevels, hostLevels, levelFilter)));
        }

        // Side A follows the chosen scope. Side B is taken by position around Side A instead: a beam that
        // belongs to the level above, or is hidden in the active view, can still clash and must not be missed.
        var snapshotCache = new Dictionary<string, ClashElementSnapshot>(StringComparer.Ordinal);
        foreach (var model in models)
        {
            var hostView = scope == ClashScopeKind.ActiveView && ReferenceEquals(model.Document, hostDoc) ? activeView : null;
            foreach (var elem in CollectByCategories(model.Document, hostView, sideABic))
            {
                if (scope == ClashScopeKind.Levels && !MatchesLevel(model.Document, elem, model.LevelNames))
                    continue;
                if (scope == ClashScopeKind.ActiveView && hostView is null
                    && !MatchesLinkActiveViewScope(model.Document, elem, model.Transform, activeViewLinkBoundsMm, activeViewLevelName))
                    continue;

                sideA.Add(GetSnapshot(model, elem, solidsMap, snapshotCache));
            }
        }

        var sideBRegionMm = scope == ClashScopeKind.WholeModel ? null : UnionBounds(sideA)?.Expand(searchMarginMm);
        foreach (var model in models)
            ExtractSideB(model, sideBBic, sideBRegionMm, sideB, solidsMap, snapshotCache);

        return new ClashExtractionContext(
            HostGrids: hostGrids,
            HostLevels: hostLevels,
            HostWorksets: hostWorksets,
            SelectedLinks: linkSnapshots,
            SideAElements: sideA,
            SideBElements: sideB,
            SolidsByElementKey: solidsMap);
    }

    private sealed record ModelSource(
        Document Document,
        string ModelKey,
        string DisplayName,
        Transform Transform,
        HashSet<string> LevelNames);

    private static void ExtractSideB(
        ModelSource model,
        BuiltInCategory[] categories,
        BoundingBoxMm? regionMm,
        List<ClashElementSnapshot> sideBOut,
        Dictionary<string, IReadOnlyList<Solid>> solidsMap,
        Dictionary<string, ClashElementSnapshot> snapshotCache)
    {
        foreach (var elem in CollectByCategories(model.Document, null, categories))
        {
            if (IsInRegion(elem, model.Transform, regionMm))
                sideBOut.Add(GetSnapshot(model, elem, solidsMap, snapshotCache));
        }

        // CAD imports cannot be solid-checked, so they are surfaced as NotChecked (CadImport)
        foreach (var imp in model.Document.CollectElements().OfClass<ImportInstance>().ToElements().OfType<ImportInstance>())
        {
            // 2D imports in a single view hold no model geometry
            if (imp.ViewSpecific || !IsInRegion(imp, model.Transform, regionMm))
                continue;

            sideBOut.Add(new ClashElementSnapshot(
                ElementId: imp.Id.Value,
                UniqueId: imp.UniqueId,
                ModelKey: model.ModelKey,
                ModelDisplayName: model.DisplayName,
                CategoryKey: "ImportInstance",
                CategoryDisplayName: "CAD Import",
                FamilyAndType: imp.Category?.Name ?? imp.Name ?? "CAD Import",
                SystemName: string.Empty,
                LevelName: ResolveLevelName(model.Document, imp),
                SizeDisplay: string.Empty,
                NominalSizeMm: null,
                BoundingBoxMm: ComputeElementBoundingBoxMm(imp, model.Transform),
                HasSolid: false,
                IsCadImport: true));
        }
    }

    private static ClashElementSnapshot GetSnapshot(
        ModelSource model,
        Element elem,
        Dictionary<string, IReadOnlyList<Solid>> solidsMap,
        Dictionary<string, ClashElementSnapshot> cache)
    {
        var key = ClashKeyGenerator.BuildElementKey(model.ModelKey, elem.UniqueId);
        if (cache.TryGetValue(key, out var cached))
            return cached;

        var snapshot = BuildSnapshot(model.Document, elem, model.ModelKey, model.DisplayName, model.Transform, solidsMap);
        cache[key] = snapshot;
        return snapshot;
    }

    private static bool IsInRegion(Element elem, Transform transform, BoundingBoxMm? regionMm)
    {
        if (regionMm is null)
            return true;

        // An element without a box stays in, so it is reported as Not Checked instead of vanishing
        var box = ComputeElementBoundingBoxMm(elem, transform);
        return box is null || box.Intersects(regionMm);
    }

    private static BoundingBoxMm? UnionBounds(IEnumerable<ClashElementSnapshot> elements) =>
        elements
            .Select(e => e.BoundingBoxMm)
            .Aggregate((BoundingBoxMm?)null, (sum, box) => box is null ? sum : sum is null ? box : sum.Union(box));

    private static bool IsInCurrentDesign(Element elem) =>
        (elem.DesignOption is null || elem.DesignOption.IsPrimary)
        && elem.DemolishedPhaseId == ElementId.InvalidElementId;

    private static IReadOnlyList<string> ListNestedLinkNames(Document linkDoc) =>
        linkDoc.CollectElements()
            .OfClass<RevitLinkInstance>()
            .ToElements()
            .Select(l => l.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Links often name levels differently, so levels are matched by name or by elevation.</summary>
    private static HashSet<string> ResolveLinkLevelNames(
        IReadOnlyList<LevelSnapshot> linkLevels,
        IReadOnlyList<LevelSnapshot> hostLevels,
        HashSet<string> selectedHostLevels)
    {
        const double sameElevationMm = 100.0;
        var selected = hostLevels.Where(l => selectedHostLevels.Contains(l.Name)).ToList();
        return linkLevels
            .Where(l => selected.Any(s =>
                string.Equals(s.Name, l.Name, StringComparison.OrdinalIgnoreCase)
                || Math.Abs(s.ElevationMm - l.ElevationMm) <= sameElevationMm))
            .Select(l => l.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static IList<Element> CollectByCategories(Document doc, RevitView? view, BuiltInCategory[] categories)
    {
        if (categories.Length == 0)
            return Array.Empty<Element>();

        var collector = view is not null
            ? doc.CollectElements(view)
            : doc.CollectElements();

        return collector
            .OfCategories(categories)
            .Instances()
            .ToElements()
            .Where(IsInCurrentDesign)
            .ToList();
    }

    private static ClashElementSnapshot BuildSnapshot(
        Document doc,
        Element elem,
        string modelKey,
        string modelDisplayName,
        Transform transform,
        Dictionary<string, IReadOnlyList<Solid>> solidsMap)
    {
        var bic = elem.Category is not null
            ? (BuiltInCategory)elem.Category.Id.Value
            : BuiltInCategory.INVALID;

        var categoryKey = bic == BuiltInCategory.INVALID ? "Unknown" : bic.ToString();
        var categoryDisplay = elem.Category?.Name ?? categoryKey;
        var elemKey = ClashKeyGenerator.BuildElementKey(modelKey, elem.UniqueId);

        var isGenericModel = bic == BuiltInCategory.OST_GenericModel;
        var isDuctCat = bic is BuiltInCategory.OST_DuctCurves or BuiltInCategory.OST_DuctFitting or BuiltInCategory.OST_DuctAccessory or BuiltInCategory.OST_FlexDuctCurves;
        var isPipeCat = bic is BuiltInCategory.OST_PipeCurves or BuiltInCategory.OST_PipeFitting or BuiltInCategory.OST_PipeAccessory or BuiltInCategory.OST_FlexPipeCurves;
        var expectsInsulation = bic is BuiltInCategory.OST_DuctCurves or BuiltInCategory.OST_DuctFitting or BuiltInCategory.OST_PipeCurves or BuiltInCategory.OST_PipeFitting;

        // Check if this element is itself an insulation element
        bool isInsulationElem = elem is InsulationLiningBase;
        long? insHostId = null;
        string? insHostUid = null;
        if (elem is InsulationLiningBase insBase && insBase.HostElementId != ElementId.InvalidElementId)
        {
            insHostId = insBase.HostElementId.Value;
            insHostUid = insBase.HostElementId.ToElementOrDefault<Element>(doc)?.UniqueId;
        }

        // Extract solids of the element + any modeled insulation solids attached to it (so outer face includes modeled insulation)
        var solids = ExtractElementSolids(elem, transform);
        // Only insulation with real solids counts as modeled; otherwise the evaluator adds the assumed thickness.
        bool hasModeledInsulation = false;
        double modeledInsulationMm = 0.0;

        if (!isInsulationElem && (isDuctCat || isPipeCat))
        {
            try
            {
                var insIds = InsulationLiningBase.GetInsulationIds(doc, elem.Id);
                if (insIds is not null && insIds.Count > 0)
                {
                    foreach (var insId in insIds)
                    {
                        var insElem = insId.ToElementOrDefault<InsulationLiningBase>(doc);
                        if (insElem is null)
                            continue;

                        var thickParam = insElem.FindParameter(BuiltInParameter.RBS_INSULATION_THICKNESS);
                        var thickMm = thickParam is not null ? thickParam.AsDouble().ToMillimeters() : 0.0;
                        modeledInsulationMm = Math.Max(modeledInsulationMm, thickMm);

                        var insSolids = ExtractElementSolids(insElem, transform);
                        if (insSolids.Count > 0)
                        {
                            hasModeledInsulation = true;
                            solids.AddRange(insSolids);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Insulation lookup unavailable for this element type
            }
        }

        if (solids.Count > 0)
            solidsMap[elemKey] = solids;

        BoundingBoxMm? worldBox = null;
        foreach (var s in solids)
        {
            var sb = RevitSolidIntersectionEngine.ComputeWorldBoundsMm(s);
            if (sb is not null)
                worldBox = worldBox is null ? sb : worldBox.Union(sb);
        }
        worldBox ??= ComputeElementBoundingBoxMm(elem, transform);

        var (connectedKeys, joiningKeys) = ExtractConnectedElementKeys(elem, modelKey);
        var (sizeDisplay, nominalSizeMm) = ReadSize(elem);

        var systemName = elem.FindParameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString()
            ?? elem.FindParameter(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM)?.AsString()
            ?? string.Empty;

        var typeElem = elem.GetTypeId().ToElementOrDefault<ElementType>(doc);
        var familyAndType = typeElem is not null
            ? $"{typeElem.FamilyName}: {typeElem.Name}"
            : elem.Name;

        return new ClashElementSnapshot(
            ElementId: elem.Id.Value,
            UniqueId: elem.UniqueId,
            ModelKey: modelKey,
            ModelDisplayName: modelDisplayName,
            CategoryKey: categoryKey,
            CategoryDisplayName: categoryDisplay,
            FamilyAndType: familyAndType,
            SystemName: systemName.Trim(),
            LevelName: ResolveLevelName(doc, elem),
            SizeDisplay: sizeDisplay,
            NominalSizeMm: nominalSizeMm,
            BoundingBoxMm: worldBox,
            HasSolid: solids.Count > 0,
            IsCadImport: false,
            IsGenericModel: isGenericModel,
            IsInsulationElement: isInsulationElem,
            InsulationHostElementId: insHostId,
            InsulationHostUniqueId: insHostUid,
            HasModeledInsulation: hasModeledInsulation,
            ModeledInsulationThicknessMm: Math.Round(modeledInsulationMm, 1),
            ExpectsInsulation: expectsInsulation,
            IsPipeCategory: isPipeCat,
            IsDuctCategory: isDuctCat,
            ConnectedElementKeys: connectedKeys,
            JoiningElementKeys: joiningKeys);
    }

    private static List<Solid> ExtractElementSolids(Element elem, Transform linkTransform)
    {
        var list = new List<Solid>();
        var opts = new Options
        {
            DetailLevel = ViewDetailLevel.Fine,
            IncludeNonVisibleObjects = false,
            ComputeReferences = false
        };

        GeometryElement? geom;
        try
        {
            geom = elem.get_Geometry(opts);
        }
        catch (Exception)
        {
            return list;
        }

        if (geom is null)
            return list;

        CollectSolidsRecursive(geom, linkTransform, list);
        return list;
    }

    private static void CollectSolidsRecursive(GeometryElement geom, Transform transform, List<Solid> solidsOut)
    {
        foreach (var obj in geom)
        {
            if (obj is Solid solid && solid.Volume > 1e-9 && solid.Faces.Size > 0)
            {
                try
                {
                    var worldSolid = transform.IsIdentity
                        ? solid
                        : SolidUtils.CreateTransformed(solid, transform);
                    if (worldSolid is not null && worldSolid.Volume > 1e-9)
                        solidsOut.Add(worldSolid);
                }
                catch (Exception)
                {
                    // Skip non-transformable solid
                }
            }
            else if (obj is GeometryInstance inst)
            {
                var instGeom = inst.GetInstanceGeometry();
                if (instGeom is not null)
                    CollectSolidsRecursive(instGeom, transform, solidsOut);
            }
        }
    }

    /// <summary>All connected elements, and the subset that are runs or fittings (equipment does not "join" two services).</summary>
    private static (HashSet<string> Connected, HashSet<string> Joining) ExtractConnectedElementKeys(Element elem, string modelKey)
    {
        var connected = new HashSet<string>(StringComparer.Ordinal);
        var joining = new HashSet<string>(StringComparer.Ordinal);
        var cm = elem switch
        {
            MEPCurve curve => curve.ConnectorManager,
            FamilyInstance fi => fi.MEPModel?.ConnectorManager,
            _ => null
        };

        if (cm is null)
            return (connected, joining);

        foreach (Connector conn in cm.Connectors)
        {
            if (!conn.IsConnected)
                continue;

            foreach (Connector other in conn.AllRefs)
            {
                if (other.ConnectorType == ConnectorType.Logical)
                    continue;

                var owner = other.Owner;
                if (owner is null || owner.Id == elem.Id || owner is MEPSystem)
                    continue;

                var ownerKey = ClashKeyGenerator.BuildElementIdKey(modelKey, owner.Id.Value);
                connected.Add(ownerKey);
                if (owner is MEPCurve || IsFittingOrAccessory(owner))
                    joining.Add(ownerKey);
            }
        }

        return (connected, joining);
    }

    private static bool IsFittingOrAccessory(Element element) =>
        element.Category is not null
        && (BuiltInCategory)element.Category.Id.Value is BuiltInCategory.OST_DuctFitting or BuiltInCategory.OST_DuctAccessory
            or BuiltInCategory.OST_PipeFitting or BuiltInCategory.OST_PipeAccessory;

    private static (string Display, double? NominalMm) ReadSize(Element elem)
    {
        var sizeParam = elem.FindParameter(BuiltInParameter.RBS_CALCULATED_SIZE);
        var display = sizeParam?.AsString() ?? sizeParam?.AsValueString() ?? string.Empty;

        double? nominal = null;
        var diaParam = elem.FindParameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)
            ?? elem.FindParameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
        if (diaParam is not null && diaParam.StorageType == StorageType.Double)
        {
            var mm = diaParam.AsDouble().ToMillimeters();
            if (mm > 0)
            {
                nominal = Math.Round(mm, 1);
                if (string.IsNullOrWhiteSpace(display))
                    display = string.Create(CultureInfo.InvariantCulture, $"Ø{nominal:0}");
            }
        }
        else
        {
            var wParam = elem.FindParameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
            var hParam = elem.FindParameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
            if (wParam is not null && hParam is not null
                && wParam.StorageType == StorageType.Double
                && hParam.StorageType == StorageType.Double)
            {
                var w = Math.Round(wParam.AsDouble().ToMillimeters(), 0);
                var h = Math.Round(hParam.AsDouble().ToMillimeters(), 0);
                if (w > 0 && h > 0)
                {
                    nominal = Math.Max(w, h);
                    if (string.IsNullOrWhiteSpace(display))
                        display = string.Create(CultureInfo.InvariantCulture, $"{w:0}x{h:0}");
                }
            }
        }

        return (display.Trim(), nominal);
    }

    private static string ResolveLevelName(Document doc, Element elem)
    {
        if (elem.LevelId != ElementId.InvalidElementId)
        {
            var lvl = elem.LevelId.ToElementOrDefault<Level>(doc);
            if (lvl is not null && !string.IsNullOrWhiteSpace(lvl.Name))
                return lvl.Name;
        }

        var refLevel = elem.FindParameter(BuiltInParameter.RBS_START_LEVEL_PARAM)?.AsElementOrDefault<Level>()
            ?? elem.FindParameter(BuiltInParameter.FAMILY_LEVEL_PARAM)?.AsElementOrDefault<Level>()
            ?? elem.FindParameter(BuiltInParameter.SCHEDULE_LEVEL_PARAM)?.AsElementOrDefault<Level>();

        return refLevel?.Name ?? "Unassigned";
    }

    private static bool MatchesLevel(Document doc, Element elem, HashSet<string> levelFilter)
    {
        if (levelFilter.Count == 0)
            return true;

        var lvl = ResolveLevelName(doc, elem);
        // Keep elements without a level: checking one too many is safer than skipping it silently.
        return lvl == "Unassigned" || levelFilter.Contains(lvl);
    }

    private static BoundingBoxMm? TryGetActiveViewWorldBoundsMm(RevitView? activeView)
    {
        if (activeView is null)
            return null;

        try
        {
            if (activeView is View3D v3d && v3d.IsSectionBoxActive)
            {
                var sb = v3d.GetSectionBox();
                return TransformBoundingBoxToWorldMm(sb, sb.Transform ?? Transform.Identity);
            }

            if (activeView.CropBoxActive && activeView.CropBox is not null)
            {
                var cb = activeView.CropBox;
                return TransformBoundingBoxToWorldMm(cb, cb.Transform ?? Transform.Identity);
            }
        }
        catch (Exception)
        {
            // View does not expose a 3D crop/section box
        }

        return null;
    }

    private static bool MatchesLinkActiveViewScope(
        Document linkDoc,
        Element elem,
        Transform linkTransform,
        BoundingBoxMm? viewBoundsMm,
        string? viewLevelName)
    {
        if (viewBoundsMm is not null)
        {
            var elemBox = ComputeElementBoundingBoxMm(elem, linkTransform);
            if (elemBox is not null && !elemBox.Intersects(viewBoundsMm))
                return false;
        }
        else if (!string.IsNullOrWhiteSpace(viewLevelName))
        {
            var lvl = ResolveLevelName(linkDoc, elem);
            if (!string.Equals(lvl, viewLevelName, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(lvl, "Unassigned", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static BoundingBoxMm TransformBoundingBoxToWorldMm(BoundingBoxXYZ bb, Transform transform)
    {
        var corners = new[]
        {
            new XYZ(bb.Min.X, bb.Min.Y, bb.Min.Z),
            new XYZ(bb.Max.X, bb.Min.Y, bb.Min.Z),
            new XYZ(bb.Min.X, bb.Max.Y, bb.Min.Z),
            new XYZ(bb.Max.X, bb.Max.Y, bb.Min.Z),
            new XYZ(bb.Min.X, bb.Min.Y, bb.Max.Z),
            new XYZ(bb.Max.X, bb.Min.Y, bb.Max.Z),
            new XYZ(bb.Min.X, bb.Max.Y, bb.Max.Z),
            new XYZ(bb.Max.X, bb.Max.Y, bb.Max.Z)
        };

        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

        foreach (var c in corners)
        {
            var w = transform.OfPoint(c);
            minX = Math.Min(minX, w.X);
            minY = Math.Min(minY, w.Y);
            minZ = Math.Min(minZ, w.Z);
            maxX = Math.Max(maxX, w.X);
            maxY = Math.Max(maxY, w.Y);
            maxZ = Math.Max(maxZ, w.Z);
        }

        return new BoundingBoxMm(
            minX.ToMillimeters(),
            minY.ToMillimeters(),
            minZ.ToMillimeters(),
            maxX.ToMillimeters(),
            maxY.ToMillimeters(),
            maxZ.ToMillimeters());
    }

    private static BoundingBoxMm? ComputeElementBoundingBoxMm(Element elem, Transform transform)
    {
        var bb = elem.get_BoundingBox(null);
        if (bb is null)
            return null;

        var corners = new[]
        {
            new XYZ(bb.Min.X, bb.Min.Y, bb.Min.Z),
            new XYZ(bb.Max.X, bb.Min.Y, bb.Min.Z),
            new XYZ(bb.Min.X, bb.Max.Y, bb.Min.Z),
            new XYZ(bb.Max.X, bb.Max.Y, bb.Min.Z),
            new XYZ(bb.Min.X, bb.Min.Y, bb.Max.Z),
            new XYZ(bb.Max.X, bb.Min.Y, bb.Max.Z),
            new XYZ(bb.Min.X, bb.Max.Y, bb.Max.Z),
            new XYZ(bb.Max.X, bb.Max.Y, bb.Max.Z)
        };

        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

        foreach (var c in corners)
        {
            var w = transform.OfPoint(c);
            minX = Math.Min(minX, w.X);
            minY = Math.Min(minY, w.Y);
            minZ = Math.Min(minZ, w.Z);
            maxX = Math.Max(maxX, w.X);
            maxY = Math.Max(maxY, w.Y);
            maxZ = Math.Max(maxZ, w.Z);
        }

        return new BoundingBoxMm(
            minX.ToMillimeters(),
            minY.ToMillimeters(),
            minZ.ToMillimeters(),
            maxX.ToMillimeters(),
            maxY.ToMillimeters(),
            maxZ.ToMillimeters());
    }

    private static IReadOnlyList<GridLineSnapshot> ExtractGrids(Document doc, Transform transform)
    {
        var list = new List<GridLineSnapshot>();
        var grids = doc.CollectElements()
            .OfClass<Grid>()
            .ToElements()
            .OfType<Grid>();

        foreach (var g in grids)
        {
            var curve = g.Curve;
            if (curve is null)
                continue;

            var p0 = transform.OfPoint(curve.GetEndPoint(0));
            var p1 = transform.OfPoint(curve.GetEndPoint(1));
            list.Add(new GridLineSnapshot(
                g.Name,
                p0.X.ToMillimeters(),
                p0.Y.ToMillimeters(),
                p1.X.ToMillimeters(),
                p1.Y.ToMillimeters()));
        }

        return list;
    }

    private static IReadOnlyList<LevelSnapshot> ExtractLevels(Document doc, Transform transform)
    {
        return doc.CollectElements()
            .OfClass<Level>()
            .ToElements()
            .OfType<Level>()
            .Select(l =>
            {
                var worldPt = transform.OfPoint(new XYZ(0, 0, l.ProjectElevation));
                return new LevelSnapshot(l.Name, Math.Round(worldPt.Z.ToMillimeters(), 1));
            })
            .ToList();
    }

    private static IReadOnlyList<WorksetSnapshot> ExtractWorksets(Document doc, string modelName)
    {
        if (!doc.IsWorkshared)
            return Array.Empty<WorksetSnapshot>();

        try
        {
            return new FilteredWorksetCollector(doc)
                .OfKind(WorksetKind.UserWorkset)
                .ToWorksets()
                .Select(w => new WorksetSnapshot(w.Id.IntegerValue, w.Name, w.IsOpen, modelName))
                .ToList();
        }
        catch (Exception)
        {
            return Array.Empty<WorksetSnapshot>();
        }
    }

    private static (string FileName, DateTimeOffset? LastModifiedUtc, bool IsLoaded) ReadLinkFileInfo(
        Document hostDoc,
        RevitLinkInstance linkInstance)
    {
        var linkDoc = linkInstance.GetLinkDocument();
        var isLoaded = linkDoc is not null;
        string? fullPath = linkDoc?.PathName;

        if (string.IsNullOrWhiteSpace(fullPath))
        {
            try
            {
                var linkType = linkInstance.GetTypeId().ToElementOrDefault<RevitLinkType>(hostDoc);
                var extRef = linkType?.GetExternalFileReference();
                if (extRef is not null)
                {
                    fullPath = ModelPathUtils.ConvertModelPathToUserVisiblePath(extRef.GetAbsolutePath());
                }
            }
            catch (Exception)
            {
                // Cloud or relative link without local file path
            }
        }

        var fileName = !string.IsNullOrWhiteSpace(fullPath)
            ? Path.GetFileName(fullPath)
            : linkInstance.Name;

        DateTimeOffset? lastMod = null;
        if (!string.IsNullOrWhiteSpace(fullPath) && File.Exists(fullPath))
        {
            try
            {
                lastMod = new DateTimeOffset(File.GetLastWriteTimeUtc(fullPath), TimeSpan.Zero);
            }
            catch (Exception)
            {
                // Ignore filesystem metadata errors
            }
        }

        return (fileName, lastMod, isLoaded);
    }

    private static BuiltInCategory[] ParseCategories(IReadOnlyCollection<string> categoryNames)
    {
        var set = new HashSet<BuiltInCategory>();
        foreach (var name in categoryNames)
        {
            if (Enum.TryParse<BuiltInCategory>(name, ignoreCase: true, out var bic))
                set.Add(bic);
        }
        return set.ToArray();
    }
}
