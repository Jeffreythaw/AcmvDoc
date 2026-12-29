namespace AcmvDoc.Core.ClashCheck;

public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public double Dot(Vec3 o) => X * o.X + Y * o.Y + Z * o.Z;
    public Vec3 Cross(Vec3 o) => new(Y * o.Z - Z * o.Y, Z * o.X - X * o.Z, X * o.Y - Y * o.X);
}

public readonly record struct Triangle3(Vec3 A, Vec3 B, Vec3 C);

public enum MeshDistanceOutcome
{
    WithinLimit = 0,
    BeyondLimit = 1,
    TooComplex = 2
}

public readonly record struct MeshDistanceResult(
    MeshDistanceOutcome Outcome,
    double DistanceMm,
    Vec3 PointOnA,
    Vec3 PointOnB);

/// <summary>
/// Minimum distance between two triangulated surfaces. Compares whole triangles, not sample points,
/// so two long ducts crossing far from their ends are still measured correctly.
/// </summary>
public static class MeshDistance
{
    public const long DefaultMaxTrianglePairs = 20_000_000;

    private const double Tiny = 1e-12;

    public static MeshDistanceResult Measure(
        IReadOnlyList<Triangle3> a,
        IReadOnlyList<Triangle3> b,
        double limitMm,
        long maxTrianglePairs = DefaultMaxTrianglePairs)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        var beyond = new MeshDistanceResult(MeshDistanceOutcome.BeyondLimit, double.MaxValue, default, default);
        if (a.Count == 0 || b.Count == 0)
            return beyond;

        var limit = Math.Max(0, limitMm);
        var nearA = Near(a, BoundsOf(b), limit);
        var nearB = Near(b, BoundsOf(a), limit);
        if (nearA.Count == 0 || nearB.Count == 0)
            return beyond;
        if ((long)nearA.Count * nearB.Count > maxTrianglePairs)
            return beyond with { Outcome = MeshDistanceOutcome.TooComplex };

        var bestSq = limit * limit;
        var found = false;
        Vec3 bestA = default, bestB = default;

        foreach (var (ta, boxA) in nearA)
        {
            foreach (var (tb, boxB) in nearB)
            {
                if (boxA.DistanceSquaredTo(boxB) > bestSq)
                    continue;

                var (dSq, pa, pb) = TriangleTriangle(ta, tb);
                if (dSq > bestSq || (found && dSq >= bestSq))
                    continue;

                (bestSq, bestA, bestB, found) = (dSq, pa, pb, true);
                if (bestSq <= Tiny)
                    return new MeshDistanceResult(MeshDistanceOutcome.WithinLimit, 0, bestA, bestB);
            }
        }

