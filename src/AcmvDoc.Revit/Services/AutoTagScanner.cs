using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;
using AcmvDoc.Commands;
using AcmvDoc.Core.AutoTag;

namespace AcmvDoc.Revit.Services;

/// <summary>
/// Read-only view scanner for Auto Tag.
/// Scans existing tags (using head-only obstacle boxes for leader tags), host ACMV elements,
/// and visible linked ACMV elements with GetTotalTransform(), design-option, phase, and demolished checks.
/// </summary>
internal static class AutoTagScanner
{
    public static bool ValidateActiveView(View? view, out string reason)
    {
        if (view is null)
        {
            reason = "Open a floor plan, ceiling plan, section, or elevation view before running Auto Tag.";
            return false;
        }

        if (view.IsTemplate)
        {
            reason = $"The active view '{view.Name}' is a view template.\n\nOpen a floor plan, ceiling plan, section, or elevation view before running Auto Tag.";
            return false;
        }

        if (view.ViewType is ViewType.FloorPlan or ViewType.CeilingPlan or ViewType.Section or ViewType.Elevation)
        {
            reason = string.Empty;
            return true;
        }

        reason = $"Auto Tag works on floor plans, ceiling plans, sections, and elevations.\n\nThe active view '{view.Name}' ({view.ViewType}) cannot be auto-tagged. Open a floor plan, ceiling plan, section, or elevation view and try again.";
        return false;
    }

    public static bool CheckViewEditable(Document doc, View view, out string reason)
    {
        if (!doc.IsWorkshared)
        {
            reason = string.Empty;
            return true;
        }

        try
        {
            var checkout = WorksharingUtils.GetCheckoutStatus(doc, view.Id, out var owner);
            if (checkout == CheckoutStatus.OwnedByOtherUser)
            {
                var who = string.IsNullOrWhiteSpace(owner) ? "another user" : owner;
                reason = $"The active view '{view.Name}' is currently checked out by {who}.\n\nAsk them to relinquish or Sync with Central, then run Auto Tag again.";
                return false;
            }

            var updates = WorksharingUtils.GetModelUpdatesStatus(doc, view.Id);
            if (updates is ModelUpdatesStatus.UpdatedInCentral or ModelUpdatesStatus.DeletedInCentral)
            {
                reason = $"The active view '{view.Name}' has newer changes in the central model ({updates}).\n\nRun Reload Latest or Sync with Central first, then try Auto Tag again.";
                return false;
            }
        }
        catch (Exception ex)
        {
            CommandLog.Write($"Auto Tag: worksharing pre-check could not complete ({ex.Message}); proceeding with commit guard.");
        }

        reason = string.Empty;
        return true;
    }

    public static AutoTagViewScan ScanView(
        Document doc,
        View view,
        ICollection<ElementId> currentSelectionIds,
        Action<string>? onProgress = null)
    {
        var frame = new AutoTagViewFrame(view);
        var cropBox2D = view.CropBoxActive ? frame.ProjectBoundingBox(view.CropBox) : null;
        var hostViewPhaseId = ReadViewPhaseId(view);

        onProgress?.Invoke("Reading existing tags in the active view...");
        var (existingTagBoxes, existingTagPositionsByKey) = ScanExistingTags(doc, view, frame);

        onProgress?.Invoke("Scanning visible host ACMV elements...");
        var elementsByKey = new Dictionary<AutoTagElementKey, ScannedAutoTagElement>();
        var inputs = new List<AutoTagElementInput>();
        var pointAnchorsByKey = new Dictionary<AutoTagElementKey, XYZ>();
        var models = new List<AutoTagModelSource>();
        var linkNotes = new List<string>();

        var (hostVisibleCount, hostUntaggedCount) = ScanHostModel(
            doc, view, hostViewPhaseId, frame, cropBox2D,
            existingTagPositionsByKey, elementsByKey, inputs, pointAnchorsByKey);

        models.Add(new AutoTagModelSource(
            LinkInstanceId: AutoTagElementKey.HostLinkInstanceId,
            DisplayName: "Open model",
            UntaggedCount: hostUntaggedCount,
            TotalVisibleCount: hostVisibleCount,
            IsHost: true));

        var selectedHostKeys = currentSelectionIds
            .Select(id => AutoTagElementKey.Host(id.Value))
            .Where(elementsByKey.ContainsKey)
            .ToHashSet();

        onProgress?.Invoke("Scanning visible linked ACMV elements...");
        ScanLinkedModels(
            doc, view, hostViewPhaseId, frame, cropBox2D,
            existingTagPositionsByKey, elementsByKey, inputs, pointAnchorsByKey, models, linkNotes);

        onProgress?.Invoke("Reading loaded tag families...");
        var tagTypesByCategory = AutoTagElementExtractor.CollectLoadedTagTypes(doc);

        return new AutoTagViewScan(
            View: view,
            Frame: frame,
            CropBox2D: cropBox2D,
            AllInputs: inputs,
            ElementsByKey: elementsByKey,
            PointAnchorsByKey: pointAnchorsByKey,
            ExistingTagBoxes: existingTagBoxes,
            TagTypesByCategory: tagTypesByCategory,
            SelectedHostKeys: selectedHostKeys,
            Models: models,
            LinkNotes: linkNotes);
    }

