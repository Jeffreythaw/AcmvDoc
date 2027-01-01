using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.Models;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed partial class ClashCheckTests
{
    private static readonly IReadOnlyList<GridLineSnapshot> SampleHostGrids =
    [
        new("A", 0, 0, 0, 10000),
        new("B", 6000, 0, 6000, 10000),
        new("1", 0, 0, 10000, 0),
        new("2", 0, 6000, 10000, 6000)
    ];

    private static readonly IReadOnlyList<LevelSnapshot> SampleHostLevels =
    [
        new("L01", 0),
        new("L02", 4000)
    ];

    private static ClashElementSnapshot MakeDuct(
        long id,
        string uniqueId,
        BoundingBoxMm box,
        string modelKey = ClashKeyGenerator.HostModelKey,
        string modelName = "Host",
        bool hasSolid = true,
        bool hasModeledInsulation = true,
        double modeledInsulationMm = 25.0,
        bool expectsInsulation = true,
        string size = "600x400",
        double? nominalSizeMm = 600,
        string level = "L01",
        string system = "Supply Air",
        IReadOnlyCollection<string>? connected = null) =>
        new(
            ElementId: id,
            UniqueId: uniqueId,
            ModelKey: modelKey,
            ModelDisplayName: modelName,
            CategoryKey: "OST_DuctCurves",
            CategoryDisplayName: "Ducts",
            FamilyAndType: "Rectangular Duct: Standard",
            SystemName: system,
            LevelName: level,
            SizeDisplay: size,
            NominalSizeMm: nominalSizeMm,
            BoundingBoxMm: box,
            HasSolid: hasSolid,
            HasModeledInsulation: hasModeledInsulation,
            ModeledInsulationThicknessMm: modeledInsulationMm,
            ExpectsInsulation: expectsInsulation,
            IsDuctCategory: true,
            ConnectedElementKeys: connected);

    private static ClashElementSnapshot MakeBeam(
        long id,
        string uniqueId,
        BoundingBoxMm box,
        string modelKey = "LINK-STR",
        string modelName = "STR_Model.rvt",
        bool hasSolid = true,
        string size = "300x600",
        double? nominalSizeMm = 600,
        string level = "L01") =>
        new(
            ElementId: id,
            UniqueId: uniqueId,
            ModelKey: modelKey,
            ModelDisplayName: modelName,
            CategoryKey: "OST_StructuralFraming",
            CategoryDisplayName: "Structural Framing",
            FamilyAndType: "RC Beam: 300x600",
            SystemName: string.Empty,
            LevelName: level,
            SizeDisplay: size,
            NominalSizeMm: nominalSizeMm,
            BoundingBoxMm: box,
            HasSolid: hasSolid);

    private static PairGeometryMeasurement SolidBoxResolver(ClashElementSnapshot a, ClashElementSnapshot b)
    {
        var boxA = a.BoundingBoxMm!;
        var boxB = b.BoundingBoxMm!;
        var inter = boxA.IntersectBox(boxB);
        if (inter is not null)
        {
            var pen = Math.Min(inter.SizeX, Math.Min(inter.SizeY, inter.SizeZ));
            if (pen > 1e-6)
                return new PairGeometryMeasurement(GeometryCheckMode.SolidVerified, true, pen, 0, inter);
        }

        return new PairGeometryMeasurement(
            GeometryCheckMode.SolidVerified,
            false,
            0,
            boxA.DistanceTo(boxB),
            boxA.Union(boxB));
    }

    // 1. Link unloaded
    [Fact]
    public void PreCheck_UnloadedLink_RecordsNotCheckedAndPreventsZeroClashClaim()
    {
        var unloadedLink = new LinkModelSnapshot(
            LinkInstanceId: 9001,
            LinkUniqueId: "LINK-STR-UNLOADED",
            LinkName: "STR_Model",
            FileName: "STR_Model.rvt",
            LastModifiedUtc: new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero),
            IsLoaded: false,
            Grids: [],
            Levels: [],
            Worksets: []);

        var preCheck = ClashPreChecker.RunPreCheck(
            SampleHostGrids,
            SampleHostLevels,
            [],
            [unloadedLink],
            clearanceMm: 50);

        Assert.Equal(1, preCheck.UnloadedLinkCount);
        Assert.Contains(preCheck.PreCheckNotCheckedItems, x => x.Reason == NotCheckedReason.LinkUnloaded && x.ModelName == "STR_Model");
        Assert.Contains(preCheck.LinkAlignments, a => a.Status == LinkAlignmentStatus.Unloaded);

        var duct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2800, 1000, 600, 3200));
        var report = ClashEvaluator.Evaluate(
            [duct],
            [],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver);

        Assert.False(report.Coverage.IsFullCoverage);
        Assert.Equal(1, report.Coverage.UnloadedLinkCount);
        Assert.DoesNotContain("0 clash", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("No clash", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
    }

    // 2. Workset closed
    [Fact]
    public void PreCheck_ClosedWorkset_RecordsNotCheckedAndMarksIncompleteCoverage()
    {
        var hostWorksets = new List<WorksetSnapshot>
        {
            new(1, "ACMV_Main", true, "Host"),
            new(2, "ACMV_Plantroom", false, "Host")
        };

        var preCheck = ClashPreChecker.RunPreCheck(
            SampleHostGrids,
            SampleHostLevels,
            hostWorksets,
            [],
            clearanceMm: 50);

        Assert.Equal(1, preCheck.ClosedWorksetCount);
        Assert.Contains(preCheck.PreCheckNotCheckedItems, x =>
            x.Reason == NotCheckedReason.WorksetClosed && x.Details.Contains("ACMV_Plantroom"));

        var duct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2800, 1000, 600, 3200));
        var report = ClashEvaluator.Evaluate(
            [duct],
            [],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver);

        Assert.False(report.Coverage.IsFullCoverage);
        Assert.Equal(1, report.Coverage.ClosedWorksetCount);
        Assert.DoesNotContain("0 clash", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
    }

    // 3. Link misaligned: stops by default; when user continues, all results for that link become Uncertain
    [Fact]
    public void MisalignedLink_BlocksByDefault_AndMarksAllItsFindingsUncertainWhenContinued()
    {
        var shiftedLink = new LinkModelSnapshot(
            LinkInstanceId: 9002,
            LinkUniqueId: "LINK-STR",
            LinkName: "STR_Model",
            FileName: "STR_Model.rvt",
            LastModifiedUtc: new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero),
            IsLoaded: true,
            Grids: [new("A", 35, 0, 35, 10000)], // 35 mm shift > 5 mm tolerance
            Levels: [new("L01", 0)],
            Worksets: []);

        var cfg = ClashCheckConfig.CreateDefault();
        var preCheck = ClashPreChecker.RunPreCheck(
            SampleHostGrids,
            SampleHostLevels,
            [],
            [shiftedLink],
            clearanceMm: 50,
            cfg);

        Assert.True(preCheck.HasMisalignedLinks);
        Assert.True(preCheck.HasBlockingIssues);
        Assert.Contains("LINK-STR", preCheck.MisalignedLinkKeys);

        var duct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2800, 1000, 600, 3200));
        var beam = MakeBeam(201, "B-201", new BoundingBoxMm(200, 100, 2900, 800, 500, 3500), modelKey: "LINK-STR");

        // Blocked by default when ContinueOnMisalignedLinks == false
        var blockedReport = ClashEvaluator.Evaluate(
            [duct],
            [beam],
            preCheck,
            new ClashRunOptions(50, ContinueOnMisalignedLinks: false, ClashScopeKind.WholeModel, "Whole Model", cfg),
            SampleHostGrids,
            SolidBoxResolver);

        Assert.True(blockedReport.BlockedByMisalignedLinks);
        Assert.False(blockedReport.Coverage.IsFullCoverage);
        Assert.DoesNotContain("0 clashes", blockedReport.Coverage.Headline);
        Assert.Empty(blockedReport.Findings);

        // When user explicitly continues, even a solid intersection with that link MUST be Uncertain
        var continuedReport = ClashEvaluator.Evaluate(
            [duct],
            [beam],
            preCheck,
            new ClashRunOptions(50, ContinueOnMisalignedLinks: true, ClashScopeKind.WholeModel, "Whole Model", cfg),
            SampleHostGrids,
            SolidBoxResolver);

        Assert.False(continuedReport.BlockedByMisalignedLinks);
        var finding = Assert.Single(continuedReport.Findings);
        Assert.Equal(ClashResultKind.Uncertain, finding.ResultKind);
        Assert.True(finding.IsFromMisalignedLink);
        Assert.Contains("misaligned", finding.Notes, StringComparison.OrdinalIgnoreCase);
    }

    // 4. No matching grids or levels -> "Cannot verify"
    [Fact]
    public void PreCheck_NoMatchingGridsOrLevels_ReportsCannotVerify()
    {
        var linkNoCommonDatums = new LinkModelSnapshot(
            LinkInstanceId: 9003,
            LinkUniqueId: "LINK-ARCH",
            LinkName: "ARCH_Model",
            FileName: "ARCH_Model.rvt",
            LastModifiedUtc: new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero),
            IsLoaded: true,
            Grids: [new("X1", 0, 0, 0, 10000)],
            Levels: [new("Ground Floor", 0)],
            Worksets: []);

        var preCheck = ClashPreChecker.RunPreCheck(
            SampleHostGrids,
            SampleHostLevels,
            [],
            [linkNoCommonDatums],
            clearanceMm: 50);

        var alignment = Assert.Single(preCheck.LinkAlignments);
        Assert.Equal(LinkAlignmentStatus.CannotVerify, alignment.Status);
        Assert.Contains("Cannot verify", alignment.Details, StringComparison.OrdinalIgnoreCase);
        Assert.False(preCheck.HasMisalignedLinks);
        Assert.Contains(preCheck.Warnings, w => w.Code == "LINK_ALIGNMENT_CANNOT_VERIFY");
    }

    // 5. Missing modeled insulation -> uses config thickness, marks "assumed" & Uncertain
    [Fact]
    public void MissingInsulation_UsesConfiguredAssumedThicknessAndMarksAssumedUncertain()
    {
        var cfg = ClashCheckConfig.CreateDefault();
        cfg.AssumedDuctInsulationMm = 25.0;

        // Bare gap = 60 mm (>= 50 mm clearance), but with 25 mm assumed insulation effective gap = 35 mm (< 50 mm -> 15 mm short)
        var uninsulatedDuct = MakeDuct(
            101,
            "D-101",
            new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400),
            hasModeledInsulation: false,
            modeledInsulationMm: 0.0,
            expectsInsulation: true);

        var beamAbove = MakeBeam(
            201,
            "B-201",
            new BoundingBoxMm(200, 100, 2460, 800, 500, 2900));

        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50, cfg);
        var report = ClashEvaluator.Evaluate(
            [uninsulatedDuct],
            [beamAbove],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", cfg),
            SampleHostGrids,
            SolidBoxResolver);

        var finding = Assert.Single(report.Findings);
        Assert.Equal(ClashResultKind.Uncertain, finding.ResultKind);
        Assert.True(finding.IsAssumedInsulation);
        Assert.Contains("assumed", finding.Notes, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(35.0, finding.SurfaceGapMm);
        Assert.Equal(15.0, finding.ClearanceShortfallMm);
    }

    // 6. Generic Model included -> flagged with uncertain category & Uncertain result
    [Fact]
    public void GenericModel_IsCheckedAndFlaggedAsUncertainCategory()
    {
        var duct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400));
        var genericModel = new ClashElementSnapshot(
            ElementId: 301,
            UniqueId: "GM-301",
            ModelKey: "HOST",
            ModelDisplayName: "Host",
            CategoryKey: "OST_GenericModel",
            CategoryDisplayName: "Generic Models",
            FamilyAndType: "Custom Box: Unknown",
            SystemName: string.Empty,
            LevelName: "L01",
            SizeDisplay: "500x500",
            NominalSizeMm: 500,
            BoundingBoxMm: new BoundingBoxMm(200, 100, 2100, 700, 500, 2600),
            HasSolid: true,
            IsGenericModel: true);

        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50);
        var report = ClashEvaluator.Evaluate(
            [duct],
            [genericModel],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver);

        var finding = Assert.Single(report.Findings);
        Assert.Equal(ClashResultKind.Uncertain, finding.ResultKind);
        Assert.True(finding.IsGenericModelInvolved);
        Assert.Contains("Generic Model", finding.Notes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("category uncertain", finding.Notes, StringComparison.OrdinalIgnoreCase);
    }

    // 7. No solid geometry & CAD import -> NotChecked with explicit reasons
    [Fact]
    public void NoSolidAndCadImport_RecordedAsNotCheckedWithReasons()
    {
        var validDuct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400));
        var noSolidElem = MakeBeam(201, "B-NOSOLID", new BoundingBoxMm(0, 0, 2000, 500, 500, 2500), hasSolid: false);
        var cadImport = new ClashElementSnapshot(
            ElementId: 401,
            UniqueId: "CAD-401",
            ModelKey: "HOST",
            ModelDisplayName: "Host",
            CategoryKey: "ImportInstance",
            CategoryDisplayName: "CAD Import",
            FamilyAndType: "FloorPlan_L01.dwg",
            SystemName: string.Empty,
            LevelName: "L01",
            SizeDisplay: string.Empty,
            NominalSizeMm: null,
            BoundingBoxMm: new BoundingBoxMm(0, 0, 0, 5000, 5000, 100),
            HasSolid: false,
            IsCadImport: true);

        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50);
        var report = ClashEvaluator.Evaluate(
            [validDuct],
            [noSolidElem, cadImport],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver);

        Assert.Empty(report.Findings);
        Assert.Contains(report.NotCheckedItems, x => x.Reason == NotCheckedReason.NoSolidGeometry && x.ElementId == 201);
        Assert.Contains(report.NotCheckedItems, x => x.Reason == NotCheckedReason.CadImport && x.ElementId == 401);
        Assert.False(report.Coverage.IsFullCoverage);
    }

    // 8. Duplicate elements (same location, category, size) separated as Duplicate
    [Fact]
    public void DuplicateElements_SeparatedIntoDuplicatesAndNotReportedAsRegularClash()
    {
        var duct1 = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400), size: "600x400", nominalSizeMm: 600);
        var duct2 = MakeDuct(102, "D-102", new BoundingBoxMm(1, 0, 2001, 1001, 600, 2401), size: "600x400", nominalSizeMm: 600);

        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50);
        var report = ClashEvaluator.Evaluate(
            [duct1, duct2],
            [duct1, duct2],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver);

        Assert.Empty(report.Findings);
        var dup = Assert.Single(report.Duplicates);
        Assert.Equal("Ducts", dup.CategoryDisplayName);
        Assert.Equal("600x400", dup.SizeDisplay);
        Assert.Equal(1, report.Coverage.DuplicateCount);
    }

    // 9. Abnormal clearance (500 mm > 300 mm, and < 0 mm) triggers warning
    [Theory]
    [InlineData(500.0)]
    [InlineData(-10.0)]
    public void AbnormalClearance_ProducesPreCheckWarning(double abnormalClearanceMm)
    {
        var preCheck = ClashPreChecker.RunPreCheck(
            SampleHostGrids,
            SampleHostLevels,
            [],
            [],
            clearanceMm: abnormalClearanceMm,
            ClashCheckConfig.CreateDefault());

        Assert.Contains(preCheck.Warnings, w => w.Code == "ABNORMAL_CLEARANCE");
    }

    // 10. Cancel halfway -> remaining elements recorded as NotChecked
    [Fact]
    public void CancelledMidRun_MarksRemainingElementsAsNotChecked()
    {
        var cts = new CancellationTokenSource();
        var ducts = new List<ClashElementSnapshot>
        {
            MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400)),
            MakeDuct(102, "D-102", new BoundingBoxMm(2000, 0, 2000, 3000, 600, 2400)),
            MakeDuct(103, "D-103", new BoundingBoxMm(4000, 0, 2000, 5000, 600, 2400)),
            MakeDuct(104, "D-104", new BoundingBoxMm(6000, 0, 2000, 7000, 600, 2400))
        };
        var beam = MakeBeam(201, "B-201", new BoundingBoxMm(0, 0, 2100, 500, 500, 2500));

        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50);
        var report = ClashEvaluator.Evaluate(
            ducts,
            [beam],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver,
            cancellationToken: cts.Token,
            progressCallback: (current, _, _) =>
            {
                if (current == 2)
                    cts.Cancel();
            });

        Assert.True(report.Coverage.WasCancelled);
        Assert.False(report.Coverage.IsFullCoverage);
        Assert.True(report.NotCheckedItems.Count >= 2);
        Assert.All(report.NotCheckedItems, nc => Assert.Equal(NotCheckedReason.CancelledByUser, nc.Reason));
        Assert.Contains("CANCELLED", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
    }

    // 11. Coverage incomplete -> NEVER outputs "0 clash" or "No clashes" in headline or CSV
    [Fact]
    public void IncompleteCoverage_NeverOutputsZeroClashOrNoClashes()
    {
        var duct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400));
        var noSolidBeam = MakeBeam(201, "B-201", new BoundingBoxMm(5000, 5000, 2000, 6000, 5500, 2400), hasSolid: false);

        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50);
        var report = ClashEvaluator.Evaluate(
            [duct],
            [noSolidBeam],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver);

        Assert.Empty(report.Findings);
        Assert.False(report.Coverage.IsFullCoverage);
        Assert.DoesNotContain("0 clash", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("No clash", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);

        var csv = ClashCsvWriter.BuildCsv(report);
        Assert.DoesNotContain("0 clash", csv, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("No clash", csv, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMITATION:", csv);
    }

    // 12. Element moved or resized resets status from Reviewed/Accepted back to New; Accepted requires reason
    [Fact]
    public void ElementMovedOrResized_ResetsReviewedOrAcceptedStatusBackToNew()
    {
        var duct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400), size: "600x400");
        var beam = MakeBeam(201, "B-201", new BoundingBoxMm(200, 100, 2100, 800, 500, 2700));
        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50);
        var opts = new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault());

        var run1 = ClashEvaluator.Evaluate([duct], [beam], preCheck, opts, SampleHostGrids, SolidBoxResolver);
        var f1 = Assert.Single(run1.Findings);
        Assert.Equal(ClashReviewStatus.New, f1.Status);

        var store = new ClashStatusStore();
        var batch = new[] { f1, f1 with { ClashKey = "second" } };
        var calls = 0;
        void SaveBatch(Action<ClashStatusStore> save) =>
            ClashStatusManager.SaveStatuses(store, batch, ClashReviewStatus.Accepted,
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


        // Accepted without reason must be rejected
        var (okEmpty, _) = ClashStatusManager.ValidateStatusUpdate(ClashReviewStatus.Accepted, "   ", "EngineerA");
        Assert.False(okEmpty);
        Assert.Throws<ArgumentException>(() =>
            ClashStatusManager.UpsertStatus(store, f1, ClashReviewStatus.Accepted, "EngineerA", "", DateTimeOffset.UtcNow));

        // Save Accepted with reason
        ClashStatusManager.UpsertStatus(store, f1, ClashReviewStatus.Accepted, "EngineerA", "Approved penetration sleeve", DateTimeOffset.UtcNow);

        // Round-trip serialize/deserialize store
        var restoredStore = ClashStatusManager.Deserialize(ClashStatusManager.Serialize(store));

        // Run 2: same geometry -> stays Accepted
        var run2 = ClashEvaluator.Evaluate([duct], [beam], preCheck, opts, SampleHostGrids, SolidBoxResolver, restoredStore);
        var f2 = Assert.Single(run2.Findings);
        Assert.Equal(ClashReviewStatus.Accepted, f2.Status);
        Assert.False(f2.StatusResetDueToChange);
        Assert.Equal("Approved penetration sleeve", f2.StatusReason);

        // Run 3: duct moved by 50 mm -> resets to New
        var movedDuct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 50, 2000, 1000, 650, 2400), size: "600x400");
        var run3 = ClashEvaluator.Evaluate([movedDuct], [beam], preCheck, opts, SampleHostGrids, SolidBoxResolver, restoredStore);
        var f3 = Assert.Single(run3.Findings);
        Assert.Equal(ClashReviewStatus.New, f3.Status);
        Assert.True(f3.StatusResetDueToChange);

        // Run 4: duct resized (size string changed) -> resets to New
        var resizedDuct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400), size: "700x400");
        var run4 = ClashEvaluator.Evaluate([resizedDuct], [beam], preCheck, opts, SampleHostGrids, SolidBoxResolver, restoredStore);
        var f4 = Assert.Single(run4.Findings);
        Assert.Equal(ClashReviewStatus.New, f4.Status);
        Assert.True(f4.StatusResetDueToChange);
    }

    // 13. Exact clearance boundary: 49 mm (Clearance), 50 mm (Clear), 51 mm (Clear)
    [Theory]
    [InlineData(49.0, true, 1.0)]
    [InlineData(50.0, false, 0.0)]
    [InlineData(51.0, false, 0.0)]
    public void ClearanceBoundary_49_50_51_Mm_ClassifiesAccurately(
        double gapMm,
        bool expectClearanceFinding,
        double expectedShortfallMm)
    {
        // Duct top at Z = 2400 (with modeled insulation already included in outer solid)
        var duct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400), hasModeledInsulation: true);
        // Beam bottom at Z = 2400 + gapMm
        var beam = MakeBeam(201, "B-201", new BoundingBoxMm(200, 100, 2400 + gapMm, 800, 500, 2800 + gapMm));

        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50);
        var report = ClashEvaluator.Evaluate(
            [duct],
            [beam],
            preCheck,
            new ClashRunOptions(50.0, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver);

        if (expectClearanceFinding)
        {
            var finding = Assert.Single(report.Findings);
            Assert.Equal(ClashResultKind.Clearance, finding.ResultKind);
            Assert.Equal(gapMm, finding.SurfaceGapMm);
            Assert.Equal(expectedShortfallMm, finding.ClearanceShortfallMm);
        }
        else
        {
            Assert.Empty(report.Findings);
            Assert.True(report.Coverage.IsFullCoverage);
        }
    }

    // 14. Box-only evaluation is NEVER Confirmed (always Uncertain)
    [Fact]
    public void BoxOnlyEvaluation_NeverConfirmed_AlwaysUncertain()
    {
        var duct = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400));
        var beam = MakeBeam(201, "B-201", new BoundingBoxMm(200, 100, 2100, 800, 500, 2700));
        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50);

        // Passing null resolver uses DefaultBoundingBoxOnlyResolver
        var report = ClashEvaluator.Evaluate(
            [duct],
            [beam],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            geometryResolver: null);

        var finding = Assert.Single(report.Findings);
        Assert.Equal(ClashResultKind.Uncertain, finding.ResultKind);
        Assert.True(finding.IsBoxOnly);
    }

    // 15. Directly connected elements and insulation-to-host pairs are excluded
    [Fact]
    public void DirectlyConnectedElementsAndInsulationHostPairs_AreExcluded()
    {
        var duct = MakeDuct(
            101,
            "D-101",
            new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400),
            connected: [ClashKeyGenerator.BuildElementIdKey(ClashKeyGenerator.HostModelKey, 102)]);

        var elbow = new ClashElementSnapshot(
            ElementId: 102,
            UniqueId: "DF-102",
            ModelKey: ClashKeyGenerator.HostModelKey,
            ModelDisplayName: "Host",
            CategoryKey: "OST_DuctFitting",
            CategoryDisplayName: "Duct Fittings",
            FamilyAndType: "Elbow",
            SystemName: "Supply Air",
            LevelName: "L01",
            SizeDisplay: "600x400",
            NominalSizeMm: 600,
            BoundingBoxMm: new BoundingBoxMm(950, 0, 2000, 1400, 600, 2400),
            HasSolid: true,
            ConnectedElementKeys: [ClashKeyGenerator.BuildElementIdKey(ClashKeyGenerator.HostModelKey, 101)]);

        var insulation = new ClashElementSnapshot(
            ElementId: 103,
            UniqueId: "INS-103",
            ModelKey: ClashKeyGenerator.HostModelKey,
            ModelDisplayName: "Host",
            CategoryKey: "OST_DuctInsulations",
            CategoryDisplayName: "Duct Insulations",
            FamilyAndType: "Fiberglass 25mm",
            SystemName: "Supply Air",
            LevelName: "L01",
            SizeDisplay: "25 mm",
            NominalSizeMm: 25,
            BoundingBoxMm: new BoundingBoxMm(-25, -25, 1975, 1025, 625, 2425),
            HasSolid: true,
            IsInsulationElement: true,
            InsulationHostElementId: 101,
            InsulationHostUniqueId: "D-101");

        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50);
        var report = ClashEvaluator.Evaluate(
            [duct],
            [elbow, insulation],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver);

        Assert.Empty(report.Findings);
    }

    // 16. CSV formula injection neutralization
    [Theory]
    [InlineData("=CMD|' /C calc'!A0", "'=CMD|' /C calc'!A0")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@SUM(A1:A2)", "'@SUM(A1:A2)")]
    [InlineData("\t=HYPERLINK(\"http://bad\")", "\"'\t=HYPERLINK(\"\"http://bad\"\")\"")]
    public void CsvEscape_NeutralizesExcelFormulaInjection(string input, string expected)
    {
        var actual = ClashCsvWriter.EscapeFormulaSafeCsv(input);
        Assert.Equal(expected, actual);
    }

    // 17. Nearby clashes with same cause are clustered into one group
    [Fact]
    public void NearbySameCauseClashes_ClusterIntoSingleGroup()
    {
        var duct1 = MakeDuct(101, "D-101", new BoundingBoxMm(0, 0, 2000, 1000, 600, 2400));
        var beam1 = MakeBeam(201, "B-201", new BoundingBoxMm(100, 100, 2100, 400, 500, 2700));
        var beam2 = MakeBeam(202, "B-202", new BoundingBoxMm(500, 100, 2100, 800, 500, 2700)); // 100 mm away from beam1 (< 500 mm)
        var farBeam = MakeBeam(203, "B-203", new BoundingBoxMm(4000, 4000, 2100, 4300, 4500, 2700));
        var farDuct = MakeDuct(102, "D-102", new BoundingBoxMm(3900, 3900, 2000, 4500, 4600, 2400));

        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], 50);
        var report = ClashEvaluator.Evaluate(
            [duct1, farDuct],
            [beam1, beam2, farBeam],
            preCheck,
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver);

        Assert.Equal(3, report.Findings.Count);
        Assert.Equal(2, report.Groups.Count);
        Assert.Contains(report.Groups, g => g.Findings.Count == 2);
        Assert.Contains(report.Groups, g => g.Findings.Count == 1);
    }

    // 18. Upgrade compatibility: v0.1.0 / v0.2.0 config without ClashCheck section loads with defaults
    [Fact]
    public void LegacyConfigWithoutClashCheckSection_LoadsWithClashCheckDefaults()
    {
        var defaults = AcmvDocConfigDefaults.CreateDefault();
        var json = AcmvDocConfigLoader.Serialize(defaults);

        // Strip ClashCheck and Schematic sections to simulate a v0.1.0 config file on disk
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var dict = new Dictionary<string, object?>();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Name is "ClashCheck" or "Schematic")
                continue;
            dict[prop.Name] = prop.Value;
        }
        var legacyJson = System.Text.Json.JsonSerializer.Serialize(dict);

        var loaded = AcmvDocConfigLoader.LoadFromJson(legacyJson);
        Assert.True(loaded.IsValid, string.Join("; ", loaded.Errors));
        Assert.NotNull(loaded.Config);
        Assert.NotNull(loaded.Config!.ClashCheck);
        Assert.Equal(50.0, loaded.Config.ClashCheck.DefaultClearanceMm);
        Assert.Equal(300.0, loaded.Config.ClashCheck.ClearanceWarningMaxMm);
        Assert.Equal("ACMV_Clash", loaded.Config.ClashCheck.ClashViewName);
        Assert.NotNull(loaded.Config.Schematic);
    }

    private static ClashCheckReport RunPair(ClashElementSnapshot? a, ClashElementSnapshot? b) =>
        ClashEvaluator.Evaluate(
            a is null ? [] : [a],
            b is null ? [] : [b],
            ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [], clearanceMm: 50),
            new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()),
            SampleHostGrids,
            SolidBoxResolver);

    [Theory]
    [InlineData(20, 0)]
    [InlineData(-20, 1)]
    public void PartsJoinedThroughOneFitting_OnlyRealOverlapIsReported(double gapMm, int expectedFindings)
    {
        var a = MakeDuct(1, "D-1", new BoundingBoxMm(0, 0, 0, 1000, 600, 400)) with { JoiningElementKeys = ["HOST#9"] };
        var b = MakeDuct(2, "D-2", new BoundingBoxMm(1000 + gapMm, 0, 0, 3000, 600, 400)) with { JoiningElementKeys = ["HOST#9"] };

        Assert.Equal(expectedFindings, RunPair(a, b).Findings.Count);
    }

    [Fact]
    public void AirTerminalInCeiling_IsNotReported()
    {
        var terminal = MakeDuct(1, "T-1", new BoundingBoxMm(0, 0, 2600, 600, 600, 2900)) with { CategoryKey = "OST_DuctTerminal" };
        var ceiling = MakeBeam(2, "C-1", new BoundingBoxMm(-5000, -5000, 2700, 5000, 5000, 2712)) with { CategoryKey = "OST_Ceilings" };

        Assert.Empty(RunPair(terminal, ceiling).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptySide_NeverClaimsZeroClash(bool emptySideA)
    {
        var duct = MakeDuct(1, "D-1", new BoundingBoxMm(0, 0, 0, 1000, 600, 400));
        var report = emptySideA ? RunPair(null, duct) : RunPair(duct, null);

        Assert.False(report.Coverage.IsFullCoverage);
        Assert.DoesNotContain("0 clash", report.Coverage.Headline, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(report.NotCheckedItems, i => i.Reason == NotCheckedReason.NothingToCompare);
    }

    [Fact]
    public void NestedLink_IsReportedAsNotChecked()
    {
        var link = new LinkModelSnapshot(1, "LINK-A", "ARC", "ARC.rvt", null, true, [], [], [], ["STR.rvt"]);
        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [link], clearanceMm: 50);

        Assert.Contains(preCheck.PreCheckNotCheckedItems, i => i.Reason == NotCheckedReason.NestedLink);
    }

    [Fact]
    public void MisalignedLink_ShowsTheOffsetValue()
    {
        var level = SampleHostLevels[0];
        var link = new LinkModelSnapshot(1, "LINK-A", "STR", "STR.rvt", null, true, [],
            [level with { ElevationMm = level.ElevationMm + 123.4 }], []);
        var preCheck = ClashPreChecker.RunPreCheck(SampleHostGrids, SampleHostLevels, [], [link], clearanceMm: 50);

        Assert.Contains("offset 123.4 mm", preCheck.LinkAlignments[0].Details);
    }
}
