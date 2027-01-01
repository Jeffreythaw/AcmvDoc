namespace AcmvDoc.Core.AutoTag;

/// <summary>
/// Pure-logic Auto Tag planner (zero Revit dependency):
/// - Clips linear elements against the active view crop region
/// - Skips vertical/end-on runs and pieces too short on paper (constant paper mm * view scale)
/// - Groups inline ducts/pipes (connected directly or through fittings) with same size, system, and model into runs
/// - Runs never join across models (host vs link, or two instances of a link)
/// - Places one tag on the longest visible piece of a run, plus another every ~15 m on long runs
/// - A single very long duct/pipe that already has a tag stays as it is
/// - Skips runs already covered by existing tags unless the multi-piece run is long and has uncovered untagged stretches
/// </summary>
public static class AutoTagPlanner
{
    public const double MinPaperLengthMm = 8.0;
    public const double LongRunSpacingMm = 15_000.0;
    public const double VerticalProjectionRatioThreshold = 0.25;

    public static AutoTagPlanResult Plan(
        IReadOnlyList<AutoTagElementInput> elements,
        int viewScale,
        AutoTagBox2D? cropBox = null,
        double minPaperLengthMm = MinPaperLengthMm,
        double longRunSpacingMm = LongRunSpacingMm)
    {
        ArgumentNullException.ThrowIfNull(elements);

        var safeScale = Math.Max(1, viewScale);
        var minModelLengthMm = Math.Max(0, minPaperLengthMm) * safeScale;
        var spacingMm = Math.Max(1000.0, longRunSpacingMm);

        var skipped = new Dictionary<AutoTagSkipReason, int>
        {
            [AutoTagSkipReason.AlreadyTagged] = 0,
            [AutoTagSkipReason.Short] = 0,
            [AutoTagSkipReason.Vertical] = 0,
            [AutoTagSkipReason.SameRun] = 0
        };

        var targets = new List<AutoTagTarget>();
        var runCandidates = new List<ClippedSegment>();

        foreach (var elem in elements.OrderBy(e => e.Category).ThenBy(e => e.Key))
        {
            var info = AutoTagCatalog.Get(elem.Category);

            if (!elem.IsLinear || !info.IsLinearCurve)
            {
                if (elem.AlreadyTagged)
                {
                    skipped[AutoTagSkipReason.AlreadyTagged]++;
                    continue;
                }

                if (cropBox is not null && !cropBox.ContainsPoint(elem.Start2D))
                    continue;

                targets.Add(new AutoTagTarget(
                    Key: elem.Key,
                    Category: elem.Category,
                    Anchor2D: elem.Start2D,
                    NormalizedParameter: 0.5,
                    Tangent2D: new AutoTagPoint2D(1, 0),
                    PreferModelOrientation: false,
                    ElementHalfThicknessMm: Math.Max(0, elem.ElementHalfThicknessMm)));
                continue;
            }

            // Linear curve: check vertical / end-on first (unless already tagged)
            var projectedLen = elem.Start2D.DistanceTo(elem.End2D);
            var isVertical = elem.Length3DMm > 1e-3 && (projectedLen / elem.Length3DMm) < VerticalProjectionRatioThreshold;
            if (isVertical)
            {
                skipped[elem.AlreadyTagged ? AutoTagSkipReason.AlreadyTagged : AutoTagSkipReason.Vertical]++;
                continue;
            }

            var (visible, c0, c1, t0, t1) = ClipSegmentToBox(elem.Start2D, elem.End2D, cropBox);
            if (!visible)
                continue;

            var visibleLen = c0.DistanceTo(c1);
            var tangent = ComputeUnitTangent(c0, c1);

            if (!info.IsLinearRun)
            {
                // Flex ducts / flex pipes: tagged individually (no inline run grouping), horizontal orientation
                if (elem.AlreadyTagged)
                {
                    skipped[AutoTagSkipReason.AlreadyTagged]++;
                    continue;
                }

                if (visibleLen < minModelLengthMm)
                {
                    skipped[AutoTagSkipReason.Short]++;
                    continue;
                }

                targets.Add(new AutoTagTarget(
                    Key: elem.Key,
                    Category: elem.Category,
                    Anchor2D: Midpoint(c0, c1),
                    NormalizedParameter: (t0 + t1) * 0.5,
                    Tangent2D: tangent,
                    PreferModelOrientation: false,
                    ElementHalfThicknessMm: Math.Max(0, elem.ElementHalfThicknessMm)));
                continue;
            }

            runCandidates.Add(new ClippedSegment(elem, c0, c1, t0, t1, visibleLen, tangent));
        }

        PlanLinearRuns(runCandidates, minModelLengthMm, spacingMm, targets, skipped);

        return new AutoTagPlanResult(targets, skipped);
    }

