namespace AcmvDoc.Core.ModelCheck;

/// <summary>
/// Builds coverage summaries and headlines for ACMV Model Check.
/// Safety invariant: NEVER emit "no issues" / "0 issues" / "all passed" when any selected
/// rule or element was not checked, when the scope is empty, when links are unloaded or
/// worksets are closed, or when the run was cancelled.
/// </summary>
public static class ModelCheckCoverageFormatter
{
    public static ModelCheckCoverageSummary BuildSummary(
        int totalElementsInScope,
        IReadOnlyList<RuleCoverageRecord> ruleCoverages,
        IReadOnlyList<ModelCheckNotCheckedItem> notCheckedItems,
        IReadOnlyList<ModelCheckFinding> findings,
        int skippedDemolishedCount,
        int skippedNonPrimaryDesignOptionCount,
        bool wasCancelled)
    {
        var byReason = notCheckedItems
            .GroupBy(i => i.Reason)
            .ToDictionary(g => g.Key, g => g.Count());

        var enabledRules = ruleCoverages.Where(r => r.Enabled).ToList();
        var checkedRules = enabledRules.Count(r => r.Status == RuleCoverageStatus.Checked);
        var partialOrNotCheckedRules = enabledRules.Count(r => r.Status is RuleCoverageStatus.Partial or RuleCoverageStatus.NotChecked);

        var unloadedLinks = byReason.GetValueOrDefault(ModelCheckNotCheckedReason.LinkUnloaded);
        var closedWorksets = byReason.GetValueOrDefault(ModelCheckNotCheckedReason.WorksetClosed);

        var errors = findings.Count(f => f.Severity == ModelCheckSeverity.Error);
        var warnings = findings.Count(f => f.Severity == ModelCheckSeverity.Warning);
        var uncertain = findings.Count(f => f.Severity == ModelCheckSeverity.Uncertain);

        var isFullCoverage = totalElementsInScope > 0
            && enabledRules.Count > 0
            && partialOrNotCheckedRules == 0
            && notCheckedItems.Count == 0
            && unloadedLinks == 0
            && closedWorksets == 0
            && !wasCancelled;

        var headline = BuildHeadline(
            totalElementsInScope,
            enabledRules.Count,
            checkedRules,
            partialOrNotCheckedRules,
            notCheckedItems.Count,
            isFullCoverage,
            wasCancelled,
            errors,
            warnings,
            uncertain,
            byReason);

        return new ModelCheckCoverageSummary(
            TotalElementsInScope: totalElementsInScope,
            EnabledRulesCount: enabledRules.Count,
            CheckedRulesCount: checkedRules,
            PartialOrNotCheckedRulesCount: partialOrNotCheckedRules,
            UnloadedLinkCount: unloadedLinks,
            ClosedWorksetCount: closedWorksets,
            SkippedDemolishedCount: skippedDemolishedCount,
            SkippedNonPrimaryDesignOptionCount: skippedNonPrimaryDesignOptionCount,
            WasCancelled: wasCancelled,
            ErrorCount: errors,
            WarningCount: warnings,
            UncertainCount: uncertain,
            NotCheckedItemCount: notCheckedItems.Count,
            RuleCoverages: ruleCoverages,
            NotCheckedByReason: byReason,
            Headline: headline);
    }

    public static string BuildHeadline(
        int totalElementsInScope,
        int enabledRulesCount,
        int checkedRulesCount,
        int partialOrNotCheckedRulesCount,
        int notCheckedItemCount,
        bool isFullCoverage,
        bool wasCancelled,
        int errorCount,
        int warningCount,
        int uncertainCount,
        IReadOnlyDictionary<ModelCheckNotCheckedReason, int> byReason)
    {
        if (enabledRulesCount == 0)
        {
            return "INCOMPLETE COVERAGE: No rules were enabled; nothing was checked.";
        }

        if (totalElementsInScope == 0)
        {
            return "INCOMPLETE COVERAGE (EMPTY SCOPE): 0 ACMV elements found in scope; cannot certify model clear.";
        }

        var totalIssues = errorCount + warningCount + uncertainCount;

        if (!isFullCoverage)
        {
            var reasonsText = FormatReasonBreakdown(byReason);
            var prefix = wasCancelled ? "CHECK CANCELLED (INCOMPLETE COVERAGE): " : "INCOMPLETE COVERAGE: ";

            if (totalIssues == 0)
            {
                // NEVER write "no issues" or "0 issues" when anything was not checked.
                return $"{prefix}{checkedRulesCount}/{enabledRulesCount} rules fully checked across {totalElementsInScope} elements; {partialOrNotCheckedRulesCount} rule(s) partial/not checked and {notCheckedItemCount} unchecked record(s) ({reasonsText}). Cannot certify model clear.";
            }

            return $"{prefix}{checkedRulesCount}/{enabledRulesCount} rules fully checked across {totalElementsInScope} elements; found {errorCount} Error, {warningCount} Warning, {uncertainCount} Uncertain; {partialOrNotCheckedRulesCount} rule(s) partial/not checked ({reasonsText}).";
        }

        if (totalIssues == 0)
        {
            return $"No issues found (full coverage: {checkedRulesCount}/{enabledRulesCount} rules checked across {totalElementsInScope} elements, 0 unchecked).";
        }

        return $"Full coverage ({checkedRulesCount}/{enabledRulesCount} rules checked across {totalElementsInScope} elements): {errorCount} Error, {warningCount} Warning, {uncertainCount} Uncertain.";
    }

    public static string FormatExclusionNotice(int skippedDemolishedCount, int skippedNonPrimaryDesignOptionCount) =>
        $"{ModelCheckRuleCatalog.ExclusionBaseNotice} Skipped: {skippedDemolishedCount} demolished, {skippedNonPrimaryDesignOptionCount} non-primary design option.";

    public static string FormatReasonBreakdown(IReadOnlyDictionary<ModelCheckNotCheckedReason, int> byReason)
    {
        if (byReason.Count == 0)
            return "none";

        var parts = byReason
            .OrderBy(kv => kv.Key)
            .Select(kv => $"{FormatReasonName(kv.Key)}: {kv.Value}");

        return string.Join(", ", parts);
    }

    public static string FormatReasonName(ModelCheckNotCheckedReason reason) => reason switch
    {
        ModelCheckNotCheckedReason.EmptyScope => "Empty scope",
        ModelCheckNotCheckedReason.LinkUnloaded => "Unloaded link",
        ModelCheckNotCheckedReason.WorksetClosed => "Closed workset",
        ModelCheckNotCheckedReason.AllowListEmpty => "Allow-list empty",
        ModelCheckNotCheckedReason.NoTagViewsSelected => "No plan views chosen",
        ModelCheckNotCheckedReason.ConfigEmpty => "Config list empty",
        ModelCheckNotCheckedReason.MissingGeometryOrData => "Missing geometry/data",
        ModelCheckNotCheckedReason.ExtractionError => "Extraction error",
        ModelCheckNotCheckedReason.RuleEvaluationError => "Rule evaluation error",
        ModelCheckNotCheckedReason.CancelledByUser => "Cancelled by user",
        ModelCheckNotCheckedReason.NestedLink => "Nested link",
        _ => reason.ToString()
    };
}
