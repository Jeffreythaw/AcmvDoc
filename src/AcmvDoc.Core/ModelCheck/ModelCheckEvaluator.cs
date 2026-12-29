using System.Globalization;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.ModelCheck;

/// <summary>
/// Pure-logic ACMV Model Check evaluation engine (zero Revit API dependency).
/// Runs enabled rules in order, converts any exception into Not Checked with reason (never swallows),
/// handles user cancellation gracefully, groups findings by same rule + same type, resolves saved
/// review statuses (resetting to New when measured values change), and enforces coverage invariants.
/// </summary>
public static class ModelCheckEvaluator
{
    public static ModelCheckReport Evaluate(
        ModelCheckInput input,
        ModelCheckRunOptions options,
        ModelCheckStatusStore? existingStatuses = null,
        CancellationToken cancellationToken = default,
        Action<int, int, string>? progressCallback = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);

        var cfg = options.Config ?? ModelCheckConfig.CreateDefault();
        var notChecked = new List<ModelCheckNotCheckedItem>(input.PreExistingNotChecked);

        // Deduplicate elements by (ModelKey, UniqueId)
        var uniqueElements = new List<ModelCheckElementSnapshot>(input.Elements.Count);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in input.Elements)
        {
            var key = ClashKeyGenerator.BuildElementKey(e.ModelKey, e.UniqueId);
            if (seenKeys.Add(key))
                uniqueElements.Add(e);
        }

        if (uniqueElements.Count == 0)
        {
            notChecked.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.EmptyScope,
                null,
                "Scope",
                0,
                "SCOPE:EMPTY",
                "Scope",
                "No ACMV elements were found in the selected scope. Empty scope is not a pass."));
        }

        var ruleCoverages = new List<RuleCoverageRecord>(ModelCheckRuleCatalog.AllRules.Count);
        var rawFindings = new List<RawRuleFinding>();
        var enabledRuleList = ModelCheckRuleCatalog.AllRules
            .Where(r => options.EnabledRules.Contains(r.Id))
            .ToList();

        var totalSteps = Math.Max(1, enabledRuleList.Count);
        var step = 0;
        var wasCancelled = false;

        foreach (var ruleInfo in ModelCheckRuleCatalog.AllRules)
        {
            if (!options.EnabledRules.Contains(ruleInfo.Id))
            {
                ruleCoverages.Add(new RuleCoverageRecord(
                    ruleInfo.Id,
                    ruleInfo.Code,
                    ruleInfo.Name,
                    Enabled: false,
                    Status: RuleCoverageStatus.Disabled,
                    ElementsInScope: 0,
                    ElementsChecked: 0,
                    ElementsNotChecked: 0,
                    ErrorCount: 0,
                    WarningCount: 0,
                    UncertainCount: 0,
                    Reasons: ["Rule disabled in setup."]));
                continue;
            }

            if (wasCancelled || cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                const string cancelReason = "Check was cancelled by user before this rule completed.";
                notChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.CancelledByUser,
                    ruleInfo.Id,
                    "Scope",
                    0,
                    $"CANCEL:{ruleInfo.Code}",
                    ruleInfo.Name,
                    cancelReason));

                ruleCoverages.Add(new RuleCoverageRecord(
                    ruleInfo.Id,
                    ruleInfo.Code,
                    ruleInfo.Name,
                    Enabled: true,
                    Status: RuleCoverageStatus.NotChecked,
                    ElementsInScope: uniqueElements.Count,
                    ElementsChecked: 0,
                    ElementsNotChecked: uniqueElements.Count,
                    ErrorCount: 0,
                    WarningCount: 0,
                    UncertainCount: 0,
                    Reasons: [cancelReason]));
                continue;
            }

            step++;
            progressCallback?.Invoke(step, totalSteps, $"Running rule {ruleInfo.Code}: {ruleInfo.Name}...");

            if (uniqueElements.Count == 0)
            {
                ruleCoverages.Add(new RuleCoverageRecord(
                    ruleInfo.Id,
                    ruleInfo.Code,
                    ruleInfo.Name,
                    Enabled: true,
                    Status: RuleCoverageStatus.NotChecked,
                    ElementsInScope: 0,
                    ElementsChecked: 0,
                    ElementsNotChecked: 0,
                    ErrorCount: 0,
                    WarningCount: 0,
                    UncertainCount: 0,
                    Reasons: ["Empty scope: 0 ACMV elements in scope."]));
                continue;
            }

            try
            {
                var outcome = RunRule(ruleInfo.Id, uniqueElements, input.SelectedPlanViews, cfg, cancellationToken);
                rawFindings.AddRange(outcome.Findings);
                notChecked.AddRange(outcome.NotCheckedItems);

                var errCount = outcome.Findings.Count(f => f.Severity == ModelCheckSeverity.Error);
                var warnCount = outcome.Findings.Count(f => f.Severity == ModelCheckSeverity.Warning);
                var uncCount = outcome.Findings.Count(f => f.Severity == ModelCheckSeverity.Uncertain);

                var status = DetermineRuleStatus(outcome);
                var reasons = BuildRuleReasons(outcome);

                ruleCoverages.Add(new RuleCoverageRecord(
                    ruleInfo.Id,
                    ruleInfo.Code,
                    ruleInfo.Name,
                    Enabled: true,
                    Status: status,
                    ElementsInScope: outcome.ElementsInScope,
                    ElementsChecked: outcome.ElementsChecked,
                    ElementsNotChecked: outcome.ElementsNotChecked,
                    ErrorCount: errCount,
                    WarningCount: warnCount,
                    UncertainCount: uncCount,
                    Reasons: reasons));
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
                const string cancelReason = "Check was cancelled by user mid-rule.";
                notChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.CancelledByUser,
                    ruleInfo.Id,
                    "Scope",
                    0,
                    $"CANCEL:{ruleInfo.Code}",
                    ruleInfo.Name,
                    cancelReason));

                ruleCoverages.Add(new RuleCoverageRecord(
                    ruleInfo.Id,
                    ruleInfo.Code,
                    ruleInfo.Name,
                    Enabled: true,
                    Status: RuleCoverageStatus.NotChecked,
                    ElementsInScope: uniqueElements.Count,
                    ElementsChecked: 0,
                    ElementsNotChecked: uniqueElements.Count,
                    ErrorCount: 0,
                    WarningCount: 0,
                    UncertainCount: 0,
                    Reasons: [cancelReason]));
            }
            catch (Exception ex)
            {
                // Lesson from v0.3: turn exceptions into Not Checked with a reason; never swallow them.
                var reason = $"Rule {ruleInfo.Code} failed with exception: {ex.Message}";
                notChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.RuleEvaluationError,
                    ruleInfo.Id,
                    "Engine",
                    0,
                    $"ERROR:{ruleInfo.Code}",
                    ruleInfo.Name,
                    reason));

                ruleCoverages.Add(new RuleCoverageRecord(
                    ruleInfo.Id,
                    ruleInfo.Code,
                    ruleInfo.Name,
                    Enabled: true,
                    Status: RuleCoverageStatus.NotChecked,
                    ElementsInScope: uniqueElements.Count,
                    ElementsChecked: 0,
                    ElementsNotChecked: uniqueElements.Count,
                    ErrorCount: 0,
                    WarningCount: 0,
                    UncertainCount: 0,
                    Reasons: [reason]));
            }
        }

        // Convert raw findings to full ModelCheckFinding records with status resolution
        var materialized = new List<ModelCheckFinding>(rawFindings.Count);
        foreach (var raw in rawFindings)
        {
            var e = raw.Element;
            var findingKey = BuildFindingKey(raw.RuleId, e.ModelKey, e.UniqueId, raw.SubKey);
            var (status, wasReset, updatedBy, updatedAt, statusReason) = ModelCheckStatusManager.ResolveForFinding(
                existingStatuses,
                findingKey,
                raw.MeasuredSignature);

            var box = raw.RegionBoxMm ?? e.BoundingBoxMm;
            var grid = box is not null
                ? ClashGroupingEngine.FindNearestGridLabel(box, input.HostGrids)
                : "-";

            var message = wasReset
                ? $"{raw.Message} [Status reset to New: measured value changed]"
                : raw.Message;

            materialized.Add(new ModelCheckFinding(
                FindingKey: findingKey,
                GroupId: string.Empty,
                RuleId: raw.RuleId,
                Severity: raw.Severity,
                Status: status,
                StatusResetDueToChange: wasReset,
                UpdatedBy: updatedBy,
                UpdatedAtUtc: updatedAt,
                StatusReason: statusReason,
                ModelKey: ClashKeyGenerator.NormalizeModelKey(e.ModelKey),
                ModelDisplayName: e.ModelDisplayName,
                ElementId: e.ElementId,
                UniqueId: e.UniqueId,
                SecondaryElementId: raw.SecondaryElementId,
                SecondaryModelDisplayName: raw.SecondaryModelDisplayName,
                CategoryKey: e.CategoryKey,
                CategoryDisplayName: e.CategoryDisplayName,
                FamilyAndType: string.IsNullOrWhiteSpace(e.FamilyAndType) ? "(unnamed)" : e.FamilyAndType,
                LevelName: string.IsNullOrWhiteSpace(e.LevelName) ? "Unassigned" : e.LevelName,
                GridLocation: grid,
                IssueCode: raw.IssueCode,
                MeasuredValue: raw.MeasuredValue,
                MeasuredSignature: raw.MeasuredSignature,
                Message: message,
                RegionBoxMm: box));
        }

        // Group same rule + same type
        var (groupedFindings, groups) = GroupByRuleAndType(materialized);

        var coverage = ModelCheckCoverageFormatter.BuildSummary(
            totalElementsInScope: uniqueElements.Count,
            ruleCoverages: ruleCoverages,
            notCheckedItems: notChecked,
            findings: groupedFindings,
            skippedDemolishedCount: input.SkippedDemolishedCount,
            skippedNonPrimaryDesignOptionCount: input.SkippedNonPrimaryDesignOptionCount,
            wasCancelled: wasCancelled);

        return new ModelCheckReport(
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Options: options,
            Coverage: coverage,
            Findings: groupedFindings,
            Groups: groups,
            NotCheckedItems: notChecked);
    }

    public static string BuildFindingKey(
        ModelCheckRuleId ruleId,
        string modelKey,
        string uniqueId,
        string subKey)
    {
        var elemKey = ClashKeyGenerator.BuildElementKey(modelKey, uniqueId);
        return $"{ruleId}|{elemKey}|{subKey}";
    }

    private static RuleEvalOutcome RunRule(
        ModelCheckRuleId ruleId,
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        IReadOnlyList<PlanViewTagSnapshot> planViews,
        ModelCheckConfig cfg,
        CancellationToken ct) => ruleId switch
    {
        ModelCheckRuleId.FAMILY => ModelCheckGeometryRules.EvaluateFamily(elements, cfg, ct),
        ModelCheckRuleId.ELBOW => ModelCheckGeometryRules.EvaluateElbow(elements, cfg, ct),
        ModelCheckRuleId.SIZE => ModelCheckGeometryRules.EvaluateSize(elements, cfg, ct),
        ModelCheckRuleId.CONNECTION => ModelCheckNetworkRules.EvaluateConnection(elements, cfg, ct),
        ModelCheckRuleId.SYSTEM => ModelCheckNetworkRules.EvaluateSystem(elements, ct),
        ModelCheckRuleId.FLOW => ModelCheckNetworkRules.EvaluateFlow(elements, ct),
        ModelCheckRuleId.PARAMETER => ModelCheckDataRules.EvaluateParameter(elements, cfg, ct),
        ModelCheckRuleId.INSULATION => ModelCheckDataRules.EvaluateInsulation(elements, cfg, ct),
        ModelCheckRuleId.LEVEL => ModelCheckDataRules.EvaluateLevel(elements, cfg, ct),
        ModelCheckRuleId.TAG => ModelCheckViewAndAssetRules.EvaluateTag(elements, planViews, cfg, ct),
        ModelCheckRuleId.DUPLICATE => ModelCheckViewAndAssetRules.EvaluateDuplicate(elements, cfg, ct),
        ModelCheckRuleId.MATERIAL => ModelCheckViewAndAssetRules.EvaluateMaterial(elements, cfg, ct),
        _ => throw new NotSupportedException($"Unsupported Model Check rule: {ruleId}")
    };

    private static RuleCoverageStatus DetermineRuleStatus(RuleEvalOutcome outcome)
    {
        if (outcome.RuleNotChecked)
            return RuleCoverageStatus.NotChecked;

        if (outcome.ElementsNotChecked > 0 || outcome.NotCheckedItems.Count > 0)
            return outcome.ElementsChecked > 0 ? RuleCoverageStatus.Partial : RuleCoverageStatus.NotChecked;

        return RuleCoverageStatus.Checked;
    }

    private static IReadOnlyList<string> BuildRuleReasons(RuleEvalOutcome outcome)
    {
        var reasons = new List<string>(outcome.Reasons);
        foreach (var item in outcome.NotCheckedItems)
        {
            if (!reasons.Contains(item.Details, StringComparer.Ordinal))
                reasons.Add(item.Details);
        }

        if (reasons.Count > 5)
        {
            var extra = reasons.Count - 5;
            reasons = reasons.Take(5).Append($"...and {extra} more unchecked item(s).").ToList();
        }

        return reasons;
    }

    private static (IReadOnlyList<ModelCheckFinding> Tagged, IReadOnlyList<ModelCheckGroup> Groups) GroupByRuleAndType(
        IReadOnlyList<ModelCheckFinding> findings)
    {
        if (findings.Count == 0)
            return (Array.Empty<ModelCheckFinding>(), Array.Empty<ModelCheckGroup>());

        var grouped = findings
            .OrderBy(f => f.RuleId)
            .ThenBy(f => f.Severity)
            .ThenBy(f => f.FamilyAndType, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.ElementId)
            .ThenBy(f => f.FindingKey, StringComparer.Ordinal)
            .GroupBy(f => (f.RuleId, FamilyAndType: f.FamilyAndType.ToUpperInvariant()))
            .ToList();

        var groups = new List<ModelCheckGroup>(grouped.Count);
        var tagged = new List<ModelCheckFinding>(findings.Count);

        for (var i = 0; i < grouped.Count; i++)
        {
            var groupId = string.Create(CultureInfo.InvariantCulture, $"GRP-{i + 1:000}");
            var members = grouped[i].Select(f => f with { GroupId = groupId }).ToList();
            var first = members[0];
            var worst = members.Min(m => m.Severity);

            groups.Add(new ModelCheckGroup(
                GroupId: groupId,
                RuleId: first.RuleId,
                CategoryDisplayName: first.CategoryDisplayName,
                FamilyAndType: first.FamilyAndType,
                WorstSeverity: worst,
                Count: members.Count,
                Findings: members));

            tagged.AddRange(members);
        }

        return (tagged, groups);
    }
}