    /// <summary>
    /// Liang-Barsky 2D segment clipping against an optional axis-aligned view crop rectangle.
    /// Returns the clipped endpoints and their normalized parameters [t0, t1] along p0 -> p1.
    /// </summary>
    public static (bool Visible, AutoTagPoint2D C0, AutoTagPoint2D C1, double T0, double T1) ClipSegmentToBox(
        AutoTagPoint2D p0,
        AutoTagPoint2D p1,
        AutoTagBox2D? box)
    {
        if (box is null)
            return (true, p0, p1, 0.0, 1.0);

        var du = p1.UMm - p0.UMm;
        var dv = p1.VMm - p0.VMm;

        var t0 = 0.0;
        var t1 = 1.0;

        if (!ClipTest(-du, p0.UMm - box.MinUMm, ref t0, ref t1)
            || !ClipTest(du, box.MaxUMm - p0.UMm, ref t0, ref t1)
            || !ClipTest(-dv, p0.VMm - box.MinVMm, ref t0, ref t1)
            || !ClipTest(dv, box.MaxVMm - p0.VMm, ref t0, ref t1))
        {
            return (false, p0, p1, 0.0, 0.0);
        }

        var c0 = new AutoTagPoint2D(p0.UMm + t0 * du, p0.VMm + t0 * dv);
        var c1 = new AutoTagPoint2D(p0.UMm + t1 * du, p0.VMm + t1 * dv);
        return (true, c0, c1, t0, t1);
    }

    private static bool ClipTest(double p, double q, ref double t0, ref double t1)
    {
        const double eps = 1e-9;
        if (Math.Abs(p) < eps)
            return q >= -eps;

        var r = q / p;
        if (p < 0)
        {
            if (r > t1 + eps) return false;
            if (r > t0) t0 = r;
        }
        else
        {
            if (r < t0 - eps) return false;
            if (r < t1) t1 = r;
        }

        return t0 <= t1 + eps;
    }

