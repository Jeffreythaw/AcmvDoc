using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Models;
using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;

namespace AcmvDoc.ClashCheck.Services;

internal static class ClashSelfTest
{
    public static string Run()
    {
        var lines = new List<string>();
        Check("Overlap", -100, () => Box(0), () => Box(100));
        Check("Gap 30", 30, () => Box(0), () => Box(230));
        Check("Gap 50 exactly", 50, () => Box(0), () => Box(250));
        Check("Gap 60", 60, () => Box(0), () => Box(260));
        Check("Touching", 0, () => Box(0), () => Box(200));
        Check("Pipe inside beam", -100, Pipe, () => Box(0), pipe: true);
        Check("Rotated duct", -100, () => SolidUtils.CreateTransformed(Box(0),
            Transform.CreateRotationAtPoint(XYZ.BasisZ, Math.PI / 4, Point(100, 100))), () => Box(0, 100));
        Check("Linked transform", -100, () => Box(0), () => SolidUtils.CreateTransformed(Box(1100),
            Transform.CreateTranslation(Point(-1000, 0))), linked: true);
        return string.Join(Environment.NewLine, lines);

        void Check(string name, double expected, Func<Solid> first, Func<Solid> second,
            bool pipe = false, bool linked = false)
        {
            string kind = expected < 0 ? "Confirmed" : expected < 50 ? "Clearance" : "Clear";
            string wanted = $"{kind} {Math.Abs(expected)} mm";
            try
            {
                using var sa = first();
                using var sb = second();
                var a = Snapshot(sa, 1, "HOST", pipe ? "OST_PipeCurves" : "OST_DuctCurves");
                var b = Snapshot(sb, 2, linked ? "LINK" : "HOST", "OST_StructuralFraming");
                var engine = new RevitSolidIntersectionEngine(new Dictionary<string, IReadOnlyList<Solid>>
                {
                    [ClashKeyGenerator.BuildElementKey(a.ModelKey, a.UniqueId)] = [sa],
                    [ClashKeyGenerator.BuildElementKey(b.ModelKey, b.UniqueId)] = [sb]
                }, 100);
                var measured = engine.MeasurePair(a, b);
                var report = ClashEvaluator.Evaluate([a], [b], ClashPreChecker.RunPreCheck([], [], [], [], 50),
                    new(50, false, ClashScopeKind.WholeModel, "Self-test", ClashCheckConfig.CreateDefault()),
                    [], (_, _) => measured);
                var finding = report.Findings.SingleOrDefault();
                var actualKind = finding?.ResultKind.ToString() ?? "Clear";
                var distance = measured.IsIntersecting ? -measured.PenetrationMm : measured.SurfaceGapMm;
                var shown = finding is null ? distance : measured.IsIntersecting ? -finding.PenetrationMm : finding.SurfaceGapMm;
                var pass = measured.Mode == GeometryCheckMode.SolidVerified && report.Coverage.IsFullCoverage
                    && actualKind == kind && Math.Abs(distance - expected) < 0.1 && Math.Abs(shown - expected) < 0.1;
                lines.Add($"{(pass ? "PASS" : "FAIL")} {name}: expected {wanted}, actual {actualKind} {Math.Abs(shown):0.##} mm" +
                    (pass ? "" : $" ({measured.Mode}, measured {distance:0.##} mm)"));
            }
            catch (Exception ex)
            {
                lines.Add($"FAIL {name}: expected {wanted}, actual error: {ex.Message}");
            }
        }
    }

    private static ClashElementSnapshot Snapshot(Solid solid, long id, string model, string category) =>
        new(id, $"Test-{id}", model, model, category, category, category, "", "Test", "", null,
            RevitSolidIntersectionEngine.ComputeWorldBoundsMm(solid), true);

    private static XYZ Point(double x, double y, double z = 0) =>
        new(x.FromMillimeters(), y.FromMillimeters(), z.FromMillimeters());

    private static Solid Box(double x, double z = 0)
    {
        XYZ[] points = [Point(x, 0, z), Point(x + 200, 0, z), Point(x + 200, 200, z), Point(x, 200, z)];
        using var loop = new CurveLoop();
        for (int i = 0; i < points.Length; i++)
            loop.Append(Line.CreateBound(points[i], points[(i + 1) % points.Length]));
        return GeometryCreationUtilities.CreateExtrusionGeometry([loop], XYZ.BasisZ, 200.0.FromMillimeters());
    }

    private static Solid Pipe()
    {
        using var loop = new CurveLoop();
        var center = Point(100, 100, 25);
        for (int i = 0; i < 2; i++)
            loop.Append(Arc.Create(center, 50.0.FromMillimeters(), i * Math.PI, (i + 1) * Math.PI, XYZ.BasisX, XYZ.BasisY));
        return GeometryCreationUtilities.CreateExtrusionGeometry([loop], XYZ.BasisZ, 150.0.FromMillimeters());
    }
}
