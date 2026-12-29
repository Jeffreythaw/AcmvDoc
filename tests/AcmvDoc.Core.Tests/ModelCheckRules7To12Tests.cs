using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.ModelCheck;
using AcmvDoc.Core.Models;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class ModelCheckRules7To12Tests
{
    private static ModelCheckReport RunSingleRule(
        ModelCheckRuleId rule,
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig? config = null,
        IReadOnlyList<PlanViewTagSnapshot>? planViews = null)
    {
        var input = new ModelCheckInput(
            Elements: elements,
            HostGrids: Array.Empty<GridLineSnapshot>(),
            SelectedPlanViews: planViews ?? Array.Empty<PlanViewTagSnapshot>(),
            PreExistingNotChecked: Array.Empty<ModelCheckNotCheckedItem>());

        var options = new ModelCheckRunOptions(
            EnabledRules: new HashSet<ModelCheckRuleId> { rule },
            Scope: ModelCheckScopeKind.WholeModel,
            ScopeDescription: "Test",
            Config: config ?? ModelCheckConfig.CreateDefault());

        return ModelCheckEvaluator.Evaluate(input, options);
    }

    // --- Rule 7: PARAMETER ---

    [Fact]
    public void Rule7_Parameter_SeparatesDoesNotExistFromEmpty_InstanceAndType()
    {
        var ok = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_MechanicalEquipment", "Mechanical Equipment", "AHU", "01", "AHU: 01",
            RequiredParameters:
            [
                new ParameterCheckSnapshot("Mark", ParameterPresenceKind.Populated, "Instance", "AHU-01"),
                new ParameterCheckSnapshot("Type Mark", ParameterPresenceKind.Populated, "Type", "AHU")
            ]);

        var bad = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_MechanicalEquipment", "Mechanical Equipment", "AHU", "02", "AHU: 02",
            RequiredParameters:
            [
                new ParameterCheckSnapshot("Mark", ParameterPresenceKind.Empty, "Instance", ""),
                new ParameterCheckSnapshot("Type Mark", ParameterPresenceKind.DoesNotExist, "None", "")
            ]);

        var report = RunSingleRule(ModelCheckRuleId.PARAMETER, [ok, bad]);

        Assert.True(report.Coverage.IsFullCoverage);
        Assert.Equal(2, report.Findings.Count);
        Assert.Contains(report.Findings, f => f.ElementId == 2 && f.IssueCode == "PARAM_EMPTY" && f.Severity == ModelCheckSeverity.Warning);
        Assert.Contains(report.Findings, f => f.ElementId == 2 && f.IssueCode == "PARAM_DOES_NOT_EXIST" && f.Severity == ModelCheckSeverity.Error);
    }

    [Fact]
    public void Rule7_Parameter_MissingExtractedData_MarkedNotChecked()
    {
        var incomplete = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctAccessory", "Duct Accessories", "VCD", "T1", "VCD: T1",
            RequiredParameters: Array.Empty<ParameterCheckSnapshot>());

        var report = RunSingleRule(ModelCheckRuleId.PARAMETER, [incomplete]);

        Assert.False(report.Coverage.IsFullCoverage);
        var cov = report.Coverage.RuleCoverages.Single(r => r.RuleId == ModelCheckRuleId.PARAMETER);
        Assert.Equal(RuleCoverageStatus.NotChecked, cov.Status);
    }

    // --- Rule 8: INSULATION ---

    [Fact]
    public void Rule8_Insulation_ChecksConfiguredClassificationsOnly_AndOptionalMinThickness()
    {
        var saInsulated = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", SystemClassification: "Supply Air", HasInsulation: true, InsulationThicknessMm: 20.0);
        var saMissing = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", SystemClassification: "Supply Air", HasInsulation: false, InsulationThicknessMm: 0.0);
        var eaUninsulated = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", SystemClassification: "Exhaust Air", HasInsulation: false, InsulationThicknessMm: 0.0);
        var chwsMissing = new ModelCheckElementSnapshot(4, "U4", "HOST", "Host", "OST_PipeCurves", "Pipes", "P", "T", "P: T", SystemClassification: "Hydronic Supply", HasInsulation: false, InsulationThicknessMm: 0.0);
        var undefSys = new ModelCheckElementSnapshot(5, "U5", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", SystemClassification: "Undefined", HasInsulation: false, InsulationThicknessMm: 0.0);

        // Default: no min thickness -> saInsulated (20 mm) passes, eaUninsulated passes
        var reportDefault = RunSingleRule(ModelCheckRuleId.INSULATION, [saInsulated, saMissing, eaUninsulated, chwsMissing, undefSys]);
        Assert.Equal(3, reportDefault.Findings.Count);
        Assert.DoesNotContain(reportDefault.Findings, f => f.ElementId == 1);
        Assert.DoesNotContain(reportDefault.Findings, f => f.ElementId == 3);
        Assert.Contains(reportDefault.Findings, f => f.ElementId == 2 && f.IssueCode == "INSUL_MISSING");
        Assert.Contains(reportDefault.Findings, f => f.ElementId == 4 && f.IssueCode == "INSUL_MISSING");
        Assert.Contains(reportDefault.Findings, f => f.ElementId == 5 && f.Severity == ModelCheckSeverity.Uncertain);

        // With user-supplied min thickness 25.0 mm -> 20.0 mm warns, 25.0 mm passes
        var cfgMin = ModelCheckConfig.CreateDefault();
        cfgMin.MinDuctInsulationThicknessMm = 25.0;
        var saOk25 = saInsulated with { ElementId = 6, UniqueId = "U6", InsulationThicknessMm = 25.0 };
        var reportMin = RunSingleRule(ModelCheckRuleId.INSULATION, [saInsulated, saOk25], cfgMin);
        var thin = Assert.Single(reportMin.Findings);
        Assert.Equal(1, thin.ElementId);
        Assert.Equal("INSUL_BELOW_MIN", thin.IssueCode);
        Assert.Equal(ModelCheckSeverity.Warning, thin.Severity);
    }

    // --- Rule 9: LEVEL ---

    [Fact]
    public void Rule9_Level_MissingBoundary6000MmVerticalRiserAndMissingBox()
    {
        var okAt6000 = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            HasLevel: true, LevelName: "L01", LevelProjectElevationMm: 0.0,
            BoundingBoxMm: new BoundingBoxMm(0, 0, 6000.0, 1000, 300, 6300.0));
        var failAt6001 = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            HasLevel: true, LevelName: "L01", LevelProjectElevationMm: 0.0,
            BoundingBoxMm: new BoundingBoxMm(0, 0, 6001.0, 1000, 300, 6301.0));
        var riserSpanningLevel = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            HasLevel: true, LevelName: "L01", LevelProjectElevationMm: 0.0,
            BoundingBoxMm: new BoundingBoxMm(0, 0, 0.0, 400, 400, 12000.0));
        var noLevel = new ModelCheckElementSnapshot(4, "U4", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            HasLevel: false, LevelName: "Unassigned", LevelProjectElevationMm: null,
            BoundingBoxMm: new BoundingBoxMm(0, 0, 3000.0, 1000, 300, 3300.0));
        var noBox = new ModelCheckElementSnapshot(5, "U5", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            HasLevel: true, LevelName: "L01", LevelProjectElevationMm: 0.0, BoundingBoxMm: null);

        var report = RunSingleRule(ModelCheckRuleId.LEVEL, [okAt6000, failAt6001, riserSpanningLevel, noLevel, noBox]);

        Assert.Equal(2, report.Findings.Count);
        Assert.Contains(report.Findings, f => f.ElementId == 2 && f.IssueCode == "LEVEL_OFFSET_EXCEEDED" && f.Severity == ModelCheckSeverity.Warning);
        Assert.Contains(report.Findings, f => f.ElementId == 4 && f.IssueCode == "LEVEL_MISSING" && f.Severity == ModelCheckSeverity.Error);
        Assert.False(report.Coverage.IsFullCoverage);
        Assert.Contains(report.NotCheckedItems, nc => nc.ElementId == 5 && nc.RuleId == ModelCheckRuleId.LEVEL);
    }

    // --- Rule 10: TAG ---

    [Fact]
    public void Rule10_Tag_NoPlanViewsChosen_IsNotCheckedNeverPass()
    {
        var duct = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T");
        var report = RunSingleRule(ModelCheckRuleId.TAG, [duct], planViews: Array.Empty<PlanViewTagSnapshot>());

        var cov = report.Coverage.RuleCoverages.Single(r => r.RuleId == ModelCheckRuleId.TAG);
        Assert.Equal(RuleCoverageStatus.NotChecked, cov.Status);
        Assert.False(report.Coverage.IsFullCoverage);
        Assert.DoesNotContain("No issues", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rule10_Tag_MultiReferenceTagCoversBothElements_UntaggedReported()
    {
        var d1 = new ModelCheckElementSnapshot(101, "U101", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T");
        var d2 = new ModelCheckElementSnapshot(102, "U102", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T");
        var d3 = new ModelCheckElementSnapshot(103, "U103", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T");

        // Multi-reference tag references both HOST#101 and HOST#102; HOST#103 is untagged
        var view = new PlanViewTagSnapshot(
            ViewId: 500,
            ViewName: "L01 ACMV Plan",
            VisibleElementIdKeys: ["HOST#101", "HOST#102", "HOST#103"],
            TaggedElementIdKeys: ["HOST#101", "HOST#102"]);

        var report = RunSingleRule(ModelCheckRuleId.TAG, [d1, d2, d3], planViews: [view]);

        Assert.True(report.Coverage.IsFullCoverage);
        var f = Assert.Single(report.Findings);
        Assert.Equal(103, f.ElementId);
        Assert.Equal("TAG_MISSING", f.IssueCode);
        Assert.Contains("L01 ACMV Plan", f.Message);
    }

    // --- Rule 11: DUPLICATE ---

    [Fact]
    public void Rule11_Duplicate_DetectsOverlapAndIgnoresDistinctOrDifferentCategory()
    {
        var d1 = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            SizeDisplay: "400x300", NominalSizeMm: 400, BoundingBoxMm: new BoundingBoxMm(0, 0, 3000, 2000, 400, 3300));
        var d2Dup = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            SizeDisplay: "400x300", NominalSizeMm: 400, BoundingBoxMm: new BoundingBoxMm(2, 1, 3000, 2002, 401, 3300));
        var d3Far = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            SizeDisplay: "400x300", NominalSizeMm: 400, BoundingBoxMm: new BoundingBoxMm(5000, 0, 3000, 7000, 400, 3300));

        var report = RunSingleRule(ModelCheckRuleId.DUPLICATE, [d1, d2Dup, d3Far]);

        Assert.True(report.Coverage.IsFullCoverage);
        var f = Assert.Single(report.Findings);
        Assert.Equal("DUPLICATE_ELEMENT", f.IssueCode);
        Assert.Equal(1, f.ElementId);
        Assert.Equal(2, f.SecondaryElementId);
    }

    // --- Rule 12: MATERIAL ---

    [Fact]
    public void Rule12_Material_EmptyAllowedList_IsNotChecked_StillFlagsMissingWhereParamExists()
    {
        var missing = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", HasMaterialParameter: true, MaterialName: "");
        var noParam = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_DuctTerminal", "Air Terminals", "SAD", "T", "SAD: T", HasMaterialParameter: false, MaterialName: "");
        var hasMat = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", HasMaterialParameter: true, MaterialName: "Galvanized Steel");

        var report = RunSingleRule(ModelCheckRuleId.MATERIAL, [missing, noParam, hasMat]);

        var cov = report.Coverage.RuleCoverages.Single(r => r.RuleId == ModelCheckRuleId.MATERIAL);
        Assert.Equal(RuleCoverageStatus.NotChecked, cov.Status);
        Assert.False(report.Coverage.IsFullCoverage);
        var f = Assert.Single(report.Findings);
        Assert.Equal(1, f.ElementId);
        Assert.Equal("MATERIAL_MISSING", f.IssueCode);
    }

    [Fact]
    public void Rule12_Material_ConfiguredAllowedList_PassAndFail()
    {
        var cfg = ModelCheckConfig.CreateDefault();
        cfg.AllowedMaterials = ["Galvanized Steel", "Stainless Steel 304"];

        var ok = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", HasMaterialParameter: true, MaterialName: "Galvanized Steel");
        var bad = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T", HasMaterialParameter: true, MaterialName: "PVC");

        var report = RunSingleRule(ModelCheckRuleId.MATERIAL, [ok, bad], cfg);

        Assert.True(report.Coverage.IsFullCoverage);
        var f = Assert.Single(report.Findings);
        Assert.Equal(2, f.ElementId);
        Assert.Equal("MATERIAL_NOT_ALLOWED", f.IssueCode);
        Assert.Equal(ModelCheckSeverity.Error, f.Severity);
    }
}