    private static void PlanLinearRuns(
        List<ClippedSegment> segments,
        double minModelLengthMm,
        double spacingMm,
        List<AutoTagTarget> targets,
        Dictionary<AutoTagSkipReason, int> skipped)
    {
        if (segments.Count == 0)
            return;

        var byKey = segments.ToDictionary(s => s.Input.Key);

        // Build symmetric undirected adjacency between inline neighbors in the SAME model (LinkInstanceId)
        // with the same category, system, and size. Runs never join across models.
        var adj = new Dictionary<AutoTagElementKey, HashSet<AutoTagElementKey>>(segments.Count);
        foreach (var seg in segments)
            adj[seg.Input.Key] = new HashSet<AutoTagElementKey>();

        foreach (var seg in segments)
        {
            var a = seg.Input;
            foreach (var neighborKey in a.InlineNeighborKeys)
            {
                if (neighborKey == a.Key
                    || neighborKey.LinkInstanceId != a.Key.LinkInstanceId
                    || !byKey.TryGetValue(neighborKey, out var otherSeg))
                {
                    continue;
                }

                var b = otherSeg.Input;
                if (a.Category == b.Category
                    && a.Key.LinkInstanceId == b.Key.LinkInstanceId
                    && string.Equals(a.SystemKey, b.SystemKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(a.SizeKey, b.SizeKey, StringComparison.OrdinalIgnoreCase))
                {
                    adj[a.Key].Add(b.Key);
                    adj[b.Key].Add(a.Key);
                }
            }
        }

        var visited = new HashSet<AutoTagElementKey>();
        foreach (var seg in segments.OrderBy(s => s.Input.Category).ThenBy(s => s.Input.Key))
        {
            var seedKey = seg.Input.Key;
            if (!visited.Add(seedKey))
                continue;

            var componentKeys = new List<AutoTagElementKey>();
            var q = new Queue<AutoTagElementKey>();
            q.Enqueue(seedKey);
            while (q.Count > 0)
            {
                var curr = q.Dequeue();
                componentKeys.Add(curr);
                foreach (var next in adj[curr].OrderBy(x => x))
                {
                    if (visited.Add(next))
                        q.Enqueue(next);
                }
            }

            var ordered = OrderRunChain(componentKeys, byKey, adj);
            PlanSingleRun(ordered, minModelLengthMm, spacingMm, targets, skipped);
        }
    }

    private static List<ClippedSegment> OrderRunChain(
        List<AutoTagElementKey> componentKeys,
        Dictionary<AutoTagElementKey, ClippedSegment> byKey,
        Dictionary<AutoTagElementKey, HashSet<AutoTagElementKey>> adj)
    {
        if (componentKeys.Count == 1)
            return [byKey[componentKeys[0]]];

        // Start from a degree-1 end (lowest key) so stations advance monotonically along the run
        var startKey = componentKeys
            .OrderBy(k => adj[k].Count == 1 ? 0 : 1)
            .ThenBy(k => k)
            .First();

        var ordered = new List<ClippedSegment>(componentKeys.Count);
        var seen = new HashSet<AutoTagElementKey> { startKey };
        var stack = new Stack<AutoTagElementKey>();
        stack.Push(startKey);

        while (stack.Count > 0)
        {
            var curr = stack.Pop();
            ordered.Add(byKey[curr]);
            foreach (var next in adj[curr].OrderByDescending(x => x))
            {
                if (seen.Add(next))
                    stack.Push(next);
            }
        }

        return ordered;
    }

    private static void PlanSingleRun(
        List<ClippedSegment> chain,
        double minModelLengthMm,
        double spacingMm,
        List<AutoTagTarget> targets,
        Dictionary<AutoTagSkipReason, int> skipped)
    {
        // Cumulative linear intervals [StartS, EndS] along the run, tracking whether each piece runs reversed along the chain
        var intervals = new List<(ClippedSegment Seg, double StartS, double EndS, bool Reversed)>(chain.Count);
        var cursor = 0.0;
        var coveredStations = new List<double>();
        var eligibleIndices = new List<int>();
        var shortUntaggedIndices = new List<int>();
        AutoTagPoint2D? prevEnd = null;

        for (var i = 0; i < chain.Count; i++)
        {
            var seg = chain[i];
            var reversed = false;
            if (prevEnd is not null)
            {
                reversed = seg.C1.DistanceTo(prevEnd) < seg.C0.DistanceTo(prevEnd);
            }
            else if (chain.Count > 1)
            {
                var next = chain[1];
                var d0 = Math.Min(seg.C0.DistanceTo(next.C0), seg.C0.DistanceTo(next.C1));
                var d1 = Math.Min(seg.C1.DistanceTo(next.C0), seg.C1.DistanceTo(next.C1));
                reversed = d0 < d1;
            }

            prevEnd = reversed ? seg.C0 : seg.C1;

            var startS = cursor;
            var endS = cursor + seg.VisibleLengthMm;
            cursor = endS;
            intervals.Add((seg, startS, endS, reversed));

            if (seg.Input.AlreadyTagged)
            {
                // A piece that already has a tag (including a single very long duct) stays as it is.
                skipped[AutoTagSkipReason.AlreadyTagged]++;
                if (seg.Input.ExistingTagPositions.Count > 0)
                {
                    foreach (var tagPos in seg.Input.ExistingTagPositions)
                    {
                        var localFrac = ProjectPointFraction(seg.C0, seg.C1, tagPos);
                        if (reversed)
                            localFrac = 1.0 - localFrac;
                        coveredStations.Add(startS + localFrac * seg.VisibleLengthMm);
                    }
                }
                else
                {
                    coveredStations.Add((startS + endS) * 0.5);
                }
            }
            else if (seg.VisibleLengthMm < minModelLengthMm)
            {
                shortUntaggedIndices.Add(i);
            }
            else
            {
                eligibleIndices.Add(i);
            }
        }

        // Short untagged pieces are never tagged
        skipped[AutoTagSkipReason.Short] += shortUntaggedIndices.Count;

        if (eligibleIndices.Count == 0)
            return;

        var totalRunLength = cursor;
        var taggedPieceIndices = new HashSet<int>();
        var placementsByPiece = new Dictionary<int, List<double>>();

        void AddPlacement(int pieceIdx, double stationS)
        {
            taggedPieceIndices.Add(pieceIdx);
            if (!placementsByPiece.TryGetValue(pieceIdx, out var list))
            {
                list = [];
                placementsByPiece[pieceIdx] = list;
            }
            list.Add(stationS);
            coveredStations.Add(stationS);
        }

        var longestIdx = eligibleIndices
            .OrderByDescending(i => intervals[i].Seg.VisibleLengthMm)
            .ThenBy(i => intervals[i].Seg.Input.Key)
            .First();

        if (totalRunLength <= spacingMm + 1e-3)
        {
            // Short or medium run (<= 15 m): skip entirely if already tagged anywhere on the run
            if (coveredStations.Count == 0)
            {
                var (_, s0, s1, _) = intervals[longestIdx];
                AddPlacement(longestIdx, (s0 + s1) * 0.5);
            }
        }
        else
        {
            // Long run (> 15 m): place a tag roughly every 15 m wherever existing tags do not already cover
            var stationCount = Math.Max(2, (int)Math.Ceiling(totalRunLength / spacingMm));
            var step = totalRunLength / stationCount;
            var coverageRadius = spacingMm * 0.5;
            var hadExistingTags = coveredStations.Count > 0;

            for (var k = 0; k < stationCount; k++)
            {
                var idealS = (k + 0.5) * step;
                if (coveredStations.Any(s => Math.Abs(s - idealS) <= coverageRadius))
                    continue;

                var bestPiece = FindEligiblePieceNearStation(intervals, eligibleIndices, idealS, coverageRadius);
                if (bestPiece >= 0)
                {
                    var (_, s0, s1, _) = intervals[bestPiece];
                    var clampedS = Math.Clamp(idealS, s0, s1);
                    AddPlacement(bestPiece, clampedS);
                }
            }

            // If there were no existing tags on the run at all and stations didn't hit an eligible piece, tag the longest piece
            if (!hadExistingTags && placementsByPiece.Count == 0)
            {
                var (_, s0, s1, _) = intervals[longestIdx];
                AddPlacement(longestIdx, (s0 + s1) * 0.5);
            }
        }

        // Convert planned stations to concrete AutoTagTargets
        foreach (var (pieceIdx, stations) in placementsByPiece.OrderBy(kv => kv.Key))
        {
            var (seg, startS, endS, reversed) = intervals[pieceIdx];
            var len = Math.Max(1e-6, seg.VisibleLengthMm);

            if (stations.Count == 1 && seg.VisibleLengthMm <= spacingMm)
            {
                // Single tag on a normal-length piece: prefer the clean visible midpoint
                var midS = (startS + endS) * 0.5;
                var targetS = stations[0];
                var useMid = !coveredStations.Any(s => Math.Abs(s - targetS) > 1e-3 && Math.Abs(s - midS) < spacingMm * 0.25);
                var chosenS = useMid ? midS : targetS;
                var localFrac = Math.Clamp((chosenS - startS) / len, 0.15, 0.85);
                if (reversed)
                    localFrac = 1.0 - localFrac;
                targets.Add(CreateTargetAtFraction(seg, useMid ? 0.5 : localFrac));
            }
            else
            {
                foreach (var s in stations.OrderBy(x => x))
                {
                    var localFrac = Math.Clamp((s - startS) / len, 0.1, 0.9);
                    if (reversed)
                        localFrac = 1.0 - localFrac;
                    targets.Add(CreateTargetAtFraction(seg, localFrac));
                }
            }
        }

        // Remaining untagged eligible pieces in the run were skipped because the same run is already covered
        foreach (var idx in eligibleIndices)
        {
            if (!taggedPieceIndices.Contains(idx))
                skipped[AutoTagSkipReason.SameRun]++;
        }
    }

    private static int FindEligiblePieceNearStation(
        List<(ClippedSegment Seg, double StartS, double EndS, bool Reversed)> intervals,
        List<int> eligibleIndices,
        double stationS,
        double maxDistanceMm)
    {
        var bestIdx = -1;
        var bestDist = double.MaxValue;
        var bestLen = -1.0;

        foreach (var idx in eligibleIndices)
        {
            var (seg, s0, s1, _) = intervals[idx];
            var dist = stationS < s0 ? s0 - stationS : stationS > s1 ? stationS - s1 : 0.0;
            if (dist > maxDistanceMm)
                continue;

            if (dist < bestDist - 1e-3
                || (Math.Abs(dist - bestDist) <= 1e-3 && seg.VisibleLengthMm > bestLen))
            {
                bestIdx = idx;
                bestDist = dist;
                bestLen = seg.VisibleLengthMm;
            }
        }

        return bestIdx;
    }

    private static AutoTagTarget CreateTargetAtFraction(ClippedSegment seg, double visibleFrac)
    {
        var anchor = new AutoTagPoint2D(
            seg.C0.UMm + visibleFrac * (seg.C1.UMm - seg.C0.UMm),
            seg.C0.VMm + visibleFrac * (seg.C1.VMm - seg.C0.VMm));
        var normParam = seg.T0 + visibleFrac * (seg.T1 - seg.T0);
        return new AutoTagTarget(
            Key: seg.Input.Key,
            Category: seg.Input.Category,
            Anchor2D: anchor,
            NormalizedParameter: Math.Clamp(normParam, 0.0, 1.0),
            Tangent2D: seg.Tangent,
            PreferModelOrientation: true,
            ElementHalfThicknessMm: Math.Max(0, seg.Input.ElementHalfThicknessMm));
    }

    private static double ProjectPointFraction(AutoTagPoint2D c0, AutoTagPoint2D c1, AutoTagPoint2D pt)
    {
        var du = c1.UMm - c0.UMm;
        var dv = c1.VMm - c0.VMm;
        var lenSq = du * du + dv * dv;
        if (lenSq < 1e-9)
            return 0.5;

        var t = ((pt.UMm - c0.UMm) * du + (pt.VMm - c0.VMm) * dv) / lenSq;
        return Math.Clamp(t, 0.0, 1.0);
    }

    private static AutoTagPoint2D Midpoint(AutoTagPoint2D a, AutoTagPoint2D b) =>
        new((a.UMm + b.UMm) * 0.5, (a.VMm + b.VMm) * 0.5);

    private static AutoTagPoint2D ComputeUnitTangent(AutoTagPoint2D a, AutoTagPoint2D b)
    {
        var du = b.UMm - a.UMm;
        var dv = b.VMm - a.VMm;
        var len = Math.Sqrt(du * du + dv * dv);
        if (len < 1e-9)
            return new AutoTagPoint2D(1, 0);

        // Normalize so tangent generally points right (or up if vertical) for consistent side offsets
        var tu = du / len;
        var tv = dv / len;
        if (tu < -1e-6 || (Math.Abs(tu) <= 1e-6 && tv < 0))
        {
            tu = -tu;
            tv = -tv;
        }

        return new AutoTagPoint2D(tu, tv);
    }

    private sealed record ClippedSegment(
        AutoTagElementInput Input,
        AutoTagPoint2D C0,
        AutoTagPoint2D C1,
        double T0,
        double T1,
        double VisibleLengthMm,
        AutoTagPoint2D Tangent);
}
