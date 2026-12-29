using System.Globalization;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.ClashCheck;

/// <summary>
/// Pre-check validator run before clash detection:
/// - Flags abnormal clearance values (&lt; min or &gt; max in config)
/// - Reports unloaded Revit links
/// - Reports closed worksets in host or links
/// - Lists link file names and modification timestamps for user confirmation
/// - Compares host vs link Grids and Levels with identical names against tolerance;
///   reports "Cannot verify" when no common grid/level names exist, and blocks by default
///   when a link exceeds alignment tolerance.
/// </summary>
public static class ClashPreChecker
{
    public static ClashPreCheckReport RunPreCheck(
        IReadOnlyList<GridLineSnapshot> hostGrids,
        IReadOnlyList<LevelSnapshot> hostLevels,
        IReadOnlyList<WorksetSnapshot> hostWorksets,
        IReadOnlyList<LinkModelSnapshot> links,
        double clearanceMm,
        ClashCheckConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(hostGrids);
        ArgumentNullException.ThrowIfNull(hostLevels);
        ArgumentNullException.ThrowIfNull(hostWorksets);
        ArgumentNullException.ThrowIfNull(links);

        var cfg = config ?? ClashCheckConfig.CreateDefault();
        var warnings = new List<ClashPreCheckWarning>();
        var notChecked = new List<NotCheckedItem>();
        var confirmations = new List<LinkConfirmationInfo>();
        var alignments = new List<LinkAlignmentResult>();
        var misalignedKeys = new HashSet<string>(StringComparer.Ordinal);

        // 1. Abnormal clearance check (< 0 or > 300 mm by default)
        if (clearanceMm < cfg.ClearanceWarningMinMm || clearanceMm > cfg.ClearanceWarningMaxMm)
        {
            var reason = clearanceMm < cfg.ClearanceWarningMinMm
                ? $"Clearance {clearanceMm:0.#} mm is below minimum threshold ({cfg.ClearanceWarningMinMm:0.#} mm)."
                : $"Clearance {clearanceMm:0.#} mm exceeds typical threshold ({cfg.ClearanceWarningMaxMm:0.#} mm). Verify this setting is intentional.";

            warnings.Add(new ClashPreCheckWarning(
                Code: "ABNORMAL_CLEARANCE",
                IsBlocking: false,
                ModelName: "Settings",
                Details: reason));
        }

        // 2. Host closed worksets
        foreach (var ws in hostWorksets.Where(w => !w.IsOpen).OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase))
        {
            var detail = $"Workset '{ws.Name}' in {ws.ModelName} is closed; elements on this workset cannot be checked.";
            warnings.Add(new ClashPreCheckWarning(
                Code: "CLOSED_WORKSET",
                IsBlocking: false,
                ModelName: ws.ModelName,
                Details: detail));

            notChecked.Add(new NotCheckedItem(
                Reason: NotCheckedReason.WorksetClosed,
                ModelName: ws.ModelName,
                ElementId: ws.WorksetId,
                UniqueId: $"WORKSET:{ws.ModelName}:{ws.WorksetId}",
                Category: "Workset",
                Details: detail));
        }

