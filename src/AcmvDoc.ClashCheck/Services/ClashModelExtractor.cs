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
    IReadOnlyDictionary<string, IReadOnlyList<Solid>> SolidsByElementKey,
    int SkippedDemolished,
    int SkippedNonPrimary);

/// <summary>
/// Extracts host and linked model metadata (grids, levels, worksets, link filenames/dates)
/// and world-transformed element snapshots + outer solids (including modeled insulation)
/// using Nice3point.Revit.Extensions fluent collectors and parameter accessors.
/// </summary>
public static partial class ClashModelExtractor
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
        double searchMarginMm,
        CancellationToken token,
        Action<int, int, string> progress)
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
        var bands = LevelScope.Bands(hostLevels, levelFilter);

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
        var demolished = new HashSet<(string, long)>();
        var nonPrimary = new HashSet<(string, long)>();

        bool InCurrentDesign(ModelSource model, Element elem)
        {
            if (elem.DemolishedPhaseId != ElementId.InvalidElementId)
                demolished.Add((model.ModelKey, elem.Id.Value));
            else if (elem.DesignOption is { IsPrimary: false })
                nonPrimary.Add((model.ModelKey, elem.Id.Value));
            else
                return true;
            return false;
        }

        var sources = new Dictionary<string, (ModelSource Model, Element Element)>();
        int read = 0;
        void Tick(string stage, int current, int total)
        {
            if (current % 32 == 0 || current == total) progress(current, total, stage);
            token.ThrowIfCancellationRequested();
        }

        var snapshotCache = new Dictionary<string, ClashElementSnapshot>(StringComparer.Ordinal);
        foreach (var model in models)
        {
            var hostView = scope == ClashScopeKind.ActiveView && ReferenceEquals(model.Document, hostDoc) ? activeView : null;
            foreach (var elem in CollectByCategories(model.Document, hostView, sideABic))
            {
                Tick("Reading ACMV boxes", read++, 0);
                if (scope == ClashScopeKind.Levels && !MatchesLevel(model.Document, elem, model.LevelNames)
                    && ComputeElementBoundingBoxMm(elem, model.Transform) is { } levelBox && !LevelScope.Intersects(bands, levelBox))
                    continue;
                if (scope == ClashScopeKind.ActiveView && hostView is null
                    && activeViewLinkBoundsMm is not null
                    && ComputeElementBoundingBoxMm(elem, model.Transform) is { } box && !box.Intersects(activeViewLinkBoundsMm))
                    continue;

                if (!InCurrentDesign(model, elem))
                    continue;
                sideA.Add(GetSnapshot(model, elem, sources, snapshotCache));
            }
        }

        var sideBRegionMm = scope == ClashScopeKind.WholeModel ? null : UnionBounds(sideA.Where(e => !ClashEvaluator.OtherService(e)))?.Expand(searchMarginMm);
        foreach (var model in models)
            ExtractSideB(model, sideBBic, sideBRegionMm, sideB, sources, snapshotCache, InCurrentDesign, () => Tick("Reading target boxes", read++, 0));

        var index = new ClashBoxIndex(sideB.Select(e => e.IsCadImport ? null : e.BoundingBoxMm).ToArray());
        var near = new HashSet<string>();
        static string Key(ClashElementSnapshot e) => ClashKeyGenerator.BuildElementKey(e.ModelKey, e.UniqueId);
        for (int i = 0; i < sideA.Count; i++)
        {
            Tick("Comparing boxes", i, sideA.Count);
            var a = sideA[i];
            if (a.BoundingBoxMm is null || ClashEvaluator.OtherService(a)) continue;
            foreach (var j in index.Query(a.BoundingBoxMm.Expand(searchMarginMm)))
            {
                var b = sideB[j];
                if (a.ModelKey == b.ModelKey && a.UniqueId == b.UniqueId) continue;
                near.Add(Key(a));
                near.Add(Key(b));
            }
        }

        int done = 0;
        foreach (var key in near)
        {
            Tick("Reading nearby solids", done++, near.Count);
            var (model, element) = sources[key];
            snapshotCache[key] = BuildSnapshot(model.Document, element, model.ModelKey, model.DisplayName, model.Transform, solidsMap);
        }

        ClashElementSnapshot Resolve(ClashElementSnapshot e) =>
            e.IsCadImport ? e : snapshotCache[Key(e)];

        return new ClashExtractionContext(
            HostGrids: hostGrids,
            HostLevels: hostLevels,
            HostWorksets: hostWorksets,
            SelectedLinks: linkSnapshots,
            SideAElements: sideA.Select(Resolve).ToArray(),
            SideBElements: sideB.Select(Resolve).ToArray(),
            SolidsByElementKey: solidsMap,
            SkippedDemolished: demolished.Count,
            SkippedNonPrimary: nonPrimary.Count);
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
        Dictionary<string, (ModelSource Model, Element Element)> sources,
        Dictionary<string, ClashElementSnapshot> snapshotCache,
        Func<ModelSource, Element, bool> inCurrentDesign, Action tick)
    {
        foreach (var elem in CollectByCategories(model.Document, null, categories))
        {
            tick();
            if (!inCurrentDesign(model, elem)) continue;
            var snapshot = GetSnapshot(model, elem, sources, snapshotCache);
            if (regionMm is null || snapshot.BoundingBoxMm is null || snapshot.BoundingBoxMm.Intersects(regionMm))
                sideBOut.Add(snapshot);
        }

        // CAD imports cannot be solid-checked, so they are surfaced as NotChecked (CadImport)
        foreach (var imp in model.Document.CollectElements().OfClass<ImportInstance>().ToElements().OfType<ImportInstance>())
        {
            tick();
            // 2D imports in a single view hold no model geometry
            if (imp.ViewSpecific || !IsInRegion(imp, model.Transform, regionMm) || !inCurrentDesign(model, imp))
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
        Dictionary<string, (ModelSource Model, Element Element)> sources,
        Dictionary<string, ClashElementSnapshot> cache)
    {
        var key = ClashKeyGenerator.BuildElementKey(model.ModelKey, elem.UniqueId);
        if (cache.TryGetValue(key, out var cached))
            return cached;

        sources[key] = (model, elem);
        var snapshot = BuildSnapshot(model.Document, elem, model.ModelKey, model.DisplayName, model.Transform, null);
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
            .ToElements();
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
                var crop = TransformBoundingBoxToWorldMm(cb, cb.Transform ?? Transform.Identity);
                return activeView is ViewPlan ? crop with { MinZ = double.MinValue, MaxZ = double.MaxValue } : crop;
            }
        }
        catch (Exception)
        {
            // View does not expose a 3D crop/section box
        }

        return null;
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
        try
        {
            var bb = elem.get_BoundingBox(null);
            if (bb is null || !bb.Enabled || !bb.IsSet) return null;
            var box = TransformBoundingBoxToWorldMm(bb, transform.Multiply(bb.Transform));
            return double.IsFinite(box.SizeX + box.SizeY + box.SizeZ) && box.SizeX + box.SizeY + box.SizeZ > 0 ? box : null;
        }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException)
        {
            return null;
        }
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
