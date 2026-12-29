using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.ModelCheck;
using AcmvDoc.Core.Models;
using RevitView = Autodesk.Revit.DB.View;

namespace AcmvDoc.ModelCheck.Services;

public sealed record ModelCheckLinkItem(
    long LinkInstanceId,
    string LinkUniqueId,
    string LinkName,
    string FileName,
    DateTimeOffset? LastModifiedUtc,
    bool IsLoaded);

public sealed record PlanViewChoice(
    long ViewId,
    string ViewName,
    string ViewTypeName);

/// <summary>
/// Strictly read-only Revit extractor for ACMV Model Check.
/// Collects host and optional linked ACMV elements, plan view tags, grids, levels
/// (using Level.ProjectElevation), unloaded links, and closed worksets.
/// Turns extraction exceptions into Not Checked items with reasons; never swallows them.
/// </summary>
public static class ModelCheckExtractor
{
    public static IReadOnlyList<LevelSnapshot> ListHostLevels(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return document.CollectElements()
            .OfClass<Level>()
            .ToElements()
            .OfType<Level>()
            .OrderBy(l => l.ProjectElevation)
            .Select(l => new LevelSnapshot(l.Name, Math.Round(l.ProjectElevation.ToMillimeters(), 1)))
            .ToList();
    }

