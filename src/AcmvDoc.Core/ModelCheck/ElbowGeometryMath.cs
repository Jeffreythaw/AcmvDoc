using System.Globalization;

namespace AcmvDoc.Core.ModelCheck;

public enum ElbowCalcOutcome
{
    Computed = 0,
    SquareElbow = 1,
    Uncertain = 2
}

public sealed record ElbowGeometryResult(
    ElbowCalcOutcome Outcome,
    double? RadiusMm,
    double? WidthInBendPlaneMm,
    double? Ratio,
    double? TurningAngleDeg,
    double? Length1Mm,
    double? Length2Mm,
    string Reason);

/// <summary>
/// Pure 3D geometry calculations for Rule 2 (ELBOW) computed strictly from two connectors:
/// R = L / tan(turningAngle / 2), where L is the distance from each connector to the
/// intersection of the two connector axes. Zero Revit API dependency.
/// </summary>
public static class ElbowGeometryMath
{
    public const double AxisMeetingToleranceMm = 2.0;
    public const double EqualLengthToleranceMm = 2.0;
    public const double EqualLengthRelativeTolerance = 0.02;
    public const double SizeMatchToleranceMm = 1.0;
    public const double AlignmentDotThreshold = 0.99;

    public static ElbowGeometryResult Analyze(ModelCheckElementSnapshot element)
    {
        ArgumentNullException.ThrowIfNull(element);

        if (element.IsSquareElbow)
        {
            return new ElbowGeometryResult(
                Outcome: ElbowCalcOutcome.SquareElbow,
                RadiusMm: null,
                WidthInBendPlaneMm: null,
                Ratio: null,
                TurningAngleDeg: null,
                Length1Mm: null,
                Length2Mm: null,
                Reason: "Square/mitred elbow: check turning vanes.");
        }

        var physicalConns = (element.Connectors ?? Array.Empty<ConnectorSnapshot>())
            .Where(c => !c.IsLogical && (c.Domain == ConnectorDomainKind.Hvac || c.Domain == ConnectorDomainKind.Piping))
            .ToList();

        if (physicalConns.Count != 2)
        {
            return Uncertain($"Elbow requires 2 HVAC/piping connectors, found {physicalConns.Count}.");
        }

        var c1 = physicalConns[0];
        var c2 = physicalConns[1];

        if (!c1.BasisZ.TryNormalize(out var z1) || !c2.BasisZ.TryNormalize(out var z2))
        {
            return Uncertain("Missing or zero connector direction vector.");
        }

        // Inward directions along the elbow legs from each connector toward the intersection
        var d1 = z1.Negate();
        var d2 = z2.Negate();

        // Turning angle theta between incoming flow direction (d1 = -z1) and outgoing direction (z2)
        var cosTheta = Math.Clamp(d1.Dot(z2), -1.0, 1.0);
        var thetaRad = Math.Acos(cosTheta);
        var thetaDeg = thetaRad * (180.0 / Math.PI);

        if (thetaDeg < 1.0 || thetaDeg > 179.0)
        {
            return Uncertain(string.Create(CultureInfo.InvariantCulture,
                $"Connector axes are collinear or parallel (turning angle {thetaDeg:0.0} deg); intersection undefined."));
        }

        // Closest points on Line 1: P1(t1) = O1 + t1 * d1 and Line 2: P2(t2) = O2 + t2 * d2
        var w0 = c1.OriginMm.Subtract(c2.OriginMm);
        var b = d1.Dot(d2);
        var denom = 1.0 - b * b;
        if (denom < 1e-6)
        {
            return Uncertain("Connector axes are parallel and do not meet.");
        }

        var d = d1.Dot(w0);
        var e = d2.Dot(w0);
        var t1 = (b * e - d) / denom;
        var t2 = (e - b * d) / denom;

        var q1 = c1.OriginMm.AddScaled(d1, t1);
        var q2 = c2.OriginMm.AddScaled(d2, t2);
        var skewMm = q1.DistanceTo(q2);

        if (skewMm > AxisMeetingToleranceMm)
        {
            return Uncertain(string.Create(CultureInfo.InvariantCulture,
                $"Connector axes do not meet (skew distance {skewMm:0.0} mm > {AxisMeetingToleranceMm:0.0} mm)."));
        }

        if (t1 <= 0.0 || t2 <= 0.0)
        {
            return Uncertain(string.Create(CultureInfo.InvariantCulture,
                $"Connector axes do not meet inward (L1={t1:0.0} mm, L2={t2:0.0} mm)."));
        }

        var lDiff = Math.Abs(t1 - t2);
        var lTol = Math.Max(EqualLengthToleranceMm, EqualLengthRelativeTolerance * Math.Max(t1, t2));
        if (lDiff > lTol)
        {
            return Uncertain(string.Create(CultureInfo.InvariantCulture,
                $"Unequal connector-to-intersection lengths (L1={t1:0.0} mm, L2={t2:0.0} mm)."));
        }

        var lAvg = (t1 + t2) * 0.5;
        var tanHalf = Math.Tan(thetaRad * 0.5);
        if (tanHalf < 1e-6)
        {
            return Uncertain("Turning angle too small to compute centreline radius.");
        }

        var radiusMm = lAvg / tanHalf;

        var (widthOk, widthMm, widthErr) = ResolveBendPlaneWidthMm(c1, c2, d1, d2);
        if (!widthOk || !widthMm.HasValue || widthMm.Value <= 1e-6)
        {
            return new ElbowGeometryResult(
                Outcome: ElbowCalcOutcome.Uncertain,
                RadiusMm: Math.Round(radiusMm, 1),
                WidthInBendPlaneMm: null,
                Ratio: null,
                TurningAngleDeg: Math.Round(thetaDeg, 1),
                Length1Mm: Math.Round(t1, 1),
                Length2Mm: Math.Round(t2, 1),
                Reason: widthErr ?? "Missing or invalid bend-plane duct width / diameter.");
        }

        var ratio = radiusMm / widthMm.Value;
        return new ElbowGeometryResult(
            Outcome: ElbowCalcOutcome.Computed,
            RadiusMm: Math.Round(radiusMm, 1),
            WidthInBendPlaneMm: Math.Round(widthMm.Value, 1),
            Ratio: ratio,
            TurningAngleDeg: Math.Round(thetaDeg, 1),
            Length1Mm: Math.Round(t1, 1),
            Length2Mm: Math.Round(t2, 1),
            Reason: string.Empty);
    }

