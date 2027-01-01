using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.ModelCheck;
using AcmvDoc.Core.Models;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class ModelCheckWorkflowAndCsvTests
{
    [Fact]
    public void EmptyScope_IsNotAPass_AndNeverSaysNoIssues()
    {
        var input = new ModelCheckInput(
            Elements: Array.Empty<ModelCheckElementSnapshot>(),
            HostGrids: Array.Empty<GridLineSnapshot>(),
            SelectedPlanViews: Array.Empty<PlanViewTagSnapshot>(),
            PreExistingNotChecked: Array.Empty<ModelCheckNotCheckedItem>());

        var options = new ModelCheckRunOptions(
            EnabledRules: new HashSet<ModelCheckRuleId> { ModelCheckRuleId.SYSTEM },
            Scope: ModelCheckScopeKind.WholeModel,
            ScopeDescription: "Empty test",
            Config: ModelCheckConfig.CreateDefault());

        var report = ModelCheckEvaluator.Evaluate(input, options);

        Assert.False(report.Coverage.IsFullCoverage);
        Assert.Contains(report.NotCheckedItems, nc => nc.Reason == ModelCheckNotCheckedReason.EmptyScope);
        Assert.DoesNotContain("No issues", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("EMPTY SCOPE", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnloadedLinkOrClosedWorkset_NeverSaysNoIssuesEvenWithZeroFindings()
    {
        var okDuct = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            SystemClassification: "Supply Air", SystemName: "SA-01");

        var preNotChecked = new List<ModelCheckNotCheckedItem>
        {
            new(ModelCheckNotCheckedReason.LinkUnloaded, null, "Arch.rvt", 99, "LNK-99", "Revit Link", "Link unloaded"),
            new(ModelCheckNotCheckedReason.WorksetClosed, null, "Host", 5, "WS-5", "Workset", "Workset closed")
        };

        var input = new ModelCheckInput([okDuct], Array.Empty<GridLineSnapshot>(), Array.Empty<PlanViewTagSnapshot>(), preNotChecked,
            SkippedDemolishedCount: 3, SkippedNonPrimaryDesignOptionCount: 2);

        var options = new ModelCheckRunOptions(
            EnabledRules: new HashSet<ModelCheckRuleId> { ModelCheckRuleId.SYSTEM },
            Scope: ModelCheckScopeKind.WholeModel,
            ScopeDescription: "Host + Arch",
            Config: ModelCheckConfig.CreateDefault());

        var report = ModelCheckEvaluator.Evaluate(input, options);

        Assert.Empty(report.Findings);
        Assert.False(report.Coverage.IsFullCoverage);
        Assert.Equal(1, report.Coverage.UnloadedLinkCount);
        Assert.Equal(1, report.Coverage.ClosedWorksetCount);
        Assert.Equal(3, report.Coverage.SkippedDemolishedCount);
        Assert.Equal(2, report.Coverage.SkippedNonPrimaryDesignOptionCount);
        Assert.DoesNotContain("No issues", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FullCoverageWithZeroFindings_ShowsNoIssuesFound()
    {
        var okDuct = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            SystemClassification: "Supply Air", SystemName: "SA-01");

        var input = new ModelCheckInput([okDuct], Array.Empty<GridLineSnapshot>(), Array.Empty<PlanViewTagSnapshot>(), Array.Empty<ModelCheckNotCheckedItem>());
        var options = new ModelCheckRunOptions(
            EnabledRules: new HashSet<ModelCheckRuleId> { ModelCheckRuleId.SYSTEM },
            Scope: ModelCheckScopeKind.WholeModel,
            ScopeDescription: "Host",
            Config: ModelCheckConfig.CreateDefault());

        var report = ModelCheckEvaluator.Evaluate(input, options);

        Assert.True(report.Coverage.IsFullCoverage);
        Assert.Contains("No issues found", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Cancellation_MarksRemainingRulesNotChecked()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var duct = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T");
        var input = new ModelCheckInput([duct], Array.Empty<GridLineSnapshot>(), Array.Empty<PlanViewTagSnapshot>(), Array.Empty<ModelCheckNotCheckedItem>());
        var options = new ModelCheckRunOptions(
            EnabledRules: new HashSet<ModelCheckRuleId> { ModelCheckRuleId.SYSTEM, ModelCheckRuleId.SIZE },
            Scope: ModelCheckScopeKind.WholeModel,
            ScopeDescription: "Host",
            Config: ModelCheckConfig.CreateDefault());

        var report = ModelCheckEvaluator.Evaluate(input, options, cancellationToken: cts.Token);

        Assert.True(report.Coverage.WasCancelled);
        Assert.False(report.Coverage.IsFullCoverage);
        Assert.Contains(report.NotCheckedItems, nc => nc.Reason == ModelCheckNotCheckedReason.CancelledByUser);
    }

    [Fact]
    public void Grouping_GroupsBySameRuleAndSameType()
    {
        var d1 = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "Rect Duct", "Std", "Rect Duct: Std", SystemClassification: "Undefined", SystemName: "SA-01");
        var d2 = new ModelCheckElementSnapshot(2, "U2", "HOST", "Host", "OST_DuctCurves", "Ducts", "Rect Duct", "Std", "Rect Duct: Std", SystemClassification: "Undefined", SystemName: "SA-01");
        var d3 = new ModelCheckElementSnapshot(3, "U3", "HOST", "Host", "OST_DuctCurves", "Ducts", "Round Duct", "Spiral", "Round Duct: Spiral", SystemClassification: "Undefined", SystemName: "SA-01");

        var input = new ModelCheckInput([d1, d2, d3], Array.Empty<GridLineSnapshot>(), Array.Empty<PlanViewTagSnapshot>(), Array.Empty<ModelCheckNotCheckedItem>());
        var options = new ModelCheckRunOptions(
            EnabledRules: new HashSet<ModelCheckRuleId> { ModelCheckRuleId.SYSTEM },
            Scope: ModelCheckScopeKind.WholeModel,
            ScopeDescription: "Host",
            Config: ModelCheckConfig.CreateDefault());

        var report = ModelCheckEvaluator.Evaluate(input, options);

        Assert.Equal(2, report.Groups.Count);
        var stdGroup = report.Groups.Single(g => g.FamilyAndType == "Rect Duct: Std");
        Assert.Equal(2, stdGroup.Count);
        Assert.Equal(ModelCheckRuleId.SYSTEM, stdGroup.RuleId);
    }

    [Fact]
    public void StatusWorkflow_RequiresReasonForAccepted_AndResetsToNewWhenMeasuredValueChanges()
    {
        var (okEmpty, errEmpty) = ModelCheckStatusManager.ValidateStatusUpdate(ModelCheckReviewStatus.Accepted, "", "tester");
        Assert.False(okEmpty);
        Assert.NotNull(errEmpty);

        var duct1 = new ModelCheckElementSnapshot(1, "U1", "HOST", "Host", "OST_DuctCurves", "Ducts", "D", "T", "D: T",
            Shape: ConnectorShapeKind.Rectangular, WidthMm: 1000, HeightMm: 200); // 5.0:1

        var options = new ModelCheckRunOptions(
            EnabledRules: new HashSet<ModelCheckRuleId> { ModelCheckRuleId.SIZE },
            Scope: ModelCheckScopeKind.WholeModel,
            ScopeDescription: "Host",
            Config: ModelCheckConfig.CreateDefault());

        var r1 = ModelCheckEvaluator.Evaluate(new ModelCheckInput([duct1], Array.Empty<GridLineSnapshot>(), Array.Empty<PlanViewTagSnapshot>(), Array.Empty<ModelCheckNotCheckedItem>()), options);
        var f1 = Assert.Single(r1.Findings);

        var store = new ModelCheckStatusStore();
        var batch = new[] { f1, f1 with { FindingKey = "second" } };
        var calls = 0;
        void SaveBatch(Action<ModelCheckStatusStore> save) =>
            ModelCheckStatusManager.SaveStatuses(store, batch, ModelCheckReviewStatus.Accepted,
                "Reviewer", "Checked", DateTimeOffset.UtcNow, save);

        Assert.Throws<IOException>(() => SaveBatch(_ => throw new IOException()));
        Assert.Empty(store.Entries);
        SaveBatch(copy =>
        {
            calls++;
            Assert.Empty(store.Entries);
            Assert.Equal(2, copy.Entries.Count);
        });
        Assert.Equal(1, calls);
        Assert.Equal(2, store.Entries.Count);
        store.Entries.Clear();

        ModelCheckStatusManager.UpsertStatus(store, f1, ModelCheckReviewStatus.Accepted, "engineer1", "Ceiling void constraint", DateTimeOffset.UtcNow);

        // Round-trip serialize/deserialize
        var reloaded = ModelCheckStatusManager.Deserialize(ModelCheckStatusManager.Serialize(store));

        // Same measured value -> keeps Accepted
        var r2 = ModelCheckEvaluator.Evaluate(new ModelCheckInput([duct1], Array.Empty<GridLineSnapshot>(), Array.Empty<PlanViewTagSnapshot>(), Array.Empty<ModelCheckNotCheckedItem>()), options, reloaded);
        var f2 = Assert.Single(r2.Findings);
        Assert.Equal(ModelCheckReviewStatus.Accepted, f2.Status);
        Assert.False(f2.StatusResetDueToChange);
        Assert.Equal("Ceiling void constraint", f2.StatusReason);

        // Changed measured value (1200x200 -> 6.0:1) -> resets to New!
        var ductChanged = duct1 with { WidthMm = 1200 };
        var r3 = ModelCheckEvaluator.Evaluate(new ModelCheckInput([ductChanged], Array.Empty<GridLineSnapshot>(), Array.Empty<PlanViewTagSnapshot>(), Array.Empty<ModelCheckNotCheckedItem>()), options, reloaded);
        var f3 = Assert.Single(r3.Findings);
        Assert.Equal(ModelCheckReviewStatus.New, f3.Status);
        Assert.True(f3.StatusResetDueToChange);
    }

    [Fact]
    public void OldConfigWithoutModelCheckSection_LoadsCleanlyWithDefaults()
    {
        var defaults = AcmvDocConfigDefaults.CreateDefault();
        var json = AcmvDocConfigLoader.Serialize(defaults);
        // Strip the "ModelCheck" property to simulate a v0.1.0/v0.2.0/v0.3.0 config file
        var idx = json.IndexOf("\"ModelCheck\"", StringComparison.Ordinal);
        Assert.True(idx > 0);
        var commaBefore = json.LastIndexOf(',', idx);
        var oldJson = json[..commaBefore] + "\n}";

        var loaded = AcmvDocConfigLoader.LoadFromJson(oldJson);

        Assert.True(loaded.IsValid, string.Join("; ", loaded.Errors));
        Assert.NotNull(loaded.Config);
        Assert.NotNull(loaded.Config!.ModelCheck);
        Assert.Equal(1.5, loaded.Config.ModelCheck.MinElbowRadiusRatio);
        Assert.False(loaded.Config.ModelCheck.CheckPipeElbows);
        Assert.Equal(4.0, loaded.Config.ModelCheck.MaxAspectRatio);
        Assert.Equal(50.0, loaded.Config.ModelCheck.DisconnectedGapMm);
        Assert.Equal(6000.0, loaded.Config.ModelCheck.MaxLevelOffsetMm);
        Assert.Equal("ACMV_ModelCheck", loaded.Config.ModelCheck.CheckViewName);
        Assert.Empty(loaded.Config.ModelCheck.AllowedFamilyTypes);
        Assert.Empty(loaded.Config.ModelCheck.AllowedMaterials);
    }

    [Fact]
    public void ConfigValidation_RejectsInvalidModelCheckSettings()
    {
        var cfg = AcmvDocConfigDefaults.CreateDefault();
        cfg.ModelCheck.MinElbowRadiusRatio = 0;
        cfg.ModelCheck.MaxAspectRatio = 0.5;
        cfg.ModelCheck.DisconnectedGapMm = -10;
        cfg.ModelCheck.MaxLevelOffsetMm = -1;
        cfg.ModelCheck.MinDuctInsulationThicknessMm = -5;
        cfg.ModelCheck.CheckViewName = "";

        var errors = AcmvDocConfigLoader.Validate(cfg);

        Assert.Contains(errors, e => e.Contains("MinElbowRadiusRatio"));
        Assert.Contains(errors, e => e.Contains("MaxAspectRatio"));
        Assert.Contains(errors, e => e.Contains("DisconnectedGapMm"));
        Assert.Contains(errors, e => e.Contains("MaxLevelOffsetMm"));
        Assert.Contains(errors, e => e.Contains("MinDuctInsulationThicknessMm"));
        Assert.Contains(errors, e => e.Contains("CheckViewName"));
    }

    [Fact]
    public void CsvExport_ProtectsAgainstFormulaInjection_AndPlacesCoverageFirst()
    {
        var malicious = new ModelCheckElementSnapshot(
            ElementId: 10,
            UniqueId: "U10",
            ModelKey: "HOST",
            ModelDisplayName: "Host",
            CategoryKey: "OST_DuctCurves",
            CategoryDisplayName: "Ducts",
            FamilyName: "=CMD|' /C calc'!A0",
            TypeName: "+SUM(1,2)",
            FamilyAndType: "=CMD|' /C calc'!A0: +SUM(1,2)",
            SystemClassification: "Undefined",
            SystemName: "@HYPERLINK(\"http://example.com\")",
            LevelName: "-2+3");

        var input = new ModelCheckInput([malicious], Array.Empty<GridLineSnapshot>(), Array.Empty<PlanViewTagSnapshot>(), Array.Empty<ModelCheckNotCheckedItem>(),
            SkippedDemolishedCount: 1, SkippedNonPrimaryDesignOptionCount: 2);
        var options = new ModelCheckRunOptions(
            EnabledRules: new HashSet<ModelCheckRuleId> { ModelCheckRuleId.SYSTEM },
            Scope: ModelCheckScopeKind.WholeModel,
            ScopeDescription: "Host",
            Config: ModelCheckConfig.CreateDefault());

        var report = ModelCheckEvaluator.Evaluate(input, options);
        var csv = ModelCheckCsvWriter.BuildCsv(report);

        // Coverage summary and per-rule table appear before findings table
        var idxSummary = csv.IndexOf("Section,Metric,Value", StringComparison.Ordinal);
        var idxRules = csv.IndexOf("RuleId,RuleName,Enabled,CoverageStatus", StringComparison.Ordinal);
        var idxFindings = csv.IndexOf("GroupId,RuleId,Severity,Status", StringComparison.Ordinal);
        Assert.True(idxSummary >= 0 && idxRules > idxSummary && idxFindings > idxRules);

        // Formula prefixes are neutralized with leading apostrophe
        Assert.Contains("'=CMD|' /C calc'!A0", csv);
        Assert.Contains("'-2+3", csv);
        Assert.Contains("Skipped: 1 demolished, 2 non-primary design option", csv);
    }
}
