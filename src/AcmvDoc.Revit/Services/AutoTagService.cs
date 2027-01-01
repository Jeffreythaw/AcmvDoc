using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;
using AcmvDoc.Commands;
using AcmvDoc.Core.AutoTag;

namespace AcmvDoc.Revit.Services;

/// <summary>
/// Batched tag placer for Auto Tag (host and linked models).
/// Never modifies, moves, or pins model elements, and never loads families.
/// </summary>
internal static class AutoTagService
{
    public static bool ValidateActiveView(View? view, out string reason) =>
        AutoTagScanner.ValidateActiveView(view, out reason);

    public static bool CheckViewEditable(Document doc, View view, out string reason) =>
        AutoTagScanner.CheckViewEditable(doc, view, out reason);

    public static AutoTagViewScan ScanView(
        Document doc,
        View view,
        ICollection<ElementId> currentSelectionIds,
        Action<string>? onProgress = null) =>
        AutoTagScanner.ScanView(doc, view, currentSelectionIds, onProgress);

    public static IReadOnlyList<AutoTagCategoryRowState> BuildDialogRows(
        AutoTagViewScan scan,
        AutoTagPreferences preferences) =>
        AutoTagScanner.BuildDialogRows(scan, preferences);

    public static AutoTagExecutionResult Execute(
        Document doc,
        AutoTagViewScan scan,
        IReadOnlyList<AutoTagCategoryChoice> choices,
        bool selectedElementsOnly,
        IReadOnlySet<long>? selectedModelIds = null,
        Action<string>? onProgress = null)
    {
        var symbolIdByCategory = choices.ToDictionary(c => c.Category, c => new ElementId(c.SymbolId));
        var chosenCategories = symbolIdByCategory.Keys.ToHashSet();

        var filteredInputs = scan.AllInputs
            .Where(i => chosenCategories.Contains(i.Category))
            .Where(i => selectedElementsOnly
                ? scan.SelectedHostKeys.Contains(i.Key)
                : (selectedModelIds is null || selectedModelIds.Contains(i.LinkInstanceId)))
            .ToList();

        onProgress?.Invoke($"Planning tags for {filteredInputs.Count} element(s)...");
        var plan = AutoTagPlanner.Plan(filteredInputs, scan.View.Scale, scan.CropBox2D);

        var addedByCategory = new Dictionary<AutoTagCategory, int>();
        var blankByCategory = new Dictionary<AutoTagCategory, int>();
        var partlyBlankByCategory = new Dictionary<AutoTagCategory, int>();
        var warnings = new List<string>(scan.LinkNotes);
        var createdTagIds = new List<ElementId>();

        if (plan.Targets.Count == 0)
        {
            var emptySummary = new AutoTagRunSummary(
                ViewName: scan.View.Name,
                AddedByCategory: addedByCategory,
                SkippedByReason: plan.SkippedCounts,
                BlankByCategory: blankByCategory,
                CheckPositionCount: 0,
                FailedCount: 0,
                Warnings: warnings,
                PartlyBlankByCategory: partlyBlankByCategory);
            return new AutoTagExecutionResult(emptySummary, createdTagIds);
        }

        var failedCount = 0;
        var checkPositionCount = 0;

        using var tx = new Transaction(doc, "ACMV Auto Tag");
        try
        {
            tx.Start();
            tx.SetFailureHandlingOptions(
                tx.GetFailureHandlingOptions().SetFailuresPreprocessor(new TagWarningCollector(warnings)));

            // Activate selected tag symbols once before creating tags
            foreach (var symId in symbolIdByCategory.Values.Distinct())
            {
                var symbol = symId.ToElementOrDefault<FamilySymbol>(doc);
                if (symbol is not null && !symbol.IsActive)
                    symbol.Activate();
            }

            // Pass 1: Create all tags in one batch without per-tag regeneration
            onProgress?.Invoke($"Placing {plan.Targets.Count} tag(s)...");
            var createdEntries = new List<CreatedTagEntry>(plan.Targets.Count);

            for (var i = 0; i < plan.Targets.Count; i++)
            {
                var target = plan.Targets[i];
                if (!scan.ElementsByKey.TryGetValue(target.Key, out var scannedElem))
                {
                    failedCount++;
                    continue;
                }

                var symbolId = symbolIdByCategory[target.Category];
                var anchor3D = ResolveTargetAnchor3D(scannedElem, target, scan.PointAnchorsByKey);
                if (anchor3D is null)
                {
                    failedCount++;
                    continue;
                }

                Reference elemRef;
                try
                {
                    elemRef = scannedElem.LinkInstance is not null
                        ? new Reference(scannedElem.Element).CreateLinkReference(scannedElem.LinkInstance)
                        : new Reference(scannedElem.Element);
                }
                catch (Exception ex)
                {
                    failedCount++;
                    CommandLog.Write($"Auto Tag: could not create tag reference for {target.Key} ({target.Category}): {ex.Message}");
                    continue;
                }

                IndependentTag? tag = null;
                try
                {
                    var orientation = target.PreferModelOrientation
                        ? TagOrientation.AnyModelDirection
                        : TagOrientation.Horizontal;

                    try
                    {
                        tag = IndependentTag.Create(
                            doc,
                            symbolId,
                            scan.View.Id,
                            elemRef,
                            addLeader: false,
                            orientation,
                            anchor3D);
                    }
                    catch (Autodesk.Revit.Exceptions.ArgumentException) when (orientation == TagOrientation.AnyModelDirection)
                    {
                        // Tag family does not allow model-aligned orientation; fall back cleanly to Horizontal.
                        tag = IndependentTag.Create(
                            doc,
                            symbolId,
                            scan.View.Id,
                            elemRef,
                            addLeader: false,
                            TagOrientation.Horizontal,
                            anchor3D);
                    }
                }
                catch (Exception ex)
                {
                    failedCount++;
                    CommandLog.Write($"Auto Tag: failed to tag {target.Key} ({target.Category}): {ex.Message}");
                    continue;
                }

                if (tag is null)
                {
                    failedCount++;
                    continue;
                }

                if (target.PreferModelOrientation)
                    AlignWithRun(doc, tag, target.Tangent2D);

                createdEntries.Add(new CreatedTagEntry(tag, target, elemRef, anchor3D));
                createdTagIds.Add(tag.Id);
                addedByCategory[target.Category] = addedByCategory.GetValueOrDefault(target.Category) + 1;
            }

            if (createdEntries.Count > 0)
            {
                // Single batched regeneration to compute real view bounding boxes and TagText for all new tags
                onProgress?.Invoke($"Measuring {createdEntries.Count} tag(s) and checking overlaps...");
                doc.Regenerate();

                var fallbackW = AutoTagPlacementSolver.FallbackTagWidthPaperMm * Math.Max(1, scan.View.Scale);
                var fallbackH = AutoTagPlacementSolver.FallbackTagHeightPaperMm * Math.Max(1, scan.View.Scale);
                var requests = new List<AutoTagPlacementRequest>(createdEntries.Count);
                var headOffsets = new List<AutoTagPoint2D>(createdEntries.Count);

                for (var i = 0; i < createdEntries.Count; i++)
                {
                    var entry = createdEntries[i];
                    var tag = entry.Tag;

                    // Classify blank vs partly blank tag text (never delete tags; report both with parameter hints)
                    try
                    {
                        var textStatus = AutoTagSummaryFormatter.ClassifyTagText(tag.TagText);
                        if (textStatus == AutoTagTextStatus.Blank)
                        {
                            blankByCategory[entry.Target.Category] =
                                blankByCategory.GetValueOrDefault(entry.Target.Category) + 1;
                        }
                        else if (textStatus == AutoTagTextStatus.PartlyBlank)
                        {
                            partlyBlankByCategory[entry.Target.Category] =
                                partlyBlankByCategory.GetValueOrDefault(entry.Target.Category) + 1;
                        }
                    }
                    catch (Exception ex)
                    {
                        CommandLog.Write($"Auto Tag: could not read TagText for tag {tag.Id.Value}: {ex.Message}");
                    }

                    var bbox2D = scan.Frame.ProjectBoundingBox(tag.get_BoundingBox(scan.View));
                    var widthMm = bbox2D is { WidthMm: > 1.0 } ? bbox2D.WidthMm : fallbackW;
                    var heightMm = bbox2D is { HeightMm: > 1.0 } ? bbox2D.HeightMm : fallbackH;

                    var headOffset = new AutoTagPoint2D(0, 0);
                    if (bbox2D is not null)
                    {
                        try
                        {
                            var currentHead2D = scan.Frame.Project(tag.TagHeadPosition);
                            headOffset = new AutoTagPoint2D(
                                currentHead2D.UMm - bbox2D.Center.UMm,
                                currentHead2D.VMm - bbox2D.Center.VMm);
                        }
                        catch (Exception)
                        {
                            headOffset = new AutoTagPoint2D(0, 0);
                        }
                    }

                    headOffsets.Add(headOffset);
                    requests.Add(new AutoTagPlacementRequest(
                        Index: i,
                        Anchor2D: entry.Target.Anchor2D,
                        TagWidthMm: widthMm,
                        TagHeightMm: heightMm,
                        Tangent2D: entry.Target.Tangent2D,
                        ElementHalfThicknessMm: entry.Target.ElementHalfThicknessMm,
                        IsLinearRun: entry.Target.PreferModelOrientation));
                }

                var decisions = AutoTagPlacementSolver.Solve(
                    requests,
                    scan.ExistingTagBoxes,
                    scan.View.Scale,
                    scan.CropBox2D);

                // Pass 2: Move only tags that need offsetting off the element and attach leaders
                var moveCount = decisions.Count(d => d.NeedsLeader);
                if (moveCount > 0)
                    onProgress?.Invoke($"Adjusting {moveCount} tag position(s) to avoid overlaps...");

                for (var i = 0; i < decisions.Count; i++)
                {
                    var decision = decisions[i];
                    var entry = createdEntries[decision.Index];
                    var countedCheckPos = false;
                    if (decision.CheckPosition)
                    {
                        checkPositionCount++;
                        countedCheckPos = true;
                    }

                    if (!decision.NeedsLeader)
                        continue;

                    try
                    {
                        var offset = headOffsets[decision.Index];
                        var desiredHead2D = new AutoTagPoint2D(
                            decision.HeadPosition2D.UMm + offset.UMm,
                            decision.HeadPosition2D.VMm + offset.VMm);
                        var depthFt = scan.Frame.DepthFeet(entry.Anchor3D);
                        var head3D = scan.Frame.Unproject(desiredHead2D, depthFt);

                        entry.Tag.HasLeader = true;
                        if (entry.Tag.CanLeaderEndConditionBeAssigned(LeaderEndCondition.Free))
                        {
                            entry.Tag.LeaderEndCondition = LeaderEndCondition.Free;
                            try
                            {
                                // Always pass the exact same reference (host or link reference) used to create the tag.
                                entry.Tag.SetLeaderEnd(entry.ElementRef, entry.Anchor3D);
                            }
                            catch (Exception ex)
                            {
                                CommandLog.Write($"Auto Tag: SetLeaderEnd fallback for tag {entry.Tag.Id.Value}: {ex.Message}");
                            }
                        }

                        entry.Tag.TagHeadPosition = head3D;
                    }
                    catch (Exception ex)
                    {
                        if (!countedCheckPos)
                            checkPositionCount++;
                        CommandLog.Write($"Auto Tag: could not offset tag {entry.Tag.Id.Value}: {ex.Message}");
                    }
                }
            }

            var status = tx.Commit();
            if (status != TransactionStatus.Committed)
            {
                var reason = doc.IsWorkshared
                    ? "Revit could not commit the Auto Tag changes (status: " + status + "). In a workshared model, check whether another user owns this view or workset, then sync and try again."
                    : $"Revit could not commit the Auto Tag changes (status: {status}). No tags were added.";
                throw new InvalidOperationException(reason);
            }
        }
        catch (Exception)
        {
            if (tx.HasStarted() && !tx.HasEnded())
                tx.RollBack();
            throw;
        }

        var summary = new AutoTagRunSummary(
            ViewName: scan.View.Name,
            AddedByCategory: addedByCategory,
            SkippedByReason: plan.SkippedCounts,
            BlankByCategory: blankByCategory,
            CheckPositionCount: checkPositionCount,
            FailedCount: failedCount,
            Warnings: warnings,
            PartlyBlankByCategory: partlyBlankByCategory);

        return new AutoTagExecutionResult(summary, createdTagIds);
    }

