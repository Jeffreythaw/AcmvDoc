namespace AcmvDoc.Core.ClashCheck;

/// <summary>
/// Builds deterministic, order-independent clash keys (ModelKey + UniqueId) and geometry
/// snapshots used to detect when an element has moved or changed size between runs.
/// </summary>
public static class ClashKeyGenerator
{
    public const string HostModelKey = "HOST";

    public static string NormalizeModelKey(string? modelKey) =>
        string.IsNullOrWhiteSpace(modelKey) ? HostModelKey : modelKey.Trim();

    public static string BuildElementKey(string? modelKey, string uniqueId)
    {
        var mk = NormalizeModelKey(modelKey);
        var uid = (uniqueId ?? string.Empty).Trim();
        return $"{mk}:{uid}";
    }

    public static string BuildElementIdKey(string? modelKey, long elementId)
    {
        var mk = NormalizeModelKey(modelKey);
        return $"{mk}#{elementId}";
    }

    public static string BuildClashKey(ClashElementSnapshot a, ClashElementSnapshot b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        var keyA = BuildElementKey(a.ModelKey, a.UniqueId);
        var keyB = BuildElementKey(b.ModelKey, b.UniqueId);

        return string.CompareOrdinal(keyA, keyB) <= 0
            ? $"{keyA}|{keyB}"
            : $"{keyB}|{keyA}";
    }

    public static ClashGeometrySnapshot BuildGeometrySnapshot(ClashElementSnapshot a, ClashElementSnapshot b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        var keyA = BuildElementKey(a.ModelKey, a.UniqueId);
        var keyB = BuildElementKey(b.ModelKey, b.UniqueId);

        var refA = new ClashElementGeometryRef(
            NormalizeModelKey(a.ModelKey),
            a.UniqueId.Trim(),
            (a.SizeDisplay ?? string.Empty).Trim(),
            RoundBox(a.BoundingBoxMm ?? new BoundingBoxMm(0, 0, 0, 0, 0, 0)));

        var refB = new ClashElementGeometryRef(
            NormalizeModelKey(b.ModelKey),
            b.UniqueId.Trim(),
            (b.SizeDisplay ?? string.Empty).Trim(),
            RoundBox(b.BoundingBoxMm ?? new BoundingBoxMm(0, 0, 0, 0, 0, 0)));

        return string.CompareOrdinal(keyA, keyB) <= 0
            ? new ClashGeometrySnapshot(refA, refB)
            : new ClashGeometrySnapshot(refB, refA);
    }

    public static bool HasGeometryChanged(
        ClashGeometrySnapshot previous,
        ClashGeometrySnapshot current,
        double positionToleranceMm = 2.0)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        return HasElementChanged(previous.First, current.First, positionToleranceMm)
            || HasElementChanged(previous.Second, current.Second, positionToleranceMm);
    }

    private static bool HasElementChanged(
        ClashElementGeometryRef prev,
        ClashElementGeometryRef curr,
        double toleranceMm)
    {
        if (!string.Equals(prev.SizeDisplay, curr.SizeDisplay, StringComparison.OrdinalIgnoreCase))
            return true;

        var a = prev.BoundsMm;
        var b = curr.BoundsMm;

        return Math.Abs(a.MinX - b.MinX) > toleranceMm
            || Math.Abs(a.MinY - b.MinY) > toleranceMm
            || Math.Abs(a.MinZ - b.MinZ) > toleranceMm
            || Math.Abs(a.MaxX - b.MaxX) > toleranceMm
            || Math.Abs(a.MaxY - b.MaxY) > toleranceMm
            || Math.Abs(a.MaxZ - b.MaxZ) > toleranceMm;
    }

    private static BoundingBoxMm RoundBox(BoundingBoxMm box) =>
        new(
            Math.Round(box.MinX, 1),
            Math.Round(box.MinY, 1),
            Math.Round(box.MinZ, 1),
            Math.Round(box.MaxX, 1),
            Math.Round(box.MaxY, 1),
            Math.Round(box.MaxZ, 1));
}
