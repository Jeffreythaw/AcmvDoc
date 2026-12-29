using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.ClashCheck;

namespace AcmvDoc.ClashCheck.Services;

/// <summary>
/// Narrow-phase Revit geometry engine: confirms clashes via Solid boolean intersection and
/// measures surface-to-surface clearance on triangulated outer solids (including modeled insulation).
/// Whenever Revit solid operations fail, falls back explicitly to GeometryCheckMode.BoundingBoxOnly
/// so ClashEvaluator NEVER labels a box-only decision as Confirmed.
/// </summary>
public sealed class RevitSolidIntersectionEngine
{
    private readonly IReadOnlyDictionary<string, IReadOnlyList<Solid>> _solidsByElementKey;

    private readonly Dictionary<string, IReadOnlyList<Triangle3>?> _trianglesByElementKey = new(StringComparer.Ordinal);
    private readonly double _maxGapMm;

    /// <param name="maxGapMm">Largest gap that can still matter (clearance plus assumed insulation on both sides).</param>
    public RevitSolidIntersectionEngine(
        IReadOnlyDictionary<string, IReadOnlyList<Solid>> solidsByElementKey,
        double maxGapMm)
    {
        _maxGapMm = Math.Max(0, maxGapMm);
        ArgumentNullException.ThrowIfNull(solidsByElementKey);
        _solidsByElementKey = solidsByElementKey;
    }

    public PairGeometryMeasurement MeasurePair(ClashElementSnapshot a, ClashElementSnapshot b)
    {
        var keyA = ClashKeyGenerator.BuildElementKey(a.ModelKey, a.UniqueId);
        var keyB = ClashKeyGenerator.BuildElementKey(b.ModelKey, b.UniqueId);

        if (!_solidsByElementKey.TryGetValue(keyA, out var solidsA) || solidsA.Count == 0
            || !_solidsByElementKey.TryGetValue(keyB, out var solidsB) || solidsB.Count == 0)
        {
            return new PairGeometryMeasurement(
                Mode: GeometryCheckMode.NoSolid,
                IsIntersecting: false,
                PenetrationMm: 0,
                SurfaceGapMm: double.MaxValue,
                ClashRegionMm: null,
                Notes: "No solid geometry available for narrow-phase check");
        }

        try
        {
            BoundingBoxMm? unionIntersectBox = null;
            double maxPenetrationMm = 0.0;
            bool anyIntersection = false;
            bool solidFailed = false;

            foreach (var sa in solidsA)
            {
                foreach (var sb in solidsB)
                {
                    if (!BoxesOverlap(sa, sb))
                        continue;

                    try
                    {
                        var inter = BooleanOperationsUtils.ExecuteBooleanOperation(
                            sa,
                            sb,
                            BooleanOperationsType.Intersect);

                        if (inter is not null && inter.Volume > 1e-9)
                        {
                            anyIntersection = true;
                            var ibox = ComputeWorldBoundsMm(inter);
                            if (ibox is not null)
                            {
                                unionIntersectBox = unionIntersectBox is null ? ibox : unionIntersectBox.Union(ibox);
                                var pen = Math.Min(ibox.SizeX, Math.Min(ibox.SizeY, ibox.SizeZ));
                                if (pen > maxPenetrationMm)
                                    maxPenetrationMm = pen;
                            }
                        }
                    }
                    catch (Exception)
                    {
                        solidFailed = true;
                    }
                }
            }

            if (anyIntersection)
            {
                return new PairGeometryMeasurement(
                    Mode: GeometryCheckMode.SolidVerified,
                    IsIntersecting: true,
                    PenetrationMm: Math.Max(0.1, Math.Round(maxPenetrationMm, 1)),
                    SurfaceGapMm: 0.0,
                    ClashRegionMm: unionIntersectBox ?? a.BoundingBoxMm!.IntersectBox(b.BoundingBoxMm!) ?? a.BoundingBoxMm!.Union(b.BoundingBoxMm!));
            }

            if (solidFailed)
            {
                // Solid boolean failed on at least one sub-solid -> NEVER confirm; fall back to BoundingBoxOnly -> Uncertain.
                return ClashEvaluator.DefaultBoundingBoxOnlyResolver(a, b) with
                {
                    Notes = "Solid boolean failed; evaluated by bounding box only"
                };
            }

            var trianglesA = GetTriangles(keyA, solidsA);
            var trianglesB = GetTriangles(keyB, solidsB);
            if (trianglesA is null || trianglesB is null)
            {
                return ClashEvaluator.DefaultBoundingBoxOnlyResolver(a, b) with
                {
                    Notes = "Surface could not be triangulated; evaluated by bounding box only"
                };
            }

            var gap = MeshDistance.Measure(trianglesA, trianglesB, _maxGapMm);
            if (gap.Outcome == MeshDistanceOutcome.TooComplex)
            {
                return ClashEvaluator.DefaultBoundingBoxOnlyResolver(a, b) with
                {
                    Notes = "Geometry too detailed to measure; evaluated by bounding box only"
                };
            }

            var isWithinLimit = gap.Outcome == MeshDistanceOutcome.WithinLimit;
            return new PairGeometryMeasurement(
                Mode: GeometryCheckMode.SolidVerified,
                IsIntersecting: false,
                PenetrationMm: 0.0,
                SurfaceGapMm: gap.DistanceMm,
                ClashRegionMm: isWithinLimit ? BoxAround(gap.PointOnA, gap.PointOnB) : null);
        }
        catch (Exception)
        {
            return ClashEvaluator.DefaultBoundingBoxOnlyResolver(a, b) with
            {
                Notes = "Solid intersection error; evaluated by bounding box only"
            };
        }
    }

