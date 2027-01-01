using System.Globalization;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.ClashCheck;

/// <summary>
/// Pure-logic clash evaluation engine in AcmvDoc.Core (zero Revit API dependency).
/// Handles broad-phase bounding box filtering, narrow-phase geometry classification,
/// insulation outer-surface clearance &amp; assumed insulation rules, Generic Model
/// category-uncertainty tagging, duplicate separation, connected/host-insulation exclusions,
/// misaligned-link Uncertain enforcement, cancellation mid-run -> NotChecked, and coverage stats.
/// </summary>
public static class ClashEvaluator
{
    public const double BoundaryEpsilonMm = 1e-6;

    public static ClashCheckReport Evaluate(
        IReadOnlyList<ClashElementSnapshot> sideAElements,
        IReadOnlyList<ClashElementSnapshot> sideBElements,
        ClashPreCheckReport preCheck,
        ClashRunOptions options,
        IReadOnlyList<GridLineSnapshot> hostGrids,
        Func<ClashElementSnapshot, ClashElementSnapshot, PairGeometryMeasurement>? geometryResolver = null,
        ClashStatusStore? existingStatuses = null,
        CancellationToken cancellationToken = default,
        Action<int, int, string>? progressCallback = null)
    {
        ArgumentNullException.ThrowIfNull(sideAElements);
        ArgumentNullException.ThrowIfNull(sideBElements);
        ArgumentNullException.ThrowIfNull(preCheck);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(hostGrids);

        var included = sideAElements.Where(e => !OtherService(e)).ToList();
        var excluded = sideAElements.Count - included.Count;
        sideAElements = included;
        var cfg = options.Config ?? ClashCheckConfig.CreateDefault();
        var notChecked = new List<NotCheckedItem>(preCheck.PreCheckNotCheckedItems);

        // Hard safety gate: stop when any link is misaligned unless user explicitly opted to continue.
        if (preCheck.HasMisalignedLinks && !options.ContinueOnMisalignedLinks)
        {
            notChecked.Add(new NotCheckedItem(NotCheckedReason.MisalignedLink, "Scope", 0,
                "SCOPE:ALIGNMENT", "Scope", "Run blocked by link misalignment. No pairs were checked."));
            var blockedCoverage = ClashCoverageFormatter.BuildSummary(
                totalElementsInScope: CountDistinctElements(sideAElements, sideBElements),
                checkedElementsCount: 0,
                notCheckedItems: notChecked,
                wasCancelled: false,
                findings: Array.Empty<ClashFinding>(),
                duplicates: Array.Empty<ClashDuplicateFinding>());

            return new ClashCheckReport(
                GeneratedAtUtc: DateTimeOffset.UtcNow,
                Options: options,
                PreCheck: preCheck,
                Coverage: blockedCoverage,
                Findings: Array.Empty<ClashFinding>(),
                Groups: Array.Empty<ClashGroup>(),
                Duplicates: Array.Empty<ClashDuplicateFinding>(),
                NotCheckedItems: notChecked,
                BlockedByMisalignedLinks: true, ExcludedSideACount: excluded);
        }

        // Deduplicate element lists by (ModelKey, UniqueId) while tracking total unique elements in scope
        var uniqueAllKeys = new HashSet<string>(StringComparer.Ordinal);
        var validA = new List<ClashElementSnapshot>();
        var validB = new List<ClashElementSnapshot>();
        var recordedNotCheckedElements = new HashSet<string>(StringComparer.Ordinal);

        ScreenSide(sideAElements, validA, uniqueAllKeys, notChecked, recordedNotCheckedElements);
        ScreenSide(sideBElements, validB, uniqueAllKeys, notChecked, recordedNotCheckedElements);

        var totalInScope = uniqueAllKeys.Count;
        AddNothingToCompare("ACMV side (Side A)", validA.Count, notChecked);
        AddNothingToCompare("check-against side (Side B)", validB.Count, notChecked);

        // Detect duplicates (same location, same category, same size) across all valid elements
        var allValidUnique = new Dictionary<string, ClashElementSnapshot>(StringComparer.Ordinal);
        foreach (var e in validA)
            allValidUnique.TryAdd(ClashKeyGenerator.BuildElementKey(e.ModelKey, e.UniqueId), e);
        foreach (var e in validB)
            allValidUnique.TryAdd(ClashKeyGenerator.BuildElementKey(e.ModelKey, e.UniqueId), e);

        var duplicates = DetectDuplicates(allValidUnique.Values.ToList(), hostGrids, cfg);
        var duplicatePairKeys = duplicates.Select(d => d.DuplicateKey).ToHashSet(StringComparer.Ordinal);

        var findings = new List<ClashFinding>();
        var checkedElementKeys = new HashSet<string>(StringComparer.Ordinal);
        var evaluatedPairKeys = new HashSet<string>(StringComparer.Ordinal);
        var requiredClearanceMm = Math.Max(0.0, options.ClearanceMm);
        var wasCancelled = false;

        var maxAssumedAddB = validB.Count == 0 ? 0.0 : validB.Max(b => GetAssumedInsulationAddMm(b, cfg));

        var resolver = geometryResolver ?? DefaultBoundingBoxOnlyResolver;

        var targetIndex = new ClashBoxIndex(validB.Select(e => e.BoundingBoxMm).ToArray());
        for (var i = 0; i < validA.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                RecordCancelledRemaining(validA, i, notChecked, recordedNotCheckedElements);
                break;
            }

            var a = validA[i];
            var keyA = ClashKeyGenerator.BuildElementKey(a.ModelKey, a.UniqueId);
            progressCallback?.Invoke(i + 1, validA.Count, $"Checking {a.CategoryDisplayName} ({a.ElementId})...");

            var assumedAddA = GetAssumedInsulationAddMm(a, cfg);
            var reachBox = a.BoundingBoxMm!.Expand(requiredClearanceMm + assumedAddA + maxAssumedAddB);

            foreach (var target in targetIndex.Query(reachBox))
            {
                var b = validB[target];
                if (cancellationToken.IsCancellationRequested)
                {
                    wasCancelled = true;
                    break;
                }

                var keyB = ClashKeyGenerator.BuildElementKey(b.ModelKey, b.UniqueId);
                if (string.Equals(keyA, keyB, StringComparison.Ordinal))
                    continue;

                var pairKey = ClashKeyGenerator.BuildClashKey(a, b);
                if (!evaluatedPairKeys.Add(pairKey))
                    continue;

                // Exclusions: duplicates, directly connected elements, insulation + its own host
                if (duplicatePairKeys.Contains(pairKey))
                    continue;

                if (AreDirectlyConnected(a, b) || IsInsulationAndHostPair(a, b) || IsTerminalInCeiling(a, b))
                    continue;

                var assumedAddB = GetAssumedInsulationAddMm(b, cfg);

                // Narrow-phase solid / geometry verification
                var measurement = resolver(a, b);

                if (measurement.Mode == GeometryCheckMode.NoSolid)
                {
                    if (recordedNotCheckedElements.Add($"{pairKey}:NOSOLID"))
                    {
                        notChecked.Add(new NotCheckedItem(
                            Reason: NotCheckedReason.GeometryError,
                            ModelName: a.ModelDisplayName,
                            ElementId: a.ElementId,
                            UniqueId: a.UniqueId,
                            Category: a.CategoryDisplayName,
                            Details: $"Solid geometry unavailable for pair {a.ElementId} vs {b.ElementId}: {measurement.Notes}"));
                    }
                    continue;
                }

                // Neighbours on one run (pipe-elbow-pipe) are always close; only a real overlap is an issue.
                if (!measurement.IsIntersecting && AreJoinedThroughSameElement(a, b))
                    continue;

                var finding = ClassifyPair(
                    pairKey,
                    a,
                    b,
                    measurement,
                    requiredClearanceMm,
                    assumedAddA,
                    assumedAddB,
                    preCheck.MisalignedLinkKeys,
                    hostGrids,
                    existingStatuses);

                if (finding is not null)
                    findings.Add(finding);
            }

            if (wasCancelled)
            {
                RecordCancelledRemaining(validA, i, notChecked, recordedNotCheckedElements);
                break;
            }

            checkedElementKeys.Add(keyA);
        }