    /// <summary>A model-direction tag starts at angle zero, so it must be turned to follow the duct or pipe.</summary>
    private static void AlignWithRun(Document doc, IndependentTag tag, AutoTagPoint2D tangent)
    {
        try
        {
            // Families with "Rotate with component" already turn themselves.
            var family = tag.GetTypeId().ToElementOrDefault<FamilySymbol>(doc)?.Family;
            if (family?.get_Parameter(BuiltInParameter.FAMILY_ROTATE_WITH_COMPONENT)?.AsInteger() == 1
                || tag.TagOrientation != TagOrientation.AnyModelDirection)
                return;

            tag.RotationAngle = Math.Atan2(tangent.VMm, tangent.UMm);
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException ex)
        {
            CommandLog.Write($"Auto Tag: tag {tag.Id.Value} stays horizontal: {ex.Message}");
        }
    }

    private static XYZ? ResolveTargetAnchor3D(
        ScannedAutoTagElement scanned,
        AutoTagTarget target,
        IReadOnlyDictionary<AutoTagElementKey, XYZ> pointAnchorsByKey)
    {
        if (scanned.Element.Location is LocationCurve { Curve: { } curve })
        {
            var t = Math.Clamp(target.NormalizedParameter, 0.0, 1.0);
            var localPt = curve.Evaluate(t, normalized: true);
            return scanned.ModelToHostTransform.OfPoint(localPt);
        }

        return pointAnchorsByKey.TryGetValue(target.Key, out var pt) ? pt : null;
    }

    private sealed record CreatedTagEntry(
        IndependentTag Tag,
        AutoTagTarget Target,
        Reference ElementRef,
        XYZ Anchor3D);

    private sealed class TagWarningCollector(List<string> warnings) : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
        {
            var found = failuresAccessor.GetFailureMessages()
                .Where(f => f.GetSeverity() == FailureSeverity.Warning)
                .ToList();
            foreach (var text in found.Select(f => f.GetDescriptionText()).Distinct())
                warnings.Add($"Revit: {text}");
            foreach (var failure in found)
                failuresAccessor.DeleteWarning(failure);
            return FailureProcessingResult.Continue;
        }
    }
}