    private static (bool Ok, double? WidthMm, string? Error) ResolveBendPlaneWidthMm(
        ConnectorSnapshot c1,
        ConnectorSnapshot c2,
        Vector3Mm d1,
        Vector3Mm d2)
    {
        if (c1.Shape == ConnectorShapeKind.Round && c2.Shape == ConnectorShapeKind.Round)
        {
            var dia1 = c1.DiameterMm;
            var dia2 = c2.DiameterMm;
            if (!dia1.HasValue || dia1.Value <= 0 || !dia2.HasValue || dia2.Value <= 0)
                return (false, null, "Round elbow connector diameter is missing or zero.");

            if (Math.Abs(dia1.Value - dia2.Value) > SizeMatchToleranceMm)
                return (false, null, string.Create(CultureInfo.InvariantCulture, $"Round elbow connectors have unequal diameters ({dia1.Value:0.0} mm vs {dia2.Value:0.0} mm)."));

            return (true, dia1.Value, null);
        }

        if ((c1.Shape is ConnectorShapeKind.Rectangular or ConnectorShapeKind.Oval)
            && c1.Shape == c2.Shape)
        {
            var bendNormalRaw = d1.Cross(d2);
            if (!bendNormalRaw.TryNormalize(out var bendNormal))
                return (false, null, "Cannot determine bend plane normal from connector axes.");

            var w1 = ResolveSingleConnectorBendWidth(c1, d1, bendNormal, out var err1);
            if (!w1.HasValue)
                return (false, null, err1);

            var w2 = ResolveSingleConnectorBendWidth(c2, d2, bendNormal, out var err2);
            if (!w2.HasValue)
                return (false, null, err2);

            if (Math.Abs(w1.Value - w2.Value) > SizeMatchToleranceMm)
                return (false, null, string.Create(CultureInfo.InvariantCulture, $"Elbow connectors have unequal bend-plane widths ({w1.Value:0.0} mm vs {w2.Value:0.0} mm)."));

            return (true, w1.Value, null);
        }

        return (false, null, $"Unsupported or mismatched elbow connector shapes ({c1.Shape} vs {c2.Shape}).");
    }

    private static double? ResolveSingleConnectorBendWidth(
        ConnectorSnapshot conn,
        Vector3Mm inwardDir,
        Vector3Mm bendNormal,
        out string? error)
    {
        error = null;
        if (!conn.WidthMm.HasValue || conn.WidthMm.Value <= 0 || !conn.HeightMm.HasValue || conn.HeightMm.Value <= 0)
        {
            error = "Rectangular/oval elbow connector width or height is missing or zero.";
            return null;
        }

        if (!conn.BasisX.TryNormalize(out var bx) || !conn.BasisY.TryNormalize(out var by))
        {
            error = "Connector local axes (BasisX/BasisY) are missing; cannot determine width in bend plane.";
            return null;
        }

        var inPlaneRaw = bendNormal.Cross(inwardDir);
        if (!inPlaneRaw.TryNormalize(out var inPlaneDir))
        {
            error = "Cannot determine in-plane direction for connector.";
            return null;
        }

        var alignX = Math.Abs(inPlaneDir.Dot(bx));
        var alignY = Math.Abs(inPlaneDir.Dot(by));

        if (alignX >= AlignmentDotThreshold)
            return conn.WidthMm.Value;

        if (alignY >= AlignmentDotThreshold)
            return conn.HeightMm.Value;

        error = "Connector cross-section axes are rotated relative to the bend plane; bend-plane width is uncertain.";
        return null;
    }

    private static ElbowGeometryResult Uncertain(string reason) =>
        new(ElbowCalcOutcome.Uncertain, null, null, null, null, null, null, reason);
}