    public static IReadOnlyList<ModelCheckLinkItem> ListRevitLinks(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var links = document.CollectElements()
            .OfClass<RevitLinkInstance>()
            .ToElements()
            .OfType<RevitLinkInstance>();

        var result = new List<ModelCheckLinkItem>();
        foreach (var inst in links)
        {
            var (fileName, lastModUtc, isLoaded) = ModelCheckViewTagExtractor.ReadLinkFileInfo(document, inst);
            result.Add(new ModelCheckLinkItem(inst.Id.Value, inst.UniqueId, inst.Name, fileName, lastModUtc, isLoaded));
        }

        return result.OrderBy(l => l.LinkName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<PlanViewChoice> ListHostPlanViews(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return document.CollectElements()
            .OfClass<ViewPlan>()
            .ToElements()
            .OfType<ViewPlan>()
            .Where(v => !v.IsTemplate
                && v.ViewType is ViewType.FloorPlan or ViewType.CeilingPlan or ViewType.EngineeringPlan)
            .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(v => new PlanViewChoice(v.Id.Value, v.Name, v.ViewType.ToString()))
            .ToList();
    }

    public static ModelCheckInput Extract(
        Document hostDoc,
        RevitView? activeView,
        bool includeHostModel,
        IReadOnlyCollection<string> selectedLinkUniqueIds,
        ModelCheckScopeKind scope,
        IReadOnlyCollection<string> selectedLevelNames,
        IReadOnlyCollection<long> selectedPlanViewIds,
        ModelCheckConfig config)
    {
        ArgumentNullException.ThrowIfNull(hostDoc);
        ArgumentNullException.ThrowIfNull(config);

        var preNotChecked = new List<ModelCheckNotCheckedItem>();
        var hostGrids = ModelCheckViewTagExtractor.ExtractGrids(hostDoc, Transform.Identity, preNotChecked);
        var hostLevels = ListHostLevels(hostDoc);
        var levelFilter = new HashSet<string>(selectedLevelNames, StringComparer.OrdinalIgnoreCase);

        var activeViewWorldBoundsMm = scope == ModelCheckScopeKind.ActiveView
            ? TryGetActiveViewWorldBoundsMm(activeView)
            : null;
        var activeViewLevelName = scope == ModelCheckScopeKind.ActiveView && activeView?.GenLevel is not null
            ? activeView.GenLevel.Name
            : null;

        var models = new List<ModelSource>();
        var linkUniqueIdByInstanceId = new Dictionary<long, string>();

        if (includeHostModel)
        {
            models.Add(new ModelSource(hostDoc, ClashKeyGenerator.HostModelKey, "Host", Transform.Identity, levelFilter));
            ModelCheckViewTagExtractor.RecordClosedWorksets(hostDoc, "Host", preNotChecked);
        }

        var linkInstances = hostDoc.CollectElements()
            .OfClass<RevitLinkInstance>()
            .ToElements()
            .OfType<RevitLinkInstance>();

        foreach (var linkInst in linkInstances)
        {
            linkUniqueIdByInstanceId[linkInst.Id.Value] = linkInst.UniqueId;

            if (!selectedLinkUniqueIds.Contains(linkInst.UniqueId))
                continue;

            var (fileName, _, isLoaded) = ModelCheckViewTagExtractor.ReadLinkFileInfo(hostDoc, linkInst);
            var linkDoc = linkInst.GetLinkDocument();

            if (!isLoaded || linkDoc is null)
            {
                preNotChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.LinkUnloaded,
                    null,
                    string.IsNullOrWhiteSpace(fileName) ? linkInst.Name : fileName,
                    linkInst.Id.Value,
                    linkInst.UniqueId,
                    "Revit Link",
                    $"Selected Revit link '{fileName}' is unloaded and cannot be checked."));
                continue;
            }

            var totalTransform = linkInst.GetTotalTransform();
            var linkLevels = ExtractLevels(linkDoc, totalTransform);
            var displayName = string.IsNullOrWhiteSpace(fileName) ? linkInst.Name : fileName;

            ModelCheckViewTagExtractor.RecordClosedWorksets(linkDoc, displayName, preNotChecked);
            ModelCheckViewTagExtractor.RecordNestedLinks(linkDoc, displayName, preNotChecked);

            models.Add(new ModelSource(
                linkDoc,
                linkInst.UniqueId,
                displayName,
                totalTransform,
                ResolveLinkLevelNames(linkLevels, hostLevels, levelFilter)));
        }

        var acmvCats = ParseCategories(ModelCheckRuleCatalog.AcmvBuiltInCategories);
        var elements = new List<ModelCheckElementSnapshot>();
        var skippedDemolished = 0;
        var skippedNonPrimary = 0;

        foreach (var model in models)
        {
            var hostView = scope == ModelCheckScopeKind.ActiveView && ReferenceEquals(model.Document, hostDoc)
                ? activeView
                : null;

            ExtractModelElements(
                model, hostView, acmvCats, scope, activeViewWorldBoundsMm, activeViewLevelName,
                config, elements, preNotChecked, ref skippedDemolished, ref skippedNonPrimary);
        }

        if (selectedPlanViewIds.Count > 0)
        {
            foreach (var link in models.Where(m => !ReferenceEquals(m.Document, hostDoc)))
            {
                preNotChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.MissingGeometryOrData,
                    ModelCheckRuleId.TAG,
                    link.DisplayName,
                    0,
                    $"TAGLINK:{link.ModelKey}",
                    "Revit Link",
                    $"Tags on elements inside link '{link.DisplayName}' were not checked; only host elements are listed per view."));
            }
        }

        var planViewTags = ModelCheckViewTagExtractor.ExtractPlanViewTags(
            hostDoc, selectedPlanViewIds, acmvCats, linkUniqueIdByInstanceId, preNotChecked);

        return new ModelCheckInput(
            Elements: elements,
            HostGrids: hostGrids,
            SelectedPlanViews: planViewTags,
            PreExistingNotChecked: preNotChecked,
            SkippedDemolishedCount: skippedDemolished,
            SkippedNonPrimaryDesignOptionCount: skippedNonPrimary);
    }

    private sealed record ModelSource(
        Document Document,
        string ModelKey,
        string DisplayName,
        Transform Transform,
        HashSet<string> LevelNames);

    private static void ExtractModelElements(
        ModelSource model,
        RevitView? hostView,
        BuiltInCategory[] acmvCats,
        ModelCheckScopeKind scope,
        BoundingBoxMm? activeViewBoundsMm,
        string? activeViewLevelName,
        ModelCheckConfig config,
        List<ModelCheckElementSnapshot> outList,
        List<ModelCheckNotCheckedItem> notChecked,
        ref int skippedDemolished,
        ref int skippedNonPrimary)
    {
        var allCats = acmvCats.Append(BuiltInCategory.OST_GenericModel).ToArray();
        IList<Element> rawElements;
        try
        {
            var collector = hostView is not null
                ? model.Document.CollectElements(hostView)
                : model.Document.CollectElements();

            rawElements = collector.OfCategories(allCats).Instances().ToElements();
        }
        catch (Exception ex)
        {
            notChecked.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.ExtractionError,
                null,
                model.DisplayName,
                0,
                $"COLLECT:{model.ModelKey}",
                "Model",
                $"Failed to collect elements from '{model.DisplayName}': {ex.Message}"));
            return;
        }

        foreach (var elem in rawElements)
        {
            try
            {
                if (elem.DemolishedPhaseId != ElementId.InvalidElementId)
                {
                    skippedDemolished++;
                    continue;
                }

                if (elem.DesignOption is not null && !elem.DesignOption.IsPrimary)
                {
                    skippedNonPrimary++;
                    continue;
                }

                var isGeneric = elem.Category is not null
                    && (BuiltInCategory)elem.Category.Id.Value == BuiltInCategory.OST_GenericModel;
                if (isGeneric && !ModelCheckElementSnapshotBuilder.IsGenericModelUsedAsAcmv(model.Document, elem))
                    continue;

                if (scope == ModelCheckScopeKind.Levels && !MatchesLevel(model.Document, elem, model.LevelNames))
                    continue;

                if (scope == ModelCheckScopeKind.ActiveView && hostView is null
                    && !MatchesLinkActiveViewScope(model.Document, elem, model.Transform, activeViewBoundsMm, activeViewLevelName))
                {
                    continue;
                }

                outList.Add(ModelCheckElementSnapshotBuilder.Build(
                    model.Document, elem, model.ModelKey, model.DisplayName, model.Transform, config, notChecked));
            }
            catch (Exception ex)
            {
                notChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.ExtractionError,
                    null,
                    model.DisplayName,
                    elem.Id.Value,
                    elem.UniqueId,
                    elem.Category?.Name ?? "Unknown",
                    $"Failed to extract Element {elem.Id.Value}: {ex.Message}"));
            }
        }
    }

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

    private static bool MatchesLevel(Document doc, Element elem, HashSet<string> levelFilter)
    {
        if (levelFilter.Count == 0)
            return true;

        var (_, name, _) = ModelCheckElementSnapshotBuilder.ResolveLevel(doc, elem, Transform.Identity);
        return name == "Unassigned" || levelFilter.Contains(name);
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
            var box = ModelCheckElementSnapshotBuilder.ComputeWorldBoundsMm(elem, linkTransform);
            if (box is not null && !box.Intersects(viewBoundsMm))
                return false;
        }
        else if (!string.IsNullOrWhiteSpace(viewLevelName))
        {
            var (_, lvl, _) = ModelCheckElementSnapshotBuilder.ResolveLevel(linkDoc, elem, linkTransform);
            if (!string.Equals(lvl, viewLevelName, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(lvl, "Unassigned", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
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
                return ModelCheckElementSnapshotBuilder.TransformBoxToWorldMm(sb, sb.Transform ?? Transform.Identity);
            }

            if (activeView.CropBoxActive && activeView.CropBox is not null)
            {
                var cb = activeView.CropBox;
                return ModelCheckElementSnapshotBuilder.TransformBoxToWorldMm(cb, cb.Transform ?? Transform.Identity);
            }
        }
        catch (Exception)
        {
            // View does not expose a usable 3D section/crop box; caller falls back to level name.
        }

        return null;
    }

    private static IReadOnlyList<LevelSnapshot> ExtractLevels(Document doc, Transform transform) =>
        doc.CollectElements()
            .OfClass<Level>()
            .ToElements()
            .OfType<Level>()
            .Select(l =>
            {
                var worldPt = transform.OfPoint(new XYZ(0, 0, l.ProjectElevation));
                return new LevelSnapshot(l.Name, Math.Round(worldPt.Z.ToMillimeters(), 1));
            })
            .ToList();

    private static BuiltInCategory[] ParseCategories(IEnumerable<string> names)
    {
        var list = new List<BuiltInCategory>();
        foreach (var n in names)
        {
            if (Enum.TryParse<BuiltInCategory>(n, ignoreCase: true, out var bic))
                list.Add(bic);
        }
        return list.Distinct().ToArray();
    }
}
