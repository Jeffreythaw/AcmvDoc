namespace AcmvDoc.Core.ClashCheck;

/// <summary>
/// Formats coverage banners and enforces the safety invariant:
/// when ANY item is NotChecked (unloaded link, closed workset, missing solid, CAD import,
/// or user cancellation), NEVER emit "0 clash", "0 clashes", "No clash", or "No clashes".
/// </summary>
public static class ClashCoverageFormatter
{
    public static ClashCoverageSummary BuildSummary(
        int totalElementsInScope,
        int checkedElementsCount,
        IReadOnlyList<NotCheckedItem> notCheckedItems,
        bool wasCancelled,
        IReadOnlyList<ClashFinding> findings,
        IReadOnlyList<ClashDuplicateFinding> duplicates)
    {
        var byReason = notCheckedItems
            .GroupBy(i => i.Reason)
            .ToDictionary(g => g.Key, g => g.Count());

        var unloadedLinks = byReason.GetValueOrDefault(NotCheckedReason.LinkUnloaded);
        var closedWorksets = byReason.GetValueOrDefault(NotCheckedReason.WorksetClosed);

        // Element-level not-checked items (distinct from container-level unloaded link / closed workset entries)
        var elementNotCheckedCount = notCheckedItems.Count(i =>
            i.Reason is NotCheckedReason.NoSolidGeometry
                or NotCheckedReason.CadImport
                or NotCheckedReason.CancelledByUser
                or NotCheckedReason.GeometryError);

        var confirmed = findings.Count(f => f.ResultKind == ClashResultKind.Confirmed);
        var clearance = findings.Count(f => f.ResultKind == ClashResultKind.Clearance);
        var uncertain = findings.Count(f => f.ResultKind == ClashResultKind.Uncertain);
        var dupCount = duplicates.Count;

        var isFullCoverage = notCheckedItems.Count == 0 && !wasCancelled;

        var headline = BuildHeadline(
            totalElementsInScope,
            checkedElementsCount,
            notCheckedItems.Count,
            isFullCoverage,
            wasCancelled,
            confirmed,
            clearance,
            uncertain,
            dupCount,
            byReason);

        return new ClashCoverageSummary(
            TotalElementsInScope: totalElementsInScope,
            CheckedElementsCount: checkedElementsCount,
            NotCheckedElementsCount: elementNotCheckedCount,
            UnloadedLinkCount: unloadedLinks,
            ClosedWorksetCount: closedWorksets,
            WasCancelled: wasCancelled,
            ConfirmedCount: confirmed,
            ClearanceCount: clearance,
            UncertainCount: uncertain,
            DuplicateCount: dupCount,
            NotCheckedByReason: byReason,
            Headline: headline);
    }

    public static string BuildHeadline(
        int totalElementsInScope,
        int checkedElementsCount,
        int totalNotCheckedEntries,
        bool isFullCoverage,
        bool wasCancelled,
        int confirmedCount,
        int clearanceCount,
        int uncertainCount,
        int duplicateCount,
        IReadOnlyDictionary<NotCheckedReason, int> byReason)
    {
        var totalIssues = confirmedCount + clearanceCount + uncertainCount;

        if (!isFullCoverage)
        {
            var reasonsText = FormatReasonBreakdown(byReason);
            var cancelPrefix = wasCancelled ? "CHECK CANCELLED (INCOMPLETE COVERAGE): " : "INCOMPLETE COVERAGE: ";

            if (totalIssues == 0)
            {
                // NEVER write "0 clash", "0 clashes", "No clash", or "No clashes" here.
                return $"{cancelPrefix}Checked {checkedElementsCount}/{totalElementsInScope} elements; {totalNotCheckedEntries} item(s)/scope gap(s) NOT checked ({reasonsText}). Cannot certify clear; resolve unchecked items and re-run.";
            }

            return $"{cancelPrefix}Checked {checkedElementsCount}/{totalElementsInScope} elements; found {confirmedCount} Confirmed, {clearanceCount} Clearance, {uncertainCount} Uncertain, {duplicateCount} Duplicate; {totalNotCheckedEntries} NOT checked ({reasonsText}).";
        }

        if (totalIssues == 0 && duplicateCount == 0)
        {
            return $"0 clashes found (full coverage: {checkedElementsCount}/{totalElementsInScope} elements checked, 0 unchecked).";
        }

        return $"Full coverage ({checkedElementsCount}/{totalElementsInScope} elements checked): {confirmedCount} Confirmed, {clearanceCount} Clearance, {uncertainCount} Uncertain, {duplicateCount} Duplicate.";
    }

    public static string FormatReasonBreakdown(IReadOnlyDictionary<NotCheckedReason, int> byReason)
    {
        if (byReason.Count == 0)
            return "none";

        var parts = byReason
            .OrderBy(kv => kv.Key)
            .Select(kv => $"{FormatReasonName(kv.Key)}: {kv.Value}");

        return string.Join(", ", parts);
    }

    public static string FormatReasonName(NotCheckedReason reason) => reason switch
    {
        NotCheckedReason.LinkUnloaded => "Unloaded link",
        NotCheckedReason.WorksetClosed => "Closed workset",
        NotCheckedReason.NoSolidGeometry => "No solid geometry",
        NotCheckedReason.CadImport => "CAD import",
        NotCheckedReason.CancelledByUser => "Cancelled by user",
        NotCheckedReason.GeometryError => "Geometry check error",
        NotCheckedReason.NestedLink => "Nested link",
        NotCheckedReason.MisalignedLink => "Blocked by link misalignment",
        NotCheckedReason.NothingToCompare => "Nothing to compare",
        _ => reason.ToString()
    };
}
