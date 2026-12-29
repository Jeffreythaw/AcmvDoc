using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.ModelCheck;

namespace AcmvDoc.ModelCheck.Services;

/// <summary>
/// Extracts plan-view visibility &amp; tags (supporting multi-reference tags),
/// grids, worksets, nested links, and link file metadata.
/// Turns extraction exceptions into Not Checked items rather than swallowing them.
/// </summary>
internal static class ModelCheckViewTagExtractor
{
    public static IReadOnlyList<PlanViewTagSnapshot> ExtractPlanViewTags(
        Document hostDoc,
        IReadOnlyCollection<long> selectedPlanViewIds,
        BuiltInCategory[] acmvCats,
        Dictionary<long, string> linkUniqueIdByInstanceId,
        List<ModelCheckNotCheckedItem> notChecked)
    {
        var list = new List<PlanViewTagSnapshot>();
        foreach (var viewIdVal in selectedPlanViewIds)
        {
            var view = new ElementId(viewIdVal).ToElementOrDefault<ViewPlan>(hostDoc);
            if (view is null || view.IsTemplate)
            {
                notChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.ExtractionError,
                    ModelCheckRuleId.TAG,
                    "Host",
                    viewIdVal,
                    $"VIEW:{viewIdVal}",
                    "Plan View",
                    $"Selected plan view (Id {viewIdVal}) could not be opened."));
                continue;
            }

            try
            {
                var visibleIds = new HashSet<string>(StringComparer.Ordinal);
                var visibleHost = hostDoc.CollectElements(view)
                    .OfCategories(acmvCats)
                    .Instances()
                    .ToElements();

                foreach (var e in visibleHost)
                {
                    if (e.DemolishedPhaseId != ElementId.InvalidElementId)
                        continue;
                    if (e.DesignOption is not null && !e.DesignOption.IsPrimary)
                        continue;
                    visibleIds.Add(ClashKeyGenerator.BuildElementIdKey(ClashKeyGenerator.HostModelKey, e.Id.Value));
                }

                var taggedIds = new HashSet<string>(StringComparer.Ordinal);
                var tags = hostDoc.CollectElements(view)
                    .OfClass<IndependentTag>()
                    .ToElements()
                    .OfType<IndependentTag>();

                foreach (var tag in tags)
                {
                    try
                    {
                        var refs = tag.GetTaggedElementIds();
                        if (refs is null)
                            continue;

                        foreach (var lid in refs)
                        {
                            if (lid.HostElementId != ElementId.InvalidElementId)
                            {
                                taggedIds.Add(ClashKeyGenerator.BuildElementIdKey(
                                    ClashKeyGenerator.HostModelKey,
                                    lid.HostElementId.Value));
                            }
                            else if (lid.LinkInstanceId != ElementId.InvalidElementId
                                     && lid.LinkedElementId != ElementId.InvalidElementId
                                     && linkUniqueIdByInstanceId.TryGetValue(lid.LinkInstanceId.Value, out var linkUid))
                            {
                                taggedIds.Add(ClashKeyGenerator.BuildElementIdKey(linkUid, lid.LinkedElementId.Value));
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        notChecked.Add(new ModelCheckNotCheckedItem(
                            ModelCheckNotCheckedReason.ExtractionError,
                            ModelCheckRuleId.TAG,
                            view.Name,
                            tag.Id.Value,
                            tag.UniqueId,
                            "IndependentTag",
                            $"Failed to read tag references on tag {tag.Id.Value} in '{view.Name}': {ex.Message}"));
                    }
                }

                list.Add(new PlanViewTagSnapshot(view.Id.Value, view.Name, visibleIds, taggedIds));
            }
            catch (Exception ex)
            {
                notChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.ExtractionError,
                    ModelCheckRuleId.TAG,
                    view.Name,
                    view.Id.Value,
                    view.UniqueId,
                    "Plan View",
                    $"Failed to inspect tags in plan view '{view.Name}': {ex.Message}"));
            }
        }

        return list;
    }

    public static IReadOnlyList<GridLineSnapshot> ExtractGrids(
        Document doc,
        Transform transform,
        List<ModelCheckNotCheckedItem> notChecked)
    {
        var list = new List<GridLineSnapshot>();
        try
        {
            var grids = doc.CollectElements().OfClass<Grid>().ToElements().OfType<Grid>();
            foreach (var g in grids)
            {
                var curve = g.Curve;
                if (curve is null)
                    continue;
                var p0 = transform.OfPoint(curve.GetEndPoint(0));
                var p1 = transform.OfPoint(curve.GetEndPoint(1));
                list.Add(new GridLineSnapshot(g.Name, p0.X.ToMillimeters(), p0.Y.ToMillimeters(), p1.X.ToMillimeters(), p1.Y.ToMillimeters()));
            }
        }
        catch (Exception ex)
        {
            notChecked.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.ExtractionError,
                null,
                "Host",
                0,
                "HOST:GRIDS",
                "Grid",
                $"Failed to extract host grids: {ex.Message}"));
        }

        return list;
    }

    public static void RecordClosedWorksets(
        Document doc,
        string modelName,
        List<ModelCheckNotCheckedItem> notChecked)
    {
        if (!doc.IsWorkshared)
            return;

        try
        {
            var closed = new FilteredWorksetCollector(doc)
                .OfKind(WorksetKind.UserWorkset)
                .ToWorksets()
                .Where(w => !w.IsOpen);

            foreach (var ws in closed)
            {
                notChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.WorksetClosed,
                    null,
                    modelName,
                    ws.Id.IntegerValue,
                    $"WS:{modelName}:{ws.Id.IntegerValue}",
                    "Workset",
                    $"Closed workset '{ws.Name}' in '{modelName}'; elements on closed worksets were not checked."));
            }
        }
        catch (Exception ex)
        {
            notChecked.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.ExtractionError,
                null,
                modelName,
                0,
                $"WSERR:{modelName}",
                "Workset",
                $"Could not inspect worksets in '{modelName}': {ex.Message}"));
        }
    }

    public static void RecordNestedLinks(
        Document linkDoc,
        string parentLinkName,
        List<ModelCheckNotCheckedItem> notChecked)
    {
        try
        {
            var nested = linkDoc.CollectElements()
                .OfClass<RevitLinkInstance>()
                .ToElements()
                .Select(l => l.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var name in nested)
            {
                notChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.NestedLink,
                    null,
                    parentLinkName,
                    0,
                    $"NESTED:{parentLinkName}:{name}",
                    "Revit Link",
                    $"Nested link '{name}' inside '{parentLinkName}' was not checked."));
            }
        }
        catch (Exception ex)
        {
            notChecked.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.ExtractionError,
                null,
                parentLinkName,
                0,
                $"NESTEDERR:{parentLinkName}",
                "Revit Link",
                $"Could not inspect nested links in '{parentLinkName}': {ex.Message}"));
        }
    }

    public static (string FileName, DateTimeOffset? LastModifiedUtc, bool IsLoaded) ReadLinkFileInfo(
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
                    fullPath = ModelPathUtils.ConvertModelPathToUserVisiblePath(extRef.GetAbsolutePath());
            }
            catch (Exception)
            {
                // Cloud or non-filesystem link path unavailable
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
                // Timestamp inaccessible
            }
        }

        return (fileName, lastMod, isLoaded);
    }
}
