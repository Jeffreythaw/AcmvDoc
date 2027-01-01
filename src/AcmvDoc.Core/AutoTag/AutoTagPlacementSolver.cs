namespace AcmvDoc.Core.AutoTag;

public sealed record AutoTagPlacementRequest(
    int Index,
    AutoTagPoint2D Anchor2D,
    double TagWidthMm,
    double TagHeightMm,
    AutoTagPoint2D Tangent2D,
    double ElementHalfThicknessMm,
    bool IsLinearRun);

public sealed record AutoTagPlacementDecision(
    int Index,
    AutoTagPoint2D HeadPosition2D,
    bool NeedsLeader,
    bool CheckPosition,
    AutoTagBox2D FinalBox);

/// <summary>
/// Pure-logic overlap-avoidance solver in view-plane millimeters.
/// Tries the element midpoint first (no leader), then a small ring of offsets on both sides (with leader),
/// avoiding all existing tags and previously placed new tags. If every spot overlaps, picks the spot
/// with the smallest overlap and flags CheckPosition = true.
/// </summary>
public static class AutoTagPlacementSolver
{
    public const double DefaultPaddingPaperMm = 1.0;
    public const double DefaultOffsetGapPaperMm = 2.0;
    public const double FallbackTagWidthPaperMm = 12.0;
    public const double FallbackTagHeightPaperMm = 4.0;

    /// <summary>
    /// Converts raw measurements of existing tags in a view into head-only collision boxes.
    /// Leaderless tags use their measured view bounding box. Tags with a leader have a huge
    /// bounding box covering the leader line, so we instead estimate a head box around
    /// <see cref="ExistingTagMeasurement.HeadPosition2D"/> using the median size of leaderless
    /// tags of the same type in the view, falling back to paper-size dimensions.
    /// </summary>
    public static IReadOnlyList<AutoTagBox2D> BuildExistingTagObstacleBoxes(
        IReadOnlyList<ExistingTagMeasurement> existingTags,
        int viewScale)
    {
        ArgumentNullException.ThrowIfNull(existingTags);

        var safeScale = Math.Max(1, viewScale);
        var fallbackW = FallbackTagWidthPaperMm * safeScale;
        var fallbackH = FallbackTagHeightPaperMm * safeScale;

        // Collect measured (width, height) of untouched leaderless tags grouped by tag TypeId
        var sizesByType = new Dictionary<long, List<(double Width, double Height)>>();
        foreach (var tag in existingTags)
        {
            if (tag.HasLeader || tag.FullBoundingBox2D is not { WidthMm: > 1.0, HeightMm: > 1.0 } box)
                continue;

            if (!sizesByType.TryGetValue(tag.TypeId, out var list))
            {
                list = [];
                sizesByType[tag.TypeId] = list;
            }
            list.Add((box.WidthMm, box.HeightMm));
        }

        var headSizeByType = new Dictionary<long, (double Width, double Height)>(sizesByType.Count);
        foreach (var (typeId, samples) in sizesByType)
        {
            var widths = samples.Select(s => s.Width).OrderBy(w => w).ToList();
            var heights = samples.Select(s => s.Height).OrderBy(h => h).ToList();
            headSizeByType[typeId] = (widths[widths.Count / 2], heights[heights.Count / 2]);
        }

        var boxes = new List<AutoTagBox2D>(existingTags.Count);
        foreach (var tag in existingTags)
        {
            if (!tag.HasLeader)
            {
                if (tag.FullBoundingBox2D is not null)
                    boxes.Add(tag.FullBoundingBox2D);
                else if (tag.HeadPosition2D is not null)
                    boxes.Add(AutoTagBox2D.FromCenterSize(tag.HeadPosition2D, fallbackW, fallbackH));
                continue;
            }

            if (tag.HeadPosition2D is not null)
            {
                var (w, h) = headSizeByType.TryGetValue(tag.TypeId, out var measured)
                    ? measured
                    : (fallbackW, fallbackH);
                boxes.Add(AutoTagBox2D.FromCenterSize(tag.HeadPosition2D, w, h));
            }
            else if (tag.FullBoundingBox2D is not null)
            {
                boxes.Add(tag.FullBoundingBox2D);
            }
        }

        return boxes;
    }

    public static IReadOnlyList<AutoTagPlacementDecision> Solve(
        IReadOnlyList<AutoTagPlacementRequest> requests,
        IReadOnlyList<AutoTagBox2D> existingTagBoxes,
        int viewScale,
        AutoTagBox2D? cropBox = null,
        double paddingPaperMm = DefaultPaddingPaperMm)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(existingTagBoxes);

        var safeScale = Math.Max(1, viewScale);
        var paddingMm = Math.Max(0, paddingPaperMm) * safeScale;
        var gapMm = DefaultOffsetGapPaperMm * safeScale;

        var occupied = new List<AutoTagBox2D>(existingTagBoxes.Count + requests.Count);
        occupied.AddRange(existingTagBoxes);

        var decisions = new List<AutoTagPlacementDecision>(requests.Count);