    public static IReadOnlyList<AutoTagCategoryRowState> BuildDialogRows(
        AutoTagViewScan scan,
        AutoTagPreferences preferences)
    {
        var untaggedAll = new Dictionary<AutoTagCategory, int>();
        var untaggedSelected = new Dictionary<AutoTagCategory, int>();
        var untaggedByModel = new Dictionary<AutoTagCategory, Dictionary<long, int>>();

        foreach (var info in AutoTagCatalog.All)
        {
            untaggedAll[info.Category] = 0;
            untaggedSelected[info.Category] = 0;
            untaggedByModel[info.Category] = new Dictionary<long, int>();
        }

        foreach (var input in scan.AllInputs)
        {
            if (input.AlreadyTagged)
                continue;

            untaggedAll[input.Category]++;
            var modelDict = untaggedByModel[input.Category];
            modelDict[input.LinkInstanceId] = modelDict.GetValueOrDefault(input.LinkInstanceId) + 1;

            if (scan.SelectedHostKeys.Contains(input.Key))
                untaggedSelected[input.Category]++;
        }

        var rows = new List<AutoTagCategoryRowState>(AutoTagCatalog.All.Count);
        foreach (var info in AutoTagCatalog.All)
        {
            var options = scan.TagTypesByCategory.TryGetValue(info.Category, out var list)
                ? list
                : Array.Empty<AutoTagTypeOption>();
            preferences.SelectedTagTypeByCategory.TryGetValue(info.Key, out var lastUsedKey);
            var defaultIdx = AutoTagTypeSelector.ChooseDefaultTagTypeIndex(options, lastUsedKey);
            var countAll = untaggedAll[info.Category];
            var initialChecked = AutoTagTypeSelector.ComputeInitialChecked(info, countAll, options.Count > 0, preferences);

            rows.Add(new AutoTagCategoryRowState(
                Info: info,
                UntaggedCountAll: countAll,
                UntaggedCountSelected: untaggedSelected[info.Category],
                AvailableTagTypes: options,
                InitialSelectedTagTypeIndex: defaultIdx,
                InitialChecked: initialChecked,
                UntaggedCountByModel: untaggedByModel[info.Category]));
        }

        return rows;
    }