        // If run completed without cancellation, count all valid Side B elements as checked too
        if (!wasCancelled)
        {
            foreach (var b in validB)
                checkedElementKeys.Add(ClashKeyGenerator.BuildElementKey(b.ModelKey, b.UniqueId));
        }

        var (taggedFindings, groups) = ClashGroupingEngine.GroupFindings(findings, cfg.ClusterDistanceMm);

        var coverage = ClashCoverageFormatter.BuildSummary(
            totalElementsInScope: totalInScope,
            checkedElementsCount: checkedElementKeys.Count,
            notCheckedItems: notChecked,
            wasCancelled: wasCancelled,
            findings: taggedFindings,
            duplicates: duplicates);

        return new ClashCheckReport(
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Options: options,
            PreCheck: preCheck,
            Coverage: coverage,
            Findings: taggedFindings,
            Groups: groups,
            Duplicates: duplicates,
            NotCheckedItems: notChecked,
            BlockedByMisalignedLinks: false,
            ExcludedSideACount: excluded,
            BoundsOnlyCount: allValidUnique.Count(pair => pair.Value.ClearedByBounds && checkedElementKeys.Contains(pair.Key)));
    }

    private static ClashFinding? ClassifyPair(
        string clashKey,
        ClashElementSnapshot a,
        ClashElementSnapshot b,
        PairGeometryMeasurement measurement,
        double requiredClearanceMm,
        double assumedAddA,
        double assumedAddB,
        HashSet<string> misalignedLinkKeys,
        IReadOnlyList<GridLineSnapshot> hostGrids,
        ClashStatusStore? existingStatuses)
    {
        var totalAssumedMm = assumedAddA + assumedAddB;
        var isAssumedInsulation = totalAssumedMm > 0;

        // Bare signed distance: negative = solid penetration, >= 0 = clear gap measured from outside of modeled insulation
        var bareSignedDistanceMm = measurement.IsIntersecting
            ? -Math.Max(0.0, measurement.PenetrationMm)
            : Math.Max(0.0, measurement.SurfaceGapMm);

        // Subtract assumed insulation thickness (for elements missing modeled insulation)
        var effectiveSignedDistanceMm = measurement.IsIntersecting ? bareSignedDistanceMm : bareSignedDistanceMm - totalAssumedMm;

        // Exact boundary rule:
        // - Penetration when effectiveSignedDistanceMm < 0 (or bare solids intersect)
        // - Clearance violation strictly when effectiveSignedDistanceMm < requiredClearanceMm (e.g., 49 mm < 50 mm -> violation; 50 mm & 51 mm -> clear)
        var isTouchingOrPenetrating = measurement.IsIntersecting || effectiveSignedDistanceMm < -BoundaryEpsilonMm;
        var isClearanceViolation = !isTouchingOrPenetrating && effectiveSignedDistanceMm < requiredClearanceMm - BoundaryEpsilonMm;

        if (!isTouchingOrPenetrating && !isClearanceViolation)
            return null;

        var penetrationMm = effectiveSignedDistanceMm < 0 ? Math.Round(-effectiveSignedDistanceMm, 1) : 0.0;
        var surfaceGapMm = effectiveSignedDistanceMm > 0 ? Math.Round(effectiveSignedDistanceMm, 1) : 0.0;
        var shortfallMm = effectiveSignedDistanceMm < requiredClearanceMm
            ? Math.Round(Math.Max(0.0, requiredClearanceMm - Math.Max(0.0, effectiveSignedDistanceMm)), 1)
            : 0.0;

        var isMisaligned = misalignedLinkKeys.Contains(ClashKeyGenerator.NormalizeModelKey(a.ModelKey))
            || misalignedLinkKeys.Contains(ClashKeyGenerator.NormalizeModelKey(b.ModelKey));
        var isBoxOnly = measurement.Mode == GeometryCheckMode.BoundingBoxOnly;
        var isGenericModel = a.IsGenericModel || b.IsGenericModel;

        var notes = new List<string>();
        if (measurement.IsIntersecting && !isBoxOnly &&
            (OpeningPair(a, b) || OpeningPair(b, a)))
            notes.Add("Opening / sleeve?");
        if (isMisaligned)
            notes.Add("Link misaligned beyond tolerance (user continued anyway)");
        if (isBoxOnly)
            notes.Add("Bounding-box only (solid intersection not verified)");
        if (isGenericModel)
            notes.Add("Generic Model - category uncertain");
        if (isAssumedInsulation)
        {
            var parts = new List<string>();
            if (assumedAddA > 0)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"Element A assumed {assumedAddA:0.#} mm insulation"));
            if (assumedAddB > 0)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"Element B assumed {assumedAddB:0.#} mm insulation"));
            notes.Add($"Insulation missing (assumed): {string.Join("; ", parts)}");
        }
        if (!string.IsNullOrWhiteSpace(measurement.Notes))
            notes.Add(measurement.Notes!.Trim());

        ClashResultKind kind;
        if (isMisaligned || isBoxOnly || isGenericModel || (isAssumedInsulation && !measurement.IsIntersecting))
        {
            kind = ClashResultKind.Uncertain;
        }
        else if (measurement.IsIntersecting)
        {
            kind = ClashResultKind.Confirmed;
        }
        else
        {
            kind = ClashResultKind.Clearance;
        }

        var clashBox = measurement.ClashRegionMm
            ?? a.BoundingBoxMm!.IntersectBox(b.BoundingBoxMm!)
            ?? a.BoundingBoxMm!.Union(b.BoundingBoxMm!);

        var level = !string.IsNullOrWhiteSpace(a.LevelName)
            ? a.LevelName.Trim()
            : (!string.IsNullOrWhiteSpace(b.LevelName) ? b.LevelName.Trim() : "Unassigned");

        var grid = ClashGroupingEngine.FindNearestGridLabel(clashBox, hostGrids);
        var geomSnapshot = ClashKeyGenerator.BuildGeometrySnapshot(a, b);
        var (status, wasReset, updatedBy, updatedAt, statusReason) = ClashStatusManager.ResolveForFinding(
            existingStatuses,
            clashKey,
            geomSnapshot);

        if (wasReset)
            notes.Add("Status reset to New: element moved or resized since previous review");

        return new ClashFinding(
            ClashKey: clashKey,
            GroupId: string.Empty,
            ResultKind: kind,
            Status: status,
            StatusResetDueToChange: wasReset,
            UpdatedBy: updatedBy,
            UpdatedAtUtc: updatedAt,
            StatusReason: statusReason,
            LevelName: level,
            GridLocation: grid,
            ElementA: a,
            ElementB: b,
            PenetrationMm: penetrationMm,
            SurfaceGapMm: surfaceGapMm,
            RequiredClearanceMm: requiredClearanceMm,
            ClearanceShortfallMm: shortfallMm,
            ClashBoxMm: clashBox,
            IsAssumedInsulation: isAssumedInsulation,
            IsGenericModelInvolved: isGenericModel,
            IsFromMisalignedLink: isMisaligned,
            IsBoxOnly: isBoxOnly,
            Notes: string.Join(" | ", notes),
            GeometrySnapshot: geomSnapshot);
    }

    private static List<ClashDuplicateFinding> DetectDuplicates(
        IReadOnlyList<ClashElementSnapshot> elements,
        IReadOnlyList<GridLineSnapshot> hostGrids,
        ClashCheckConfig cfg)
    {
        var pairs = DuplicateDetector.FindDuplicates(
            elements,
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

        var duplicates = new List<ClashDuplicateFinding>(pairs.Count);
        foreach (var pair in pairs)
        {
            var a = pair.First;
            var b = pair.Second;
            var level = !string.IsNullOrWhiteSpace(a.LevelName) ? a.LevelName.Trim() : "Unassigned";
            var grid = ClashGroupingEngine.FindNearestGridLabel(pair.RegionBoxMm, hostGrids);

            duplicates.Add(new ClashDuplicateFinding(
                DuplicateKey: ClashKeyGenerator.BuildClashKey(a, b),
                LevelName: level,
                GridLocation: grid,
                CategoryDisplayName: a.CategoryDisplayName,
                SizeDisplay: string.IsNullOrWhiteSpace(a.SizeDisplay) ? b.SizeDisplay : a.SizeDisplay,
                ElementA: a,
                ElementB: b,
                CenterOffsetMm: pair.CenterOffsetMm,
                RegionBoxMm: pair.RegionBoxMm,
                Details: $"Duplicate {a.CategoryDisplayName} ({a.SizeDisplay}) at same location (center offset {pair.CenterOffsetMm:0.0} mm)."));
        }

        return duplicates;
    }

    private static bool AreDirectlyConnected(ClashElementSnapshot a, ClashElementSnapshot b)
    {
        var idKeyA = ClashKeyGenerator.BuildElementIdKey(a.ModelKey, a.ElementId);
        var idKeyB = ClashKeyGenerator.BuildElementIdKey(b.ModelKey, b.ElementId);

        if (a.ConnectedElementKeys is not null && a.ConnectedElementKeys.Contains(idKeyB))
            return true;

        if (b.ConnectedElementKeys is not null && b.ConnectedElementKeys.Contains(idKeyA))
            return true;

        return false;
    }

    private static bool AreJoinedThroughSameElement(ClashElementSnapshot a, ClashElementSnapshot b) =>
        a.JoiningElementKeys is { Count: > 0 } keysA
        && b.JoiningElementKeys is { Count: > 0 } keysB
        && keysA.Any(keysB.Contains);

    private static bool IsTerminalInCeiling(ClashElementSnapshot a, ClashElementSnapshot b) =>
        (a.CategoryKey == "OST_DuctTerminal" && b.CategoryKey == "OST_Ceilings")
        || (a.CategoryKey == "OST_Ceilings" && b.CategoryKey == "OST_DuctTerminal");

    private static void AddNothingToCompare(string side, int validCount, List<NotCheckedItem> notChecked)
    {
        if (validCount > 0)
            return;

        notChecked.Add(new NotCheckedItem(
            NotCheckedReason.NothingToCompare,
            "Scope",
            0,
            $"SCOPE:{side}",
            "Scope",
            $"No checkable elements were found on the {side}, so nothing was compared. Check the categories, models and scope."));
    }

    private static bool IsInsulationAndHostPair(ClashElementSnapshot a, ClashElementSnapshot b)
    {
        if (a.IsInsulationElement && MatchesHost(a, b))
            return true;

        if (b.IsInsulationElement && MatchesHost(b, a))
            return true;

        return false;
    }

    private static bool MatchesHost(ClashElementSnapshot insulation, ClashElementSnapshot host)
    {
        if (!string.Equals(
                ClashKeyGenerator.NormalizeModelKey(insulation.ModelKey),
                ClashKeyGenerator.NormalizeModelKey(host.ModelKey),
                StringComparison.Ordinal))
        {
            return false;
        }

        if (insulation.InsulationHostElementId.HasValue && insulation.InsulationHostElementId.Value == host.ElementId)
            return true;

        if (!string.IsNullOrWhiteSpace(insulation.InsulationHostUniqueId)
            && string.Equals(insulation.InsulationHostUniqueId, host.UniqueId, StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static bool OpeningPair(ClashElementSnapshot run, ClashElementSnapshot barrier) =>
        run.CategoryKey is "OST_DuctCurves" or "OST_PipeCurves" or "OST_FlexDuctCurves" or "OST_FlexPipeCurves"
        && barrier.CategoryKey is "OST_Walls" or "OST_Floors" or "OST_Roofs";

    public static bool OtherService(ClashElementSnapshot e) =>
        e.IsPipeCategory && Matches(e, ["Fire Protection*", "Sanitary", "Vent", "Domestic*"]);

    private static bool Matches(ClashElementSnapshot e, List<string> patterns)
    {
        var service = e.SystemClassification.Trim();
        if (service.Length == 0 || !patterns.Exists(p => p.EndsWith('*')
            ? service.StartsWith(p[..^1], StringComparison.OrdinalIgnoreCase)
            : service.Equals(p, StringComparison.OrdinalIgnoreCase)))
            return false;

        return !System.Text.RegularExpressions.Regex.IsMatch($"{e.SystemName} {e.SystemAbbreviation}",
            @"(?<![a-z0-9])(?:condensate|cdp?|chilled|chw[a-z0-9]*|cw[a-z0-9]*|refrigerant)(?![a-z0-9])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private static double GetAssumedInsulationAddMm(ClashElementSnapshot element, ClashCheckConfig cfg)
    {
        if (element.HasModeledInsulation || !element.ExpectsInsulation
            || Matches(element, cfg.NotInsulatedClassifications))
            return 0.0;

        if (element.IsPipeCategory)
            return Math.Max(0.0, cfg.AssumedPipeInsulationMm);

        if (element.IsDuctCategory)
            return Math.Max(0.0, cfg.AssumedDuctInsulationMm);

        return 0.0;
    }

    private static void ScreenSide(
        IReadOnlyList<ClashElementSnapshot> elements,
        List<ClashElementSnapshot> validOut,
        HashSet<string> uniqueAllKeys,
        List<NotCheckedItem> notChecked,
        HashSet<string> recordedNotChecked)
    {
        var seenInSide = new HashSet<string>(StringComparer.Ordinal);

        foreach (var e in elements)
        {
            var key = ClashKeyGenerator.BuildElementKey(e.ModelKey, e.UniqueId);
            uniqueAllKeys.Add(key);

            if (!seenInSide.Add(key))
                continue;

            if (e.IsCadImport)
            {
                if (recordedNotChecked.Add(key))
                {
                    notChecked.Add(new NotCheckedItem(
                        Reason: NotCheckedReason.CadImport,
                        ModelName: e.ModelDisplayName,
                        ElementId: e.ElementId,
                        UniqueId: e.UniqueId,
                        Category: e.CategoryDisplayName,
                        Details: $"CAD import '{e.FamilyAndType}' cannot be solid clash-checked."));
                }
                continue;
            }

            if ((!e.HasSolid && !e.ClearedByBounds) || e.BoundingBoxMm is null)
            {
                if (recordedNotChecked.Add(key))
                {
                    notChecked.Add(new NotCheckedItem(
                        Reason: NotCheckedReason.NoSolidGeometry,
                        ModelName: e.ModelDisplayName,
                        ElementId: e.ElementId,
                        UniqueId: e.UniqueId,
                        Category: e.CategoryDisplayName,
                        Details: $"Element '{e.FamilyAndType}' ({e.CategoryDisplayName}) has no complete set of usable 3D solids and bounds."));
                }
                continue;
            }

            validOut.Add(e);
        }
    }

    private static void RecordCancelledRemaining(
        IReadOnlyList<ClashElementSnapshot> remainingSide,
        int startIndex,
        List<NotCheckedItem> notChecked,
        HashSet<string> recordedNotChecked)
    {
        for (var k = startIndex; k < remainingSide.Count; k++)
        {
            var rem = remainingSide[k];
            var key = ClashKeyGenerator.BuildElementKey(rem.ModelKey, rem.UniqueId);
            if (recordedNotChecked.Add(key))
            {
                notChecked.Add(new NotCheckedItem(
                    Reason: NotCheckedReason.CancelledByUser,
                    ModelName: rem.ModelDisplayName,
                    ElementId: rem.ElementId,
                    UniqueId: rem.UniqueId,
                    Category: rem.CategoryDisplayName,
                    Details: "Clash check was cancelled by user before this element was checked."));
            }
        }
    }

    private static int CountDistinctElements(
        IReadOnlyList<ClashElementSnapshot> sideA,
        IReadOnlyList<ClashElementSnapshot> sideB)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in sideA)
            set.Add(ClashKeyGenerator.BuildElementKey(e.ModelKey, e.UniqueId));
        foreach (var e in sideB)
            set.Add(ClashKeyGenerator.BuildElementKey(e.ModelKey, e.UniqueId));
        return set.Count;
    }

    /// <summary>
    /// Fallback geometry resolver when no solid engine is provided: evaluates bounding boxes only
    /// and ALWAYS reports GeometryCheckMode.BoundingBoxOnly so findings are marked Uncertain (never Confirmed).
    /// </summary>
    public static PairGeometryMeasurement DefaultBoundingBoxOnlyResolver(
        ClashElementSnapshot a,
        ClashElementSnapshot b)
    {
        var boxA = a.BoundingBoxMm!;
        var boxB = b.BoundingBoxMm!;
        var intersect = boxA.IntersectBox(boxB);

        if (intersect is not null)
        {
            var minOverlap = Math.Min(intersect.SizeX, Math.Min(intersect.SizeY, intersect.SizeZ));
            return new PairGeometryMeasurement(
                Mode: GeometryCheckMode.BoundingBoxOnly,
                IsIntersecting: true,
                PenetrationMm: minOverlap,
                SurfaceGapMm: 0.0,
                ClashRegionMm: intersect,
                Notes: "Evaluated by bounding box only");
        }

        return new PairGeometryMeasurement(
            Mode: GeometryCheckMode.BoundingBoxOnly,
            IsIntersecting: false,
            PenetrationMm: 0.0,
            SurfaceGapMm: boxA.DistanceTo(boxB),
            ClashRegionMm: boxA.Union(boxB),
            Notes: "Evaluated by bounding box only");
    }
}