        // 3. Index host grids and levels by normalized name
        var hostGridMap = new Dictionary<string, GridLineSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in hostGrids)
        {
            var name = (g.Name ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(name))
                hostGridMap.TryAdd(name, g);
        }

        var hostLevelMap = new Dictionary<string, LevelSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in hostLevels)
        {
            var name = (l.Name ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(name))
                hostLevelMap.TryAdd(name, l);
        }

        // 4. Inspect each link: confirmation info, unload state, closed worksets, grid/level alignment
        foreach (var link in links.OrderBy(l => l.LinkName, StringComparer.OrdinalIgnoreCase))
        {
            confirmations.Add(new LinkConfirmationInfo(
                link.LinkUniqueId,
                link.LinkName,
                link.FileName,
                link.LastModifiedUtc,
                link.IsLoaded));

            if (!link.IsLoaded)
            {
                var detail = $"Linked model '{link.LinkName}' ({link.FileName}) is unloaded and was not checked.";
                warnings.Add(new ClashPreCheckWarning(
                    Code: "LINK_UNLOADED",
                    IsBlocking: false,
                    ModelName: link.LinkName,
                    Details: detail));

                notChecked.Add(new NotCheckedItem(
                    Reason: NotCheckedReason.LinkUnloaded,
                    ModelName: link.LinkName,
                    ElementId: link.LinkInstanceId,
                    UniqueId: link.LinkUniqueId,
                    Category: "RevitLinkInstance",
                    Details: detail));

                alignments.Add(new LinkAlignmentResult(
                    link.LinkUniqueId,
                    link.LinkName,
                    link.FileName,
                    LinkAlignmentStatus.Unloaded,
                    0,
                    0,
                    0,
                    0,
                    detail));

                continue;
            }

            foreach (var ws in link.Worksets.Where(w => !w.IsOpen).OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase))
            {
                var detail = $"Workset '{ws.Name}' in link '{link.LinkName}' is closed; elements on this workset cannot be checked.";
                warnings.Add(new ClashPreCheckWarning(
                    Code: "CLOSED_WORKSET",
                    IsBlocking: false,
                    ModelName: link.LinkName,
                    Details: detail));

                notChecked.Add(new NotCheckedItem(
                    Reason: NotCheckedReason.WorksetClosed,
                    ModelName: link.LinkName,
                    ElementId: ws.WorksetId,
                    UniqueId: $"WORKSET:{link.LinkUniqueId}:{ws.WorksetId}",
                    Category: "Workset",
                    Details: detail));
            }

            foreach (var nested in link.NestedLinkNames ?? [])
            {
                var detail = $"Link '{link.LinkName}' contains nested link '{nested}'; its elements are not checked. Link it directly into the host to include it.";
                warnings.Add(new ClashPreCheckWarning("NESTED_LINK", false, link.LinkName, detail));
                notChecked.Add(new NotCheckedItem(
                    NotCheckedReason.NestedLink,
                    link.LinkName,
                    link.LinkInstanceId,
                    $"NESTED:{link.LinkUniqueId}:{nested}",
                    "RevitLinkInstance",
                    detail));
            }

            var alignment = CheckLinkAlignment(hostGridMap, hostLevelMap, link, cfg.LinkAlignmentToleranceMm);
            alignments.Add(alignment);

            if (alignment.Status == LinkAlignmentStatus.Misaligned)
            {
                var linkKey = ClashKeyGenerator.NormalizeModelKey(link.LinkUniqueId);
                misalignedKeys.Add(linkKey);

                warnings.Add(new ClashPreCheckWarning(
                    Code: "LINK_MISALIGNED",
                    IsBlocking: true,
                    ModelName: link.LinkName,
                    Details: alignment.Details));
            }
            else if (alignment.Status == LinkAlignmentStatus.CannotVerify)
            {
                warnings.Add(new ClashPreCheckWarning(
                    Code: "LINK_ALIGNMENT_CANNOT_VERIFY",
                    IsBlocking: false,
                    ModelName: link.LinkName,
                    Details: alignment.Details));
            }
        }

        return new ClashPreCheckReport(
            Links: confirmations,
            LinkAlignments: alignments,
            Warnings: warnings,
            PreCheckNotCheckedItems: notChecked,
            MisalignedLinkKeys: misalignedKeys);
    }

    public static LinkAlignmentResult CheckLinkAlignment(
        IReadOnlyDictionary<string, GridLineSnapshot> hostGrids,
        IReadOnlyDictionary<string, LevelSnapshot> hostLevels,
        LinkModelSnapshot link,
        double toleranceMm)
    {
        int matchedGrids = 0;
        double maxGridOffset = 0;
        string? worstGridName = null;

        foreach (var lg in link.Grids)
        {
            var name = (lg.Name ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name) || !hostGrids.TryGetValue(name, out var hg))
                continue;

            matchedGrids++;
            var offset = ComputeGridDeviationMm(hg, lg);
            if (offset > maxGridOffset)
            {
                maxGridOffset = offset;
                worstGridName = name;
            }
        }

        int matchedLevels = 0;
        double maxLevelOffset = 0;
        string? worstLevelName = null;

        foreach (var ll in link.Levels)
        {
            var name = (ll.Name ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name) || !hostLevels.TryGetValue(name, out var hl))
                continue;

            matchedLevels++;
            var offset = Math.Abs(hl.ElevationMm - ll.ElevationMm);
            if (offset > maxLevelOffset)
            {
                maxLevelOffset = offset;
                worstLevelName = name;
            }
        }

        if (matchedGrids == 0 && matchedLevels == 0)
        {
            return new LinkAlignmentResult(
                link.LinkUniqueId,
                link.LinkName,
                link.FileName,
                LinkAlignmentStatus.CannotVerify,
                0,
                0,
                0,
                0,
                $"Cannot verify alignment for '{link.LinkName}': no matching Grid or Level names found between host and link.");
        }

        var tol = Math.Max(0, toleranceMm);
        var gridMisaligned = matchedGrids > 0 && maxGridOffset > tol + 1e-6;
        var levelMisaligned = matchedLevels > 0 && maxLevelOffset > tol + 1e-6;

        if (gridMisaligned || levelMisaligned)
        {
            var parts = new List<string>();
            if (gridMisaligned)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"Grid '{worstGridName}' offset {maxGridOffset:0.0} mm"));
            if (levelMisaligned)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"Level '{worstLevelName}' offset {maxLevelOffset:0.0} mm"));

            return new LinkAlignmentResult(
                link.LinkUniqueId,
                link.LinkName,
                link.FileName,
                LinkAlignmentStatus.Misaligned,
                matchedGrids,
                matchedLevels,
                Math.Round(maxGridOffset, 2),
                Math.Round(maxLevelOffset, 2),
                $"Link '{link.LinkName}' is MISALIGNED (> {tol:0.#} mm tolerance): {string.Join("; ", parts)}. Stop check or explicitly continue with all results for this link marked Uncertain.");
        }

        return new LinkAlignmentResult(
            link.LinkUniqueId,
            link.LinkName,
            link.FileName,
            LinkAlignmentStatus.Aligned,
            matchedGrids,
            matchedLevels,
            Math.Round(maxGridOffset, 2),
            Math.Round(maxLevelOffset, 2),
            $"Aligned within {tol:0.#} mm tolerance ({matchedGrids} grid(s), {matchedLevels} level(s) matched; max grid {maxGridOffset:0.0} mm, max level {maxLevelOffset:0.0} mm).");
    }

    /// <summary>
    /// Computes maximum perpendicular deviation (in mm) of the link grid line's endpoints
    /// from the host grid's infinite line. Detects both translation and rotation shifts.
    /// </summary>
    public static double ComputeGridDeviationMm(GridLineSnapshot hostGrid, GridLineSnapshot linkGrid)
    {
        var dx = hostGrid.EndXMm - hostGrid.StartXMm;
        var dy = hostGrid.EndYMm - hostGrid.StartYMm;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6)
        {
            var dStart = double.Hypot(linkGrid.StartXMm - hostGrid.StartXMm, linkGrid.StartYMm - hostGrid.StartYMm);
            var dEnd = double.Hypot(linkGrid.EndXMm - hostGrid.StartXMm, linkGrid.EndYMm - hostGrid.StartYMm);
            return Math.Max(dStart, dEnd);
        }

        double PerpDist(double px, double py) =>
            Math.Abs((px - hostGrid.StartXMm) * dy - (py - hostGrid.StartYMm) * dx) / len;

        return Math.Max(
            PerpDist(linkGrid.StartXMm, linkGrid.StartYMm),
            PerpDist(linkGrid.EndXMm, linkGrid.EndYMm));
    }
}