    private static (IReadOnlyList<AutoTagBox2D> Boxes, Dictionary<AutoTagElementKey, List<AutoTagPoint2D>> PositionsByKey) ScanExistingTags(
        Document doc,
        View view,
        AutoTagViewFrame frame)
    {
        var measurements = new List<ExistingTagMeasurement>();
        var positionsByKey = new Dictionary<AutoTagElementKey, List<AutoTagPoint2D>>();

        var viewTags = doc.CollectElements(view)
            .OfClass<IndependentTag>()
            .ToElements()
            .OfType<IndependentTag>();

        foreach (var tag in viewTags)
        {
            try
            {
                var fullBox = frame.ProjectBoundingBox(tag.get_BoundingBox(view));
                AutoTagPoint2D? head2D = null;
                try
                {
                    head2D = frame.Project(tag.TagHeadPosition);
                }
                catch (Exception)
                {
                    head2D = fullBox?.Center;
                }

                var hasLeader = false;
                try
                {
                    hasLeader = tag.HasLeader;
                }
                catch (Exception)
                {
                    hasLeader = false;
                }

                measurements.Add(new ExistingTagMeasurement(
                    TypeId: tag.GetTypeId().Value,
                    HasLeader: hasLeader,
                    HeadPosition2D: head2D,
                    FullBoundingBox2D: fullBox));

                var taggedRefs = tag.GetTaggedElementIds();
                if (taggedRefs is null)
                    continue;

                foreach (var lid in taggedRefs)
                {
                    AutoTagElementKey key;
                    if (lid.HostElementId != ElementId.InvalidElementId)
                    {
                        key = AutoTagElementKey.Host(lid.HostElementId.Value);
                    }
                    else if (lid.LinkInstanceId != ElementId.InvalidElementId
                             && lid.LinkedElementId != ElementId.InvalidElementId)
                    {
                        key = AutoTagElementKey.Linked(lid.LinkInstanceId.Value, lid.LinkedElementId.Value);
                    }
                    else
                    {
                        continue;
                    }

                    if (!positionsByKey.TryGetValue(key, out var posList))
                    {
                        posList = [];
                        positionsByKey[key] = posList;
                    }

                    if (head2D is not null)
                        posList.Add(head2D);
                }
            }
            catch (Exception ex)
            {
                CommandLog.Write($"Auto Tag: could not read existing tag {tag.Id.Value}: {ex.Message}");
            }
        }

        var obstacleBoxes = AutoTagPlacementSolver.BuildExistingTagObstacleBoxes(measurements, view.Scale);
        return (obstacleBoxes, positionsByKey);
    }

    private static (int VisibleCount, int UntaggedCount) ScanHostModel(
        Document doc,
        View view,
        ElementId hostViewPhaseId,
        AutoTagViewFrame frame,
        AutoTagBox2D? cropBox2D,
        Dictionary<AutoTagElementKey, List<AutoTagPoint2D>> existingTagPositionsByKey,
        Dictionary<AutoTagElementKey, ScannedAutoTagElement> elementsByKey,
        List<AutoTagElementInput> inputs,
        Dictionary<AutoTagElementKey, XYZ> pointAnchorsByKey)
    {
        var visibleElements = doc.CollectElements(view)
            .OfCategories(AutoTagRevitCategories.AllHostCategories)
            .Instances()
            .ToElements();

        var localCategoryById = new Dictionary<long, AutoTagCategory>();
        var localElements = new List<(AutoTagElementKey Key, Element Elem, AutoTagCategory Cat)>();

        foreach (var elem in visibleElements)
        {
            if (!IsElementEligible(elem, hostViewPhaseId))
                continue;
            if (elem.Category is null
                || !AutoTagRevitCategories.HostCategoryMap.TryGetValue(elem.Category.BuiltInCategory, out var cat))
            {
                continue;
            }

            var key = AutoTagElementKey.Host(elem.Id.Value);
            localCategoryById[elem.Id.Value] = cat;
            localElements.Add((key, elem, cat));
            elementsByKey[key] = new ScannedAutoTagElement(key, elem, cat, LinkInstance: null, Transform.Identity);
        }

        return AutoTagElementExtractor.BuildElementInputs(
            localElements,
            localCategoryById,
            AutoTagElementKey.HostLinkInstanceId,
            Transform.Identity,
            hostViewForBbox: view,
            frame,
            cropBox2D,
            existingTagPositionsByKey,
            inputs,
            pointAnchorsByKey);
    }

