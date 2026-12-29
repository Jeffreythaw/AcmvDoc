using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.ModelCheck;
using AcmvDoc.Core.Models;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class ModelCheckRules1To6Tests
{
    private static ModelCheckReport RunSingleRule(
        ModelCheckRuleId rule,
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig? config = null)
    {
        var input = new ModelCheckInput(
            Elements: elements,
            HostGrids: Array.Empty<GridLineSnapshot>(),
            SelectedPlanViews: Array.Empty<PlanViewTagSnapshot>(),
            PreExistingNotChecked: Array.Empty<ModelCheckNotCheckedItem>());

        var options = new ModelCheckRunOptions(
            EnabledRules: new HashSet<ModelCheckRuleId> { rule },
            Scope: ModelCheckScopeKind.WholeModel,
            ScopeDescription: "Test",
            Config: config ?? ModelCheckConfig.CreateDefault());

        return ModelCheckEvaluator.Evaluate(input, options);
    }

    private static ModelCheckElementSnapshot Make90DegRectElbow(
        long id,
        double radiusMm,
        double widthInPlaneMm,
        double heightOutOfPlaneMm,
        bool bendAlongBasisX = true,
        bool isPipe = false,
        bool isSquare = false,
        double l2OverrideMm = double.NaN,
        double skewZMm = 0.0)
    {
        // Incoming leg along +X from (-L1, 0, 0) to (0, 0, 0), outgoing along +Y from (0, 0, 0) to (0, L2, skewZ).
        // For 90 deg, L = R * tan(45 deg) = R.
        var l1 = radiusMm;
        var l2 = double.IsNaN(l2OverrideMm) ? radiusMm : l2OverrideMm;

        // Bend plane is XY, normal is Z (0,0,1).
        // At conn 1 (d1 = +X, z1 = -X), in-plane perpendicular direction is ±Y.
        // At conn 2 (d2 = -Y, z2 = +Y), in-plane perpendicular direction is ±X.
        var (bx1, by1, w1, h1) = bendAlongBasisX
            ? (new Vector3Mm(0, 1, 0), new Vector3Mm(0, 0, 1), widthInPlaneMm, heightOutOfPlaneMm)
            : (new Vector3Mm(0, 0, 1), new Vector3Mm(0, 1, 0), heightOutOfPlaneMm, widthInPlaneMm);

        var (bx2, by2, w2, h2) = bendAlongBasisX
            ? (new Vector3Mm(1, 0, 0), new Vector3Mm(0, 0, 1), widthInPlaneMm, heightOutOfPlaneMm)
            : (new Vector3Mm(0, 0, 1), new Vector3Mm(1, 0, 0), heightOutOfPlaneMm, widthInPlaneMm);

        var domain = isPipe ? ConnectorDomainKind.Piping : ConnectorDomainKind.Hvac;
        var c1 = new ConnectorSnapshot(1, domain, ConnectorShapeKind.Rectangular, new Vector3Mm(-l1, 0, 0), bx1, by1, new Vector3Mm(-1, 0, 0), w1, h1, null, true);
        var c2 = new ConnectorSnapshot(2, domain, ConnectorShapeKind.Rectangular, new Vector3Mm(0, l2, skewZMm), bx2, by2, new Vector3Mm(0, 1, 0), w2, h2, null, true);

        return new ModelCheckElementSnapshot(
            ElementId: id,
            UniqueId: $"U-{id}",
            ModelKey: "HOST",
            ModelDisplayName: "Host",
            CategoryKey: isPipe ? "OST_PipeFitting" : "OST_DuctFitting",
            CategoryDisplayName: isPipe ? "Pipe Fittings" : "Duct Fittings",
            FamilyName: isSquare ? "Rectangular Elbow - Mitered" : "Rectangular Elbow - Radius",
            TypeName: "Standard",
            FamilyAndType: isSquare ? "Rectangular Elbow - Mitered: Standard" : "Rectangular Elbow - Radius: Standard",
            IsElbow: true,
            IsSquareElbow: isSquare,
            SystemClassification: isPipe ? "Hydronic Supply" : "Supply Air",
            SystemName: isPipe ? "CHWS-01" : "SA-01",
            BoundingBoxMm: new BoundingBoxMm(-l1, 0, 0, 0, l2, heightOutOfPlaneMm),
            Connectors: [c1, c2]);
    }

    private static ModelCheckElementSnapshot MakeRoundElbow(long id, double angleDeg, double radiusMm, double diameterMm, bool isPipe = false)
    {
        var rad = angleDeg * Math.PI / 180.0;
        var l = radiusMm * Math.Tan(rad * 0.5);
        // c1 faces -X (d1 = +X), intersection at origin; c2 faces (cos a, sin a, 0) (d2 = (-cos a, -sin a, 0))
        var z2 = new Vector3Mm(Math.Cos(rad), Math.Sin(rad), 0);
        var o2 = new Vector3Mm(l * z2.X, l * z2.Y, 0);
        var domain = isPipe ? ConnectorDomainKind.Piping : ConnectorDomainKind.Hvac;

        var c1 = new ConnectorSnapshot(1, domain, ConnectorShapeKind.Round, new Vector3Mm(-l, 0, 0), new Vector3Mm(0, 1, 0), new Vector3Mm(0, 0, 1), new Vector3Mm(-1, 0, 0), null, null, diameterMm / 2.0, true);
        var c2 = new ConnectorSnapshot(2, domain, ConnectorShapeKind.Round, o2, new Vector3Mm(-Math.Sin(rad), Math.Cos(rad), 0), new Vector3Mm(0, 0, 1), z2, null, null, diameterMm / 2.0, true);

        return new ModelCheckElementSnapshot(
            ElementId: id,
            UniqueId: $"U-{id}",
            ModelKey: "HOST",
            ModelDisplayName: "Host",
            CategoryKey: isPipe ? "OST_PipeFitting" : "OST_DuctFitting",
            CategoryDisplayName: isPipe ? "Pipe Fittings" : "Duct Fittings",
            FamilyName: "Round Elbow",
            TypeName: "Standard",
            FamilyAndType: "Round Elbow: Standard",
            IsElbow: true,
            Connectors: [c1, c2]);
    }

    // --- Rule 1: FAMILY ---

    [Fact]
    public void Rule1_Family_EmptyAllowList_IsNotCheckedNeverPass_AndStillFlagsGenericAndInPlace()
    {
        var duct = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "Rectangular Duct", "Default", "Rectangular Duct: Default");
        var generic = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_GenericModel", "Generic Models", "Custom Plenum", "Type 1", "Custom Plenum: Type 1", IsGenericModel: true);
        var inPlace = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_MechanicalEquipment", "Mechanical Equipment", "InPlace AHU", "InPlace 1", "InPlace AHU: InPlace 1", IsInPlaceFamily: true);

        var report = RunSingleRule(ModelCheckRuleId.FAMILY, [duct, generic, inPlace]);

        var ruleCov = report.Coverage.RuleCoverages.Single(r => r.RuleId == ModelCheckRuleId.FAMILY);
        Assert.Equal(RuleCoverageStatus.NotChecked, ruleCov.Status);
        Assert.False(report.Coverage.IsFullCoverage);
        Assert.DoesNotContain("No issues", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(report.Findings, f => f.IssueCode == "FAMILY_GENERIC_MODEL" && f.ElementId == 2);
        Assert.Contains(report.Findings, f => f.IssueCode == "FAMILY_IN_PLACE" && f.ElementId == 3);
    }

    [Fact]
    public void Rule1_Family_ConfiguredAllowList_PassFailAndMissingData()
    {
        var cfg = ModelCheckConfig.CreateDefault();
        cfg.AllowedFamilyTypes = ["Rectangular Duct: Standard", "Approved AHU"];

        var okExact = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "Rectangular Duct", "Standard", "Rectangular Duct: Standard");
        var okFamily = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_MechanicalEquipment", "Mechanical Equipment", "Approved AHU", "Model 500", "Approved AHU: Model 500");
        var fail = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_DuctCurves", "Ducts", "Unknown Duct", "Custom", "Unknown Duct: Custom");
        var missing = new ModelCheckElementSnapshot(4, "U4", "HOST", "Host", "OST_DuctCurves", "Ducts", "", "", "");

        var report = RunSingleRule(ModelCheckRuleId.FAMILY, [okExact, okFamily, fail, missing], cfg);

        Assert.True(report.Coverage.IsFullCoverage);
        Assert.Equal(2, report.Findings.Count);
        Assert.Contains(report.Findings, f => f.ElementId == 3 && f.Severity == ModelCheckSeverity.Error && f.IssueCode == "FAMILY_NOT_ALLOWED");
        Assert.Contains(report.Findings, f => f.ElementId == 4 && f.Severity == ModelCheckSeverity.Uncertain && f.IssueCode == "FAMILY_UNKNOWN");
    }

    // --- Rule 2: ELBOW ---

    [Theory]
    [InlineData(1.49, true)]
    [InlineData(1.50, false)]
    [InlineData(1.51, false)]
    public void Rule2_Elbow_RatioBoundary_149Fails_150And151Pass(double ratio, bool expectError)
    {
        // Duct width in bend plane = 400 mm, height out of bend plane = 200 mm
        var elbow = Make90DegRectElbow(10, radiusMm: 400.0 * ratio, widthInPlaneMm: 400.0, heightOutOfPlaneMm: 200.0);

        var report = RunSingleRule(ModelCheckRuleId.ELBOW, [elbow]);

        Assert.True(report.Coverage.IsFullCoverage);
        if (expectError)
        {
            var f = Assert.Single(report.Findings);
            Assert.Equal(ModelCheckSeverity.Error, f.Severity);
            Assert.Equal("ELBOW_LOW_RADIUS_RATIO", f.IssueCode);
        }
        else
        {
            Assert.Empty(report.Findings);
        }
    }

    [Fact]
    public void Rule2_Elbow_UsesWidthInBendPlaneNotOutOfPlaneHeight_And45DegRoundMath()
    {
        // 400x200 duct bending in the 200 mm height plane (BasisY in bend plane): R=300 => R/200 = 1.50 (PASS)
        var easyBend = Make90DegRectElbow(1, radiusMm: 300.0, widthInPlaneMm: 200.0, heightOutOfPlaneMm: 400.0, bendAlongBasisX: false);
        // 45 deg round elbow, D=300, R=420 => R/D = 1.40 (FAIL)
        var round45Fail = MakeRoundElbow(2, angleDeg: 45.0, radiusMm: 420.0, diameterMm: 300.0);
        // 45 deg round elbow, D=300, R=450 => R/D = 1.50 (PASS)
        var round45Pass = MakeRoundElbow(3, angleDeg: 45.0, radiusMm: 450.0, diameterMm: 300.0);

        var report = RunSingleRule(ModelCheckRuleId.ELBOW, [easyBend, round45Fail, round45Pass]);

        var f = Assert.Single(report.Findings);
        Assert.Equal(2, f.ElementId);
        Assert.Equal(ModelCheckSeverity.Error, f.Severity);
    }

    [Fact]
    public void Rule2_Elbow_SquareUnequalLSkewMissing_AreUncertain_AndPipeElbowsOffByDefault()
    {
        var square = Make90DegRectElbow(1, 200, 400, 200, isSquare: true);
        var unequalL = Make90DegRectElbow(2, 600, 400, 200, l2OverrideMm: 700);
        var skew = Make90DegRectElbow(3, 600, 400, 200, skewZMm: 25);
        var missingConns = new ModelCheckElementSnapshot(4, "U4", "HOST", "Host", "OST_DuctFitting", "Duct Fittings", "Elbow", "T1", "Elbow: T1", IsElbow: true, Connectors: Array.Empty<ConnectorSnapshot>());
        var pipeElbowLow = MakeRoundElbow(5, 90.0, radiusMm: 100.0, diameterMm: 100.0, isPipe: true);

        // Default config: pipe elbows OFF
        var reportDefault = RunSingleRule(ModelCheckRuleId.ELBOW, [square, unequalL, skew, missingConns, pipeElbowLow]);

        Assert.Equal(4, reportDefault.Findings.Count);
        Assert.All(reportDefault.Findings, f => Assert.Equal(ModelCheckSeverity.Uncertain, f.Severity));
        Assert.Contains(reportDefault.Findings, f => f.ElementId == 1 && f.Message.Contains("check turning vanes", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(reportDefault.Findings, f => f.ElementId == 5);

        // With pipe elbows ON: pipe elbow ratio 1.0 < 1.5 fails
        var cfgPipeOn = ModelCheckConfig.CreateDefault();
        cfgPipeOn.CheckPipeElbows = true;
        var reportPipeOn = RunSingleRule(ModelCheckRuleId.ELBOW, [pipeElbowLow], cfgPipeOn);
        var pf = Assert.Single(reportPipeOn.Findings);
        Assert.Equal(5, pf.ElementId);
        Assert.Equal(ModelCheckSeverity.Error, pf.Severity);
    }

    // --- Rule 3: SIZE ---

    [Fact]
    public void Rule3_Size_MismatchAspectRatioBoundaryAndZeroSize()
    {
        var okDuct = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "Rect", "T", "Rect: T", Shape: ConnectorShapeKind.Rectangular, WidthMm: 800, HeightMm: 200); // 4.0:1 pass
        var warnAspect = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_DuctCurves", "Ducts", "Rect", "T", "Rect: T", Shape: ConnectorShapeKind.Rectangular, WidthMm: 820, HeightMm: 200); // 4.1:1 warning
        var zeroDuct = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_DuctCurves", "Ducts", "Round", "T", "Round: T", Shape: ConnectorShapeKind.Round, DiameterMm: 0);

        var connMismatch = new ConnectorSnapshot(1, ConnectorDomainKind.Hvac, ConnectorShapeKind.Rectangular, new Vector3Mm(0, 0, 0), new Vector3Mm(1, 0, 0), new Vector3Mm(0, 1, 0), new Vector3Mm(0, 0, 1), 400, 300, null, IsConnected: true, ConnectedElementId: 1, ConnectedCategoryKey: "OST_DuctCurves", ConnectedShape: ConnectorShapeKind.Rectangular, ConnectedWidthMm: 400, ConnectedHeightMm: 250);
        var fittingMismatch = new ModelCheckElementSnapshot(4, "U4", "HOST", "Host", "OST_DuctFitting", "Duct Fittings", "Fit", "T", "Fit: T", Connectors: [connMismatch]);

        var connZero = new ConnectorSnapshot(1, ConnectorDomainKind.Piping, ConnectorShapeKind.Round, new Vector3Mm(0, 0, 0), new Vector3Mm(1, 0, 0), new Vector3Mm(0, 1, 0), new Vector3Mm(0, 0, 1), null, null, 0, IsConnected: false);
        var fittingZero = new ModelCheckElementSnapshot(5, "U5", "HOST", "Host", "OST_PipeFitting", "Pipe Fittings", "PFit", "T", "PFit: T", Connectors: [connZero]);

        var report = RunSingleRule(ModelCheckRuleId.SIZE, [okDuct, warnAspect, zeroDuct, fittingMismatch, fittingZero]);

        Assert.Equal(4, report.Findings.Count);
        Assert.DoesNotContain(report.Findings, f => f.ElementId == 1);
        Assert.Contains(report.Findings, f => f.ElementId == 2 && f.Severity == ModelCheckSeverity.Warning && f.IssueCode == "SIZE_ASPECT_RATIO");
        Assert.Contains(report.Findings, f => f.ElementId == 3 && f.Severity == ModelCheckSeverity.Error && f.IssueCode == "SIZE_ZERO_OR_MISSING");
        Assert.Contains(report.Findings, f => f.ElementId == 4 && f.Severity == ModelCheckSeverity.Error && f.IssueCode == "SIZE_MISMATCH");
        Assert.Contains(report.Findings, f => f.ElementId == 5 && f.Severity == ModelCheckSeverity.Error && f.IssueCode == "SIZE_ZERO_OR_MISSING");
    }

    // --- Rule 4: CONNECTION ---

    [Fact]
    public void Rule4_Connection_SeparatesLikelyDisconnectedWithin50Mm_IgnoresElectrical()
    {
        var cOpenA = new ConnectorSnapshot(1, ConnectorDomainKind.Hvac, ConnectorShapeKind.Round, new Vector3Mm(0, 0, 0), default, default, default, null, null, 100, IsConnected: false);
        var cOpenB = new ConnectorSnapshot(1, ConnectorDomainKind.Hvac, ConnectorShapeKind.Round, new Vector3Mm(50.0, 0, 0), default, default, default, null, null, 100, IsConnected: false); // boundary 50 mm -> likely disconnected
        var cOpenFar = new ConnectorSnapshot(1, ConnectorDomainKind.Hvac, ConnectorShapeKind.Round, new Vector3Mm(100.1, 0, 0), default, default, default, null, null, 100, IsConnected: false); // 50.1 mm from B -> standalone open
        var cElecOpen = new ConnectorSnapshot(2, ConnectorDomainKind.Electrical, ConnectorShapeKind.Unknown, new Vector3Mm(0, 0, 0), default, default, default, null, null, null, IsConnected: false);
        var cConnected = new ConnectorSnapshot(1, ConnectorDomainKind.Piping, ConnectorShapeKind.Round, new Vector3Mm(500, 0, 0), default, default, default, null, null, 25, IsConnected: true);

        var e1 = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", Connectors: [cOpenA, cElecOpen]);
        var e2 = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", Connectors: [cOpenB]);
        var e3 = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", Connectors: [cOpenFar]);
        var e4 = new ModelCheckElementSnapshot(4, "U4", "HOST", "Host", "OST_PipeCurves", "Pipes", "P", "T", "P: T", Connectors: [cConnected]);

        var report = RunSingleRule(ModelCheckRuleId.CONNECTION, [e1, e2, e3, e4]);

        Assert.Equal(2, report.Findings.Count);
        Assert.Contains(report.Findings, f => f.IssueCode == "CONN_LIKELY_DISCONNECTED" && f.ElementId == 1 && f.SecondaryElementId == 2);
        Assert.Contains(report.Findings, f => f.IssueCode == "CONN_OPEN" && f.ElementId == 3);
        Assert.DoesNotContain(report.Findings, f => f.ElementId == 4);
    }

    // --- Rule 5: SYSTEM ---

    [Fact]
    public void Rule5_System_UndefinedMissingNameAndConflict_EquipmentExemptFromMultiSystemConflict()
    {
        var ok = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", SystemClassification: "Supply Air", SystemName: "SA-01");
        var undefNoName = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", SystemClassification: "Undefined", SystemName: "");
        var conflictConn = new ConnectorSnapshot(1, ConnectorDomainKind.Hvac, ConnectorShapeKind.Round, default, default, default, default, null, null, 100, IsConnected: true, SystemClassification: "Supply Air", ConnectedCategoryKey: "OST_DuctCurves", ConnectedSystemClassification: "Return Air");
        var conflictFitting = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_DuctFitting", "Duct Fittings", "F", "T", "F: T", SystemClassification: "Supply Air", SystemName: "SA-01", Connectors: [conflictConn]);

        var ahuC1 = new ConnectorSnapshot(1, ConnectorDomainKind.Hvac, ConnectorShapeKind.Rectangular, default, default, default, default, 500, 400, null, true, SystemClassification: "Supply Air");
        var ahuC2 = new ConnectorSnapshot(2, ConnectorDomainKind.Hvac, ConnectorShapeKind.Rectangular, default, default, default, default, 500, 400, null, true, SystemClassification: "Return Air");
        var ahu = new ModelCheckElementSnapshot(4, "U4", "HOST", "Host", "OST_MechanicalEquipment", "Mechanical Equipment", "AHU", "01", "AHU: 01", Connectors: [ahuC1, ahuC2]);

        var report = RunSingleRule(ModelCheckRuleId.SYSTEM, [ok, undefNoName, conflictFitting, ahu]);

        Assert.Equal(3, report.Findings.Count);
        Assert.Contains(report.Findings, f => f.ElementId == 2 && f.IssueCode == "SYS_UNDEFINED");
        Assert.Contains(report.Findings, f => f.ElementId == 2 && f.IssueCode == "SYS_MISSING_NAME");
        Assert.Contains(report.Findings, f => f.ElementId == 3 && f.IssueCode == "SYS_CONFLICT");
        Assert.DoesNotContain(report.Findings, f => f.ElementId == 4);
    }

    // --- Rule 6: FLOW ---

    [Fact]
    public void Rule6_Flow_PassZeroMissingAndNoDuct()
    {
        var ductConn = new ConnectorSnapshot(1, ConnectorDomainKind.Hvac, ConnectorShapeKind.Round, default, default, default, default, null, null, 100, IsConnected: true, ConnectedCategoryKey: "OST_DuctCurves");
        var openConn = new ConnectorSnapshot(1, ConnectorDomainKind.Hvac, ConnectorShapeKind.Round, default, default, default, default, null, null, 100, IsConnected: false);

        var pass = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctTerminal", "Air Terminals", "SAD", "300", "SAD: 300", FlowLps: 120.5, Connectors: [ductConn]);
        var zero = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_DuctTerminal", "Air Terminals", "SAD", "300", "SAD: 300", FlowLps: 0.0, Connectors: [ductConn]);
        var missingAndNoDuct = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_DuctTerminal", "Air Terminals", "SAD", "300", "SAD: 300", FlowLps: null, Connectors: [openConn]);

        var report = RunSingleRule(ModelCheckRuleId.FLOW, [pass, zero, missingAndNoDuct]);

        Assert.Equal(3, report.Findings.Count);
        Assert.DoesNotContain(report.Findings, f => f.ElementId == 1);
        Assert.Contains(report.Findings, f => f.ElementId == 2 && f.IssueCode == "FLOW_ZERO");
        Assert.Contains(report.Findings, f => f.ElementId == 3 && f.IssueCode == "FLOW_MISSING");
        Assert.Contains(report.Findings, f => f.ElementId == 3 && f.IssueCode == "FLOW_NO_DUCT");
    }
}