        return found
            ? new MeshDistanceResult(MeshDistanceOutcome.WithinLimit, Math.Sqrt(bestSq), bestA, bestB)
            : beyond;
    }

    private static List<(Triangle3 Tri, Box Bounds)> Near(IReadOnlyList<Triangle3> tris, Box other, double limit)
    {
        var limitSq = limit * limit;
        var result = new List<(Triangle3, Box)>();
        foreach (var t in tris)
        {
            var box = Box.Of(t);
            if (box.DistanceSquaredTo(other) <= limitSq)
                result.Add((t, box));
        }
        return result;
    }

    private static Box BoundsOf(IReadOnlyList<Triangle3> tris)
    {
        var box = Box.Of(tris[0]);
        for (var i = 1; i < tris.Count; i++)
            box = box.Union(Box.Of(tris[i]));
        return box;
    }

    private static (double DistSq, Vec3 OnA, Vec3 OnB) TriangleTriangle(Triangle3 a, Triangle3 b)
    {
        (double DistSq, Vec3 OnA, Vec3 OnB) best = (double.MaxValue, default, default);

        void Consider(Vec3 pa, Vec3 pb)
        {
            var d = pa - pb;
            var sq = d.Dot(d);
            if (sq < best.DistSq)
                best = (sq, pa, pb);
        }

        for (var i = 0; i < 3; i++)
        {
            var (a0, a1) = EdgeOf(a, i);
            var (b0, b1) = EdgeOf(b, i);

            if (SegmentHitsTriangle(a0, a1, b) is { } hitB)
                return (0, hitB, hitB);
            if (SegmentHitsTriangle(b0, b1, a) is { } hitA)
                return (0, hitA, hitA);

            Consider(a0, ClosestOnTriangle(a0, b));
            Consider(ClosestOnTriangle(b0, a), b0);

            for (var j = 0; j < 3; j++)
            {
                var (e0, e1) = EdgeOf(b, j);
                var (pa, pb) = ClosestOnSegments(a0, a1, e0, e1);
                Consider(pa, pb);
            }
        }

        return best;
    }

    private static (Vec3 Start, Vec3 End) EdgeOf(Triangle3 t, int index) => index switch
    {
        0 => (t.A, t.B),
        1 => (t.B, t.C),
        _ => (t.C, t.A)
    };

    private static Vec3? SegmentHitsTriangle(Vec3 p, Vec3 q, Triangle3 t)
    {
        var dir = q - p;
        var e1 = t.B - t.A;
        var e2 = t.C - t.A;
        var h = dir.Cross(e2);
        var det = e1.Dot(h);
        if (Math.Abs(det) < Tiny)
            return null;

        var s = p - t.A;
        var u = s.Dot(h) / det;
        if (u < 0 || u > 1)
            return null;

        var k = s.Cross(e1);
        var v = dir.Dot(k) / det;
        if (v < 0 || u + v > 1)
            return null;

        var along = e2.Dot(k) / det;
        return along is >= 0 and <= 1 ? p + dir * along : null;
    }

    private static Vec3 ClosestOnTriangle(Vec3 p, Triangle3 t)
    {
        var ab = t.B - t.A;
        var ac = t.C - t.A;
        var ap = p - t.A;
        var d1 = ab.Dot(ap);
        var d2 = ac.Dot(ap);
        if (d1 <= 0 && d2 <= 0) return t.A;

        var bp = p - t.B;
        var d3 = ab.Dot(bp);
        var d4 = ac.Dot(bp);
        if (d3 >= 0 && d4 <= d3) return t.B;

        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0 && d1 - d3 > 0)
            return t.A + ab * (d1 / (d1 - d3));

        var cp = p - t.C;
        var d5 = ab.Dot(cp);
        var d6 = ac.Dot(cp);
        if (d6 >= 0 && d5 <= d6) return t.C;

        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0 && d2 - d6 > 0)
            return t.A + ac * (d2 / (d2 - d6));

        var va = d3 * d6 - d5 * d4;
        var bcSpan = (d4 - d3) + (d5 - d6);
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0 && bcSpan > 0)
            return t.B + (t.C - t.B) * ((d4 - d3) / bcSpan);

        var sum = va + vb + vc;
        return sum <= 0 ? t.A : t.A + ab * (vb / sum) + ac * (vc / sum);
    }

    private static (Vec3 OnFirst, Vec3 OnSecond) ClosestOnSegments(Vec3 p1, Vec3 q1, Vec3 p2, Vec3 q2)
    {
        var d1 = q1 - p1;
        var d2 = q2 - p2;
        var r = p1 - p2;
        var a = d1.Dot(d1);
        var e = d2.Dot(d2);
        var f = d2.Dot(r);

        if (a <= Tiny && e <= Tiny)
            return (p1, p2);

        double s, t;
        if (a <= Tiny)
        {
            (s, t) = (0, Math.Clamp(f / e, 0, 1));
        }
        else if (e <= Tiny)
        {
            (s, t) = (Math.Clamp(-d1.Dot(r) / a, 0, 1), 0);
        }
        else
        {
            var c = d1.Dot(r);
            var b = d1.Dot(d2);
            var denom = a * e - b * b;
            s = denom > Tiny * a * e ? Math.Clamp((b * f - c * e) / denom, 0, 1) : 0;
            t = (b * s + f) / e;
            if (t < 0)
                (s, t) = (Math.Clamp(-c / a, 0, 1), 0);
            else if (t > 1)
                (s, t) = (Math.Clamp((b - c) / a, 0, 1), 1);
        }

        return (p1 + d1 * s, p2 + d2 * t);
    }

    private readonly record struct Box(Vec3 Min, Vec3 Max)
    {
        public static Box Of(Triangle3 t) => new(Low(Low(t.A, t.B), t.C), High(High(t.A, t.B), t.C));

        public Box Union(Box o) => new(Low(Min, o.Min), High(Max, o.Max));

        public double DistanceSquaredTo(Box o)
        {
            var dx = Math.Max(0, Math.Max(Min.X - o.Max.X, o.Min.X - Max.X));
            var dy = Math.Max(0, Math.Max(Min.Y - o.Max.Y, o.Min.Y - Max.Y));
            var dz = Math.Max(0, Math.Max(Min.Z - o.Max.Z, o.Min.Z - Max.Z));
            return dx * dx + dy * dy + dz * dz;
        }

        private static Vec3 Low(Vec3 a, Vec3 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
        private static Vec3 High(Vec3 a, Vec3 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
    }
}
