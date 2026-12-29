using System.Globalization;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.ModelCheck;

/// <summary>
/// Pure-logic evaluators for Rules 10 (TAG), 11 (DUPLICATE), and 12 (MATERIAL).
/// Zero Revit API dependency.
/// </summary>
internal static class ModelCheckViewAndAssetRules
{
    // Rule 10: TAG
    public static RuleEvalOutcome EvaluateTag(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        IReadOnlyList<PlanViewTagSnapshot> selectedPlanViews,
        ModelCheckConfig cfg,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome();

        if (selectedPlanViews.Count == 0)
        {
            outcome.RuleNotChecked = true;
            const string reason = "No plan views chosen for tag check.";
            outcome.Reasons.Add(reason);
            outcome.NotCheckedItems.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.NoTagViewsSelected,
                ModelCheckRuleId.TAG,
                "Scope",
                0,
                "RULE:TAG:NOVIEWS",
                "Plan Views",
                reason));
            return outcome;
        }

        var taggableCats = cfg.TaggableCategories
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (taggableCats.Count == 0)
        {
            outcome.RuleNotChecked = true;
            const string reason = "Taggable category list is empty in config (ModelCheck.TaggableCategories).";
            outcome.Reasons.Add(reason);
            outcome.NotCheckedItems.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.ConfigEmpty,
                ModelCheckRuleId.TAG,
                "Config",
                0,
                "RULE:TAG:CONFIG",
                "Plan Views",
                reason));
            return outcome;
        }

        var elemByIdKey = new Dictionary<string, ModelCheckElementSnapshot>(StringComparer.Ordinal);
        foreach (var e in elements)
        {
            if (taggableCats.Contains(e.CategoryKey))
                elemByIdKey[ClashKeyGenerator.BuildElementIdKey(e.ModelKey, e.ElementId)] = e;
        }

        foreach (var view in selectedPlanViews)
        {
            ct.ThrowIfCancellationRequested();

            var taggedSet = view.TaggedElementIdKeys is HashSet<string> hs
                ? hs
                : new HashSet<string>(view.TaggedElementIdKeys, StringComparer.Ordinal);

            var visibleInViewCount = 0;
            foreach (var visIdKey in view.VisibleElementIdKeys)
            {
                if (!elemByIdKey.TryGetValue(visIdKey, out var elem))
                    continue;

                visibleInViewCount++;
                outcome.ElementsInScope++;
                outcome.ElementsChecked++;

                if (!taggedSet.Contains(visIdKey))
                {
                    outcome.Findings.Add(new RawRuleFinding(
                        ModelCheckRuleId.TAG,
                        ModelCheckSeverity.Warning,
                        elem,
                        $"VIEW:{view.ViewId}",
                        "TAG_MISSING",
                        view.ViewName,
                        $"UNTAGGED|{view.ViewId}|{view.ViewName}",
                        $"Visible {elem.CategoryDisplayName} is untagged in plan view '{view.ViewName}'."));
                }
            }

            if (visibleInViewCount == 0)
            {
                var detail = $"Plan view '{view.ViewName}' has 0 visible taggable ACMV elements in scope.";
                outcome.Reasons.Add(detail);
                outcome.NotCheckedItems.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.EmptyScope,
                    ModelCheckRuleId.TAG,
                    view.ViewName,
                    view.ViewId,
                    $"VIEW:{view.ViewId}",
                    "Plan View",
                    detail));
            }
        }

        return outcome;
    }

    // Rule 11: DUPLICATE (reuses Core DuplicateDetector)
    public static RuleEvalOutcome EvaluateDuplicate(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig cfg,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome { ElementsInScope = elements.Count };
        var checkable = new List<ModelCheckElementSnapshot>(elements.Count);

        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            if (e.BoundingBoxMm is null)
            {
                outcome.ElementsNotChecked++;
                outcome.NotCheckedItems.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.MissingGeometryOrData,
                    ModelCheckRuleId.DUPLICATE,
                    e.ModelDisplayName,
                    e.ElementId,
                    e.UniqueId,
                    e.CategoryDisplayName,
                    $"Cannot check duplicates for Element {e.ElementId}: no bounding box."));
                continue;
            }

            checkable.Add(e);
            outcome.ElementsChecked++;
        }

        var pairs = DuplicateDetector.FindDuplicates(
            checkable,
            e => e.BoundingBoxMm is null
                ? null
                : new DuplicateCandidate(
                    ClashKeyGenerator.NormalizeModelKey(e.ModelKey),
                    e.UniqueId,
                    e.CategoryKey,
                    e.SizeDisplay,
                    e.NominalSizeMm,
                    e.BoundingBoxMm),
            cfg.DuplicatePositionToleranceMm,
            cfg.DuplicateSizeToleranceMm);

        foreach (var pair in pairs)
        {
            ct.ThrowIfCancellationRequested();

            var keyA = ClashKeyGenerator.BuildElementKey(pair.First.ModelKey, pair.First.UniqueId);
            var keyB = ClashKeyGenerator.BuildElementKey(pair.Second.ModelKey, pair.Second.UniqueId);
            var (first, second) = string.CompareOrdinal(keyA, keyB) <= 0
                ? (pair.First, pair.Second)
                : (pair.Second, pair.First);

            var measured = string.Create(CultureInfo.InvariantCulture, $"Offset {pair.CenterOffsetMm:0.0} mm");
            outcome.Findings.Add(new RawRuleFinding(
                ModelCheckRuleId.DUPLICATE,
                ModelCheckSeverity.Warning,
                first,
                $"DUP|{second.ModelKey}:{second.UniqueId}",
                "DUPLICATE_ELEMENT",
                measured,
                string.Create(CultureInfo.InvariantCulture, $"DUP|{pair.CenterOffsetMm:0.0}|{first.SizeDisplay}"),
                string.Create(CultureInfo.InvariantCulture,
                    $"Duplicate {first.CategoryDisplayName} ({first.SizeDisplay}) overlaps Element {second.ElementId} [{second.ModelDisplayName}] (center offset {pair.CenterOffsetMm:0.0} mm)."),
                SecondaryElementId: second.ElementId,
                SecondaryModelDisplayName: second.ModelDisplayName,
                RegionBoxMm: pair.RegionBoxMm));
        }

        return outcome;
    }

    // Rule 12: MATERIAL
    public static RuleEvalOutcome EvaluateMaterial(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig cfg,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome { ElementsInScope = elements.Count };
        var allowedMaterials = cfg.AllowedMaterials
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var hasAllowedList = allowedMaterials.Count > 0;
        if (!hasAllowedList)
        {
            outcome.RuleNotChecked = true;
            const string reason = "Allowed materials list is empty in config (ModelCheck.AllowedMaterials); allowed-material check not performed.";
            outcome.Reasons.Add(reason);
            outcome.NotCheckedItems.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.AllowListEmpty,
                ModelCheckRuleId.MATERIAL,
                "Config",
                0,
                "RULE:MATERIAL:ALLOWLIST",
                "All Categories",
                reason));
        }

        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            if (!e.HasMaterialParameter)
            {
                if (hasAllowedList)
                    outcome.ElementsChecked++;
                else
                    outcome.ElementsNotChecked++;
                continue;
            }

            var mat = (e.MaterialName ?? string.Empty).Trim();
            var isMissing = string.IsNullOrWhiteSpace(mat)
                || mat.Equals("<By Category>", StringComparison.OrdinalIgnoreCase);

            if (isMissing)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.MATERIAL,
                    ModelCheckSeverity.Warning,
                    e,
                    "MISSING",
                    "MATERIAL_MISSING",
                    "Missing",
                    "MAT_MISSING",
                    $"Material parameter exists on {e.CategoryDisplayName} but no material is assigned."));
            }
            else if (hasAllowedList && !allowedMaterials.Contains(mat))
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.MATERIAL,
                    ModelCheckSeverity.Error,
                    e,
                    "NOT_ALLOWED",
                    "MATERIAL_NOT_ALLOWED",
                    mat,
                    $"MAT_NOT_ALLOWED|{mat}",
                    $"Material '{mat}' is not on the configured allowed materials list."));
            }

            if (hasAllowedList)
                outcome.ElementsChecked++;
            else
                outcome.ElementsNotChecked++;
        }

        return outcome;
    }
}