    private static void ScanLinkedModels(
        Document hostDoc,
        View view,
        ElementId hostViewPhaseId,
        AutoTagViewFrame frame,
        AutoTagBox2D? cropBox2D,
        Dictionary<AutoTagElementKey, List<AutoTagPoint2D>> existingTagPositionsByKey,
        Dictionary<AutoTagElementKey, ScannedAutoTagElement> elementsByKey,
        List<AutoTagElementInput> inputs,
        Dictionary<AutoTagElementKey, XYZ> pointAnchorsByKey,
        List<AutoTagModelSource> models,
        List<string> linkNotes)
    {
        var unloadedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nestedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var linkTypes = hostDoc.CollectElements()
                .OfClass<RevitLinkType>()
                .ToElements()
                .OfType<RevitLinkType>();

            foreach (var linkType in linkTypes)
            {
                try
                {
                    if (linkType.IsNestedLink)
                    {
                        nestedNames.Add(linkType.Name);
                        continue;
                    }

                    var status = linkType.GetLinkedFileStatus();
                    if (status != LinkedFileStatus.Loaded)
                        unloadedNames.Add($"{linkType.Name} ({status})");
                }
                catch (Exception ex)
                {
                    CommandLog.Write($"Auto Tag: could not read link type '{linkType.Name}': {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            CommandLog.Write($"Auto Tag: could not inspect link types: {ex.Message}");
        }

        IList<RevitLinkInstance> linkInstances;
        try
        {
            linkInstances = hostDoc.CollectElements()
                .OfClass<RevitLinkInstance>()
                .ToElements()
                .OfType<RevitLinkInstance>()
                .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(l => l.Id.Value)
                .ToList();
        }
        catch (Exception ex)
        {
            var note = $"Could not list linked models: {ex.Message}";
            linkNotes.Add(note);
            CommandLog.Write($"Auto Tag: {note}");
            return;
        }

        var nameTotals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var baseNames = new Dictionary<long, string>();
        foreach (var inst in linkInstances)
        {
            var baseName = GetLinkDisplayName(hostDoc, inst);
            baseNames[inst.Id.Value] = baseName;
            nameTotals[baseName] = nameTotals.GetValueOrDefault(baseName) + 1;
        }

        var nameSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var linkInst in linkInstances)
        {
            var baseName = baseNames[linkInst.Id.Value];
            var idx = nameSeen.GetValueOrDefault(baseName) + 1;
            nameSeen[baseName] = idx;
            var displayName = nameTotals[baseName] > 1 ? $"{baseName} [#{idx}]" : baseName;

            try
            {
                var linkType = linkInst.GetTypeId().ToElementOrDefault<RevitLinkType>(hostDoc);
                if (linkType is not null && linkType.IsNestedLink)
                {
                    nestedNames.Add(displayName);
                    continue;
                }

                var linkDoc = linkInst.GetLinkDocument();
                if (linkDoc is null)
                {
                    unloadedNames.Add(displayName);
                    continue;
                }

                try
                {
                    var childLinks = linkDoc.CollectElements()
                        .OfClass<RevitLinkInstance>()
                        .ToElements()
                        .OfType<RevitLinkInstance>();
                    foreach (var child in childLinks)
                        nestedNames.Add($"{child.Name} (inside {displayName})");
                }
                catch (Exception ex)
                {
                    CommandLog.Write($"Auto Tag: could not inspect nested links inside '{displayName}': {ex.Message}");
                }

                var linkTransform = linkInst.GetTotalTransform();
                var linkPhaseId = ResolveMappedLinkPhaseId(linkType, hostViewPhaseId);

                using var linkCollector = new FilteredElementCollector(hostDoc, view.Id, linkInst.Id);
                var visibleLinked = linkCollector
                    .OfCategories(AutoTagRevitCategories.AllHostCategories)
                    .Instances()
                    .ToElements();

                var localCategoryById = new Dictionary<long, AutoTagCategory>();
                var localElements = new List<(AutoTagElementKey Key, Element Elem, AutoTagCategory Cat)>();

                foreach (var elem in visibleLinked)
                {
                    if (!IsElementEligible(elem, linkPhaseId))
                        continue;
                    if (elem.Category is null
                        || !AutoTagRevitCategories.HostCategoryMap.TryGetValue(elem.Category.BuiltInCategory, out var cat))
                    {
                        continue;
                    }

                    var key = AutoTagElementKey.Linked(linkInst.Id.Value, elem.Id.Value);
                    localCategoryById[elem.Id.Value] = cat;
                    localElements.Add((key, elem, cat));
                    elementsByKey[key] = new ScannedAutoTagElement(key, elem, cat, linkInst, linkTransform);
                }

                var (visibleCount, untaggedCount) = AutoTagElementExtractor.BuildElementInputs(
                    localElements,
                    localCategoryById,
                    linkInst.Id.Value,
                    linkTransform,
                    hostViewForBbox: null,
                    frame,
                    cropBox2D,
                    existingTagPositionsByKey,
                    inputs,
                    pointAnchorsByKey);

                if (visibleCount > 0)
                {
                    models.Add(new AutoTagModelSource(
                        LinkInstanceId: linkInst.Id.Value,
                        DisplayName: displayName,
                        UntaggedCount: untaggedCount,
                        TotalVisibleCount: visibleCount,
                        IsHost: false));
                }
            }
            catch (Exception ex)
            {
                var note = $"Could not read linked model '{displayName}': {ex.Message}";
                linkNotes.Add(note);
                CommandLog.Write($"Auto Tag: {note}");
            }
        }

        if (unloadedNames.Count > 0)
            linkNotes.Add($"Unloaded link(s) skipped: {string.Join(", ", unloadedNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))}.");

        if (nestedNames.Count > 0)
            linkNotes.Add($"Nested link(s) are not tagged: {string.Join(", ", nestedNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))}.");
    }

    private static ElementId ReadViewPhaseId(View view)
    {
        try
        {
            return view.FindParameter(BuiltInParameter.VIEW_PHASE)?.AsElementId() ?? ElementId.InvalidElementId;
        }
        catch (Exception)
        {
            return ElementId.InvalidElementId;
        }
    }

    private static ElementId ResolveMappedLinkPhaseId(RevitLinkType? linkType, ElementId hostViewPhaseId)
    {
        if (linkType is null || hostViewPhaseId == ElementId.InvalidElementId)
            return ElementId.InvalidElementId;

        try
        {
            var phaseMap = linkType.GetPhaseMap();
            if (phaseMap is not null && phaseMap.TryGetValue(hostViewPhaseId, out var linkPhaseId))
                return linkPhaseId ?? ElementId.InvalidElementId;
        }
        catch (Exception)
        {
            // Link has no valid phase map; demolished and design-option checks still apply.
        }

        return ElementId.InvalidElementId;
    }

    private static bool IsElementEligible(Element elem, ElementId viewPhaseId)
    {
        if (elem.DemolishedPhaseId != ElementId.InvalidElementId)
            return false;

        if (elem.DesignOption is not null && !elem.DesignOption.IsPrimary)
            return false;

        if (viewPhaseId != ElementId.InvalidElementId)
        {
            try
            {
                var status = elem.GetPhaseStatus(viewPhaseId);
                if (status is ElementOnPhaseStatus.Demolished
                    or ElementOnPhaseStatus.Past
                    or ElementOnPhaseStatus.Future
                    or ElementOnPhaseStatus.Temporary)
                {
                    return false;
                }
            }
            catch (Exception)
            {
                // Phase status unavailable for this element; demolished check above still applies.
            }
        }

        return true;
    }

    private static string GetLinkDisplayName(Document hostDoc, RevitLinkInstance linkInstance)
    {
        var linkDoc = linkInstance.GetLinkDocument();
        if (linkDoc is not null && !string.IsNullOrWhiteSpace(linkDoc.Title))
            return linkDoc.Title.Trim();

        var linkType = linkInstance.GetTypeId().ToElementOrDefault<RevitLinkType>(hostDoc);
        if (linkType is not null && !string.IsNullOrWhiteSpace(linkType.Name))
            return linkType.Name.Trim();

        var name = linkInstance.Name;
        var colon = name.IndexOf(':');
        return (colon > 0 ? name[..colon] : name).Trim();
    }
}