    /// <summary>Triangulates every face; null when any face cannot be triangulated (never measure a partial surface).</summary>
    private IReadOnlyList<Triangle3>? GetTriangles(string elementKey, IReadOnlyList<Solid> solids)
    {
        if (_trianglesByElementKey.TryGetValue(elementKey, out var cached))
            return cached;

        var triangles = Triangulate(solids);
        _trianglesByElementKey[elementKey] = triangles;
        return triangles;
    }

    private static List<Triangle3>? Triangulate(IReadOnlyList<Solid> solids)
    {
        var result = new List<Triangle3>();
        foreach (var solid in solids)
        {
            foreach (Face face in solid.Faces)
            {
                var mesh = face.Triangulate();
                if (mesh is null)
                    return null;

                for (var i = 0; i < mesh.NumTriangles; i++)
                {
                    var t = mesh.get_Triangle(i);
                    result.Add(new Triangle3(ToMm(t.get_Vertex(0)), ToMm(t.get_Vertex(1)), ToMm(t.get_Vertex(2))));
                }
            }
        }
        return result.Count == 0 ? null : result;
    }

    private static bool BoxesOverlap(Solid a, Solid b)
    {
        var boxA = ComputeWorldBoundsMm(a);
        var boxB = ComputeWorldBoundsMm(b);
        return boxA is null || boxB is null || boxA.Intersects(boxB);
    }

    private static Vec3 ToMm(XYZ p) => new(p.X.ToMillimeters(), p.Y.ToMillimeters(), p.Z.ToMillimeters());

    private static BoundingBoxMm BoxAround(Vec3 p, Vec3 q) => new(
        Math.Min(p.X, q.X), Math.Min(p.Y, q.Y), Math.Min(p.Z, q.Z),
        Math.Max(p.X, q.X), Math.Max(p.Y, q.Y), Math.Max(p.Z, q.Z));

    public static BoundingBoxMm? ComputeWorldBoundsMm(Solid solid)
    {
        var bb = solid.GetBoundingBox();
        if (bb is null)
            return null;

        var t = bb.Transform ?? Transform.Identity;
        var corners = new[]
        {
            new XYZ(bb.Min.X, bb.Min.Y, bb.Min.Z),
            new XYZ(bb.Max.X, bb.Min.Y, bb.Min.Z),
            new XYZ(bb.Min.X, bb.Max.Y, bb.Min.Z),
            new XYZ(bb.Max.X, bb.Max.Y, bb.Min.Z),
            new XYZ(bb.Min.X, bb.Min.Y, bb.Max.Z),
            new XYZ(bb.Max.X, bb.Min.Y, bb.Max.Z),
            new XYZ(bb.Min.X, bb.Max.Y, bb.Max.Z),
            new XYZ(bb.Max.X, bb.Max.Y, bb.Max.Z)
        };

        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

        foreach (var c in corners)
        {
            var w = t.OfPoint(c);
            minX = Math.Min(minX, w.X);
            minY = Math.Min(minY, w.Y);
            minZ = Math.Min(minZ, w.Z);
            maxX = Math.Max(maxX, w.X);
            maxY = Math.Max(maxY, w.Y);
            maxZ = Math.Max(maxZ, w.Z);
        }

        if (minX > maxX)
            return null;

        return new BoundingBoxMm(
            minX.ToMillimeters(),
            minY.ToMillimeters(),
            minZ.ToMillimeters(),
            maxX.ToMillimeters(),
            maxY.ToMillimeters(),
            maxZ.ToMillimeters());
    }
}
