namespace AcmvDoc.Core.ClashCheck;

/// <summary>
/// Minimal element projection needed to detect co-located same-category, same-size duplicate elements.
/// Shared by Clash Check and Model Check (Rule 11 DUPLICATE) without Revit API dependencies.
/// </summary>
public sealed record DuplicateCandidate(
    string ModelKey,
    string UniqueId,
    string CategoryKey,
    string SizeDisplay,
    double? NominalSizeMm,
    BoundingBoxMm BoundingBoxMm);

public sealed record DuplicatePairResult<T>(
    T First,
    T Second,
    double CenterOffsetMm,
    BoundingBoxMm RegionBoxMm);

/// <summary>
/// Detects overlapping elements of the same category, size, and location using a MinX sweep
/// (performing cheap coordinate and category checks before building any string keys).
/// </summary>
public static class DuplicateDetector
{
    private const double EpsilonMm = 1e-6;

    public static List<DuplicatePairResult<T>> FindDuplicates<T>(
        IReadOnlyList<T> items,
        Func<T, DuplicateCandidate?> selector,
        double positionToleranceMm,
        double sizeToleranceMm)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(selector);

        var posTol = Math.Max(0.0, positionToleranceMm);
        var sizeTol = Math.Max(0.0, sizeToleranceMm);
        var maxMinXOffset = posTol + sizeTol + EpsilonMm;

        var candidates = new List<(T Item, DuplicateCandidate Meta)>(items.Count);
        foreach (var item in items)
        {
            var meta = selector(item);
            if (meta is not null)
                candidates.Add((item, meta));
        }

        candidates.Sort((x, y) => x.Meta.BoundingBoxMm.MinX.CompareTo(y.Meta.BoundingBoxMm.MinX));

        var results = new List<DuplicatePairResult<T>>();
        for (var i = 0; i < candidates.Count; i++)
        {
            var (itemA, metaA) = candidates[i];
            var boxA = metaA.BoundingBoxMm;

            for (var j = i + 1; j < candidates.Count; j++)
            {
                var (itemB, metaB) = candidates[j];
                var boxB = metaB.BoundingBoxMm;

                if (boxB.MinX - boxA.MinX > maxMinXOffset)
                    break;

                if (!string.Equals(metaA.CategoryKey, metaB.CategoryKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!SizesMatch(metaA, metaB, sizeTol))
                    continue;

                var centerDist = boxA.CenterDistanceTo(boxB);
                if (centerDist > posTol + EpsilonMm)
                    continue;

                var boxSizeDiff = Math.Max(
                    Math.Abs(boxA.SizeX - boxB.SizeX),
                    Math.Max(
                        Math.Abs(boxA.SizeY - boxB.SizeY),
                        Math.Abs(boxA.SizeZ - boxB.SizeZ)));

                if (boxSizeDiff > sizeTol + EpsilonMm)
                    continue;

                // Cheap tests passed; now guard against identical element key
                if (string.Equals(metaA.ModelKey, metaB.ModelKey, StringComparison.Ordinal)
                    && string.Equals(metaA.UniqueId, metaB.UniqueId, StringComparison.Ordinal))
                {
                    continue;
                }

                results.Add(new DuplicatePairResult<T>(
                    First: itemA,
                    Second: itemB,
                    CenterOffsetMm: Math.Round(centerDist, 1),
                    RegionBoxMm: boxA.Union(boxB)));
            }
        }

        return results;
    }

    public static bool SizesMatch(DuplicateCandidate a, DuplicateCandidate b, double sizeTolMm)
    {
        if (a.NominalSizeMm.HasValue && b.NominalSizeMm.HasValue)
            return Math.Abs(a.NominalSizeMm.Value - b.NominalSizeMm.Value) <= sizeTolMm + EpsilonMm;

        if (!string.IsNullOrWhiteSpace(a.SizeDisplay) && !string.IsNullOrWhiteSpace(b.SizeDisplay))
            return string.Equals(a.SizeDisplay.Trim(), b.SizeDisplay.Trim(), StringComparison.OrdinalIgnoreCase);

        return true;
    }
}