        foreach (var req in requests)
        {
            var width = Math.Max(1.0, req.TagWidthMm);
            var height = Math.Max(1.0, req.TagHeightMm);
            var candidates = BuildCandidates(req, width, height, gapMm);

            AutoTagPlacementDecision? freeDecision = null;
            CandidateScore? bestFallback = null;

            foreach (var cand in candidates)
            {
                var box = AutoTagBox2D.FromCenterSize(cand.Head, width, height);
                var paddedBox = box.Inflated(paddingMm);

                var overlapArea = 0.0;
                var hasOverlap = false;
                for (var i = 0; i < occupied.Count; i++)
                {
                    var area = paddedBox.IntersectionArea(occupied[i]);
                    if (area > 1e-3)
                    {
                        hasOverlap = true;
                        overlapArea += area;
                    }
                }

                var outsideCrop = cropBox is not null ? box.AreaOutside(cropBox) : 0.0;
                var inCrop = outsideCrop <= 1e-3;

                if (!hasOverlap && inCrop)
                {
                    freeDecision = new AutoTagPlacementDecision(
                        Index: req.Index,
                        HeadPosition2D: cand.Head,
                        NeedsLeader: cand.NeedsLeader,
                        CheckPosition: false,
                        FinalBox: box);
                    break;
                }

                var dist = req.Anchor2D.DistanceTo(cand.Head);
                var score = new CandidateScore(cand.Head, cand.NeedsLeader, box, overlapArea, outsideCrop, dist);
                if (bestFallback is null || IsBetterFallback(score, bestFallback))
                    bestFallback = score;
            }

            AutoTagPlacementDecision chosen;
            if (freeDecision is not null)
            {
                chosen = freeDecision;
            }
            else
            {
                var fb = bestFallback!;
                chosen = new AutoTagPlacementDecision(
                    Index: req.Index,
                    HeadPosition2D: fb.Head,
                    NeedsLeader: fb.NeedsLeader,
                    CheckPosition: true,
                    FinalBox: fb.Box);
            }

            occupied.Add(chosen.FinalBox);
            decisions.Add(chosen);
        }

        return decisions;
    }

    private static List<(AutoTagPoint2D Head, bool NeedsLeader)> BuildCandidates(
        AutoTagPlacementRequest req,
        double tagWidthMm,
        double tagHeightMm,
        double gapMm)
    {
        var list = new List<(AutoTagPoint2D, bool)>(20)
        {
            (req.Anchor2D, false)
        };

        var tLen = Math.Sqrt(req.Tangent2D.UMm * req.Tangent2D.UMm + req.Tangent2D.VMm * req.Tangent2D.VMm);
        var tu = tLen > 1e-6 ? req.Tangent2D.UMm / tLen : 1.0;
        var tv = tLen > 1e-6 ? req.Tangent2D.VMm / tLen : 0.0;
        var nu = -tv;
        var nv = tu;

        // Projected half-extents of the axis-aligned tag box along normal and tangent
        var halfTagNormal = 0.5 * (Math.Abs(nu) * tagWidthMm + Math.Abs(nv) * tagHeightMm);
        var halfTagTangent = 0.5 * (Math.Abs(tu) * tagWidthMm + Math.Abs(tv) * tagHeightMm);
        var halfElem = Math.Max(0, req.ElementHalfThicknessMm);

        var d1 = halfElem + halfTagNormal + gapMm;
        var d2 = d1 + 2.0 * halfTagNormal + gapMm;
        var d3 = d2 + 2.0 * halfTagNormal + gapMm;
        var stepAlong = Math.Max(halfTagTangent + gapMm, 1.5 * gapMm);

        void AddOffset(double along, double perp)
        {
            var u = req.Anchor2D.UMm + along * tu + perp * nu;
            var v = req.Anchor2D.VMm + along * tv + perp * nv;
            list.Add((new AutoTagPoint2D(u, v), true));
        }

        // Ring 1: directly above/below (both sides of the element), then shifted slightly along the run
        AddOffset(0, d1);
        AddOffset(0, -d1);
        if (!req.IsLinearRun)
        {
            var sideX = halfElem + tagWidthMm * 0.5 + gapMm;
            AddOffset(sideX, 0);
            AddOffset(-sideX, 0);
        }

        AddOffset(stepAlong, d1);
        AddOffset(-stepAlong, d1);
        AddOffset(stepAlong, -d1);
        AddOffset(-stepAlong, -d1);

        // Ring 2: second tier on both sides
        AddOffset(0, d2);
        AddOffset(0, -d2);
        AddOffset(stepAlong, d2);
        AddOffset(-stepAlong, d2);
        AddOffset(stepAlong, -d2);
        AddOffset(-stepAlong, -d2);

        // Ring 3: third tier on both sides
        AddOffset(0, d3);
        AddOffset(0, -d3);

        return list;
    }

    private static bool IsBetterFallback(CandidateScore candidate, CandidateScore current)
    {
        if (Math.Abs(candidate.OverlapArea - current.OverlapArea) > 1e-2)
            return candidate.OverlapArea < current.OverlapArea;

        if (Math.Abs(candidate.OutsideCropArea - current.OutsideCropArea) > 1e-2)
            return candidate.OutsideCropArea < current.OutsideCropArea;

        return candidate.Distance < current.Distance;
    }

    private sealed record CandidateScore(
        AutoTagPoint2D Head,
        bool NeedsLeader,
        AutoTagBox2D Box,
        double OverlapArea,
        double OutsideCropArea,
        double Distance);
}
