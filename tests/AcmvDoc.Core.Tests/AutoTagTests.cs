using AcmvDoc.Core.AutoTag;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class AutoTagTests
{
    private static AutoTagElementInput MakeDuct(
        long id,
        double x0,
        double y0,
        double x1,
        double y1,
        string size = "600x400",
        string system = "SA-1",
        bool alreadyTagged = false,
        IReadOnlyList<AutoTagPoint2D>? existingTags = null,
        double? length3DMm = null,
        long linkInstanceId = AutoTagElementKey.HostLinkInstanceId,
        params long[] neighbors)
    {
        var dx = x1 - x0;
        var dy = y1 - y0;
        var len2D = Math.Sqrt(dx * dx + dy * dy);
        return new AutoTagElementInput(
            Key: new AutoTagElementKey(linkInstanceId, id),
            Category: AutoTagCategory.Ducts,
            AlreadyTagged: alreadyTagged,
            ExistingTagPositions: existingTags ?? Array.Empty<AutoTagPoint2D>(),
            IsLinear: true,
            Start2D: new(x0, y0),
            End2D: new(x1, y1),
            Length3DMm: length3DMm ?? len2D,
            ElementHalfThicknessMm: 300,
            SizeKey: size,
            SystemKey: system,
            InlineNeighborKeys: neighbors.Select(n => new AutoTagElementKey(linkInstanceId, n)).ToArray());
    }

    [Fact]
    public void Planner_InlineSameSizeSameSystemRun_TagsLongestPieceAndSkipsRestAsSameRun()
    {
        // Three inline ducts of same size & system: 3m (1), 7m (2, longest), 2m (3) -> total 12m <= 15m
        var inputs = new List<AutoTagElementInput>
        {
            MakeDuct(1, 0, 0, 3000, 0, neighbors: [2]),
            MakeDuct(2, 3000, 0, 10000, 0, neighbors: [1, 3]),
            MakeDuct(3, 10000, 0, 12000, 0, neighbors: [2])
        };

        var plan = AutoTagPlanner.Plan(inputs, viewScale: 100);

        var target = Assert.Single(plan.Targets);
        Assert.Equal(AutoTagElementKey.Host(2), target.Key);
        Assert.Equal(6500, target.Anchor2D.UMm, 1);
        Assert.Equal(0, target.Anchor2D.VMm, 1);
        Assert.Equal(0.5, target.NormalizedParameter, 3);
        Assert.True(target.PreferModelOrientation);
        Assert.Equal(2, plan.SkippedCounts[AutoTagSkipReason.SameRun]);
        Assert.Equal(0, plan.SkippedCounts[AutoTagSkipReason.Short]);
    }

    [Fact]
    public void Planner_SameElementIdAcrossHostAndTwoLinkInstances_KeepsDistinctAndNeverJoinsRunsAcrossModels()
    {
        // Host duct 100, Link instance 500 duct 100, and Link instance 600 duct 100 all share ElementId 100.
        // Even if cross-model neighbor keys are supplied, runs must NEVER join across models.
        var hostDuct = new AutoTagElementInput(
            Key: AutoTagElementKey.Host(100),
            Category: AutoTagCategory.Ducts,
            AlreadyTagged: false,
            ExistingTagPositions: [],
            IsLinear: true,
            Start2D: new(0, 0),
            End2D: new(4000, 0),
            Length3DMm: 4000,
            ElementHalfThicknessMm: 300,
            SizeKey: "600x400",
            SystemKey: "SA-1",
            InlineNeighborKeys: [AutoTagElementKey.Linked(500, 100)]);

        var link1Duct = new AutoTagElementInput(
            Key: AutoTagElementKey.Linked(500, 100),
            Category: AutoTagCategory.Ducts,
            AlreadyTagged: true,
            ExistingTagPositions: [new(6000, 0)],
            IsLinear: true,
            Start2D: new(4000, 0),
            End2D: new(8000, 0),
            Length3DMm: 4000,
            ElementHalfThicknessMm: 300,
            SizeKey: "600x400",
            SystemKey: "SA-1",
            InlineNeighborKeys: [AutoTagElementKey.Host(100), AutoTagElementKey.Linked(600, 100)]);

        var link2Duct = new AutoTagElementInput(
            Key: AutoTagElementKey.Linked(600, 100),
            Category: AutoTagCategory.Ducts,
            AlreadyTagged: false,
            ExistingTagPositions: [],
            IsLinear: true,
            Start2D: new(8000, 0),
            End2D: new(12000, 0),
            Length3DMm: 4000,
            ElementHalfThicknessMm: 300,
            SizeKey: "600x400",
            SystemKey: "SA-1",
            InlineNeighborKeys: [AutoTagElementKey.Linked(500, 100)]);

        var plan = AutoTagPlanner.Plan([hostDuct, link1Duct, link2Duct], viewScale: 100);

        Assert.Equal(2, plan.Targets.Count);
        Assert.Contains(plan.Targets, t => t.Key == AutoTagElementKey.Host(100));
        Assert.Contains(plan.Targets, t => t.Key == AutoTagElementKey.Linked(600, 100));
        Assert.Equal(1, plan.SkippedCounts[AutoTagSkipReason.AlreadyTagged]);
        Assert.Equal(0, plan.SkippedCounts[AutoTagSkipReason.SameRun]);
    }

    [Fact]
    public void Planner_DifferentSizeOrSystem_SplitsIntoSeparateRuns()
    {
        var inputs = new List<AutoTagElementInput>
        {
            MakeDuct(1, 0, 0, 4000, 0, size: "600x400", system: "SA-1", neighbors: [2]),
            MakeDuct(2, 4000, 0, 8000, 0, size: "400x300", system: "SA-1", neighbors: [1, 3]),
            MakeDuct(3, 8000, 0, 12000, 0, size: "400x300", system: "RA-1", neighbors: [2])
        };

        var plan = AutoTagPlanner.Plan(inputs, viewScale: 100);

        Assert.Equal(3, plan.Targets.Count);
        Assert.Equal(0, plan.SkippedCounts[AutoTagSkipReason.SameRun]);
    }

    [Fact]
    public void Planner_LongRunOver15m_PlacesTagRoughlyEvery15m()
    {
        // Single 34 m straight duct -> ceil(34 / 15) = 3 tags evenly spaced along it
        var inputs = new List<AutoTagElementInput>
        {
            MakeDuct(10, 0, 0, 34000, 0)
        };

        var plan = AutoTagPlanner.Plan(inputs, viewScale: 100);

        Assert.Equal(3, plan.Targets.Count);
        Assert.All(plan.Targets, t => Assert.Equal(AutoTagElementKey.Host(10), t.Key));
        var xs = plan.Targets.Select(t => t.Anchor2D.UMm).OrderBy(x => x).ToList();
        Assert.InRange(xs[1] - xs[0], 9000, 15000);
        Assert.InRange(xs[2] - xs[1], 9000, 15000);
    }

    [Fact]
    public void Planner_SingleVeryLongDuctAlreadyHavingOneTag_StaysAsIs()
    {
        // Single 34 m duct that already has one tag stays untouched (no extra tags added).
        var inputs = new List<AutoTagElementInput>
        {
            MakeDuct(10, 0, 0, 34000, 0, alreadyTagged: true, existingTags: [new(5000, 0)])
        };

        var plan = AutoTagPlanner.Plan(inputs, viewScale: 100);

        Assert.Empty(plan.Targets);
        Assert.Equal(1, plan.SkippedCounts[AutoTagSkipReason.AlreadyTagged]);
        Assert.Equal(0, plan.SkippedCounts[AutoTagSkipReason.SameRun]);
    }

    [Fact]
    public void Planner_AlreadyTaggedRun_SkipsShortRunButCoversUncoveredEndOfLongRun()
    {
        // Short 10 m run with piece 1 already tagged -> piece 2 skipped as SameRun
        var shortRun = new List<AutoTagElementInput>
        {
            MakeDuct(1, 0, 0, 5000, 0, alreadyTagged: true, existingTags: [new(2500, 0)], neighbors: [2]),
            MakeDuct(2, 5000, 0, 10000, 0, neighbors: [1])
        };

        var shortPlan = AutoTagPlanner.Plan(shortRun, viewScale: 100);
        Assert.Empty(shortPlan.Targets);
        Assert.Equal(1, shortPlan.SkippedCounts[AutoTagSkipReason.AlreadyTagged]);
        Assert.Equal(1, shortPlan.SkippedCounts[AutoTagSkipReason.SameRun]);

        // Long 26 m run: piece 11 (4 m, tagged at 2 m) -> piece 12 (10 m, untagged) -> piece 13 (12 m, untagged, reversed coords)
        var longRun = new List<AutoTagElementInput>
        {
            MakeDuct(11, 0, 0, 4000, 0, alreadyTagged: true, existingTags: [new(2000, 0)], neighbors: [12]),
            MakeDuct(12, 4000, 0, 14000, 0, neighbors: [11, 13]),
            MakeDuct(13, 26000, 0, 14000, 0, neighbors: [12]) // drawn reversed
        };

        var longPlan = AutoTagPlanner.Plan(longRun, viewScale: 100);
        var target = Assert.Single(longPlan.Targets);
        // Uncovered station (~19.5 m) falls on piece 13
        Assert.Equal(AutoTagElementKey.Host(13), target.Key);
        Assert.Equal(1, longPlan.SkippedCounts[AutoTagSkipReason.AlreadyTagged]);
        Assert.Equal(1, longPlan.SkippedCounts[AutoTagSkipReason.SameRun]);
    }

    [Fact]
    public void Planner_SkipsVerticalAndShortPiecesRespectingViewScaleAndCropRegion()
    {
        // Crop box [0..10000, -5000..5000], scale 1:100 -> min length = 8 mm * 100 = 800 mm
        var crop = new AutoTagBox2D(0, -5000, 10000, 5000);
        var inputs = new List<AutoTagElementInput>
        {
            // Vertical riser: 3D length 4000 mm, 2D projection 100 mm -> Vertical
            MakeDuct(1, 2000, 0, 2100, 0, length3DMm: 4000),
            // Short stub: 500 mm < 800 mm -> Short
            MakeDuct(2, 3000, 1000, 3500, 1000),
            // Duct crossing right crop edge: [6000..14000], visible part is [6000..10000] -> midpoint at 8000 (t = 0.25)
            MakeDuct(3, 6000, 2000, 14000, 2000),
            // Duct barely poking into crop: [9500..14000], visible part is 500 mm < 800 mm -> Short
            MakeDuct(4, 9500, -2000, 14000, -2000)
        };

        var plan = AutoTagPlanner.Plan(inputs, viewScale: 100, cropBox: crop);

        var target = Assert.Single(plan.Targets);
        Assert.Equal(AutoTagElementKey.Host(3), target.Key);
        Assert.Equal(8000, target.Anchor2D.UMm, 1);
        Assert.Equal(2000, target.Anchor2D.VMm, 1);
        Assert.Equal(0.25, target.NormalizedParameter, 3);

        Assert.Equal(1, plan.SkippedCounts[AutoTagSkipReason.Vertical]);
        Assert.Equal(2, plan.SkippedCounts[AutoTagSkipReason.Short]);
    }

    [Fact]
    public void Planner_EquipmentTerminalsAndFlexUseHorizontalOrientation()
    {
        var inputs = new List<AutoTagElementInput>
        {
            new(AutoTagElementKey.Host(1), AutoTagCategory.AirTerminals, false, [], false, new(1000, 1000), new(1000, 1000), 0, 300, "", "", []),
            new(AutoTagElementKey.Host(2), AutoTagCategory.MechanicalEquipment, false, [], false, new(5000, 1000), new(5000, 1000), 0, 600, "", "", []),
            new(AutoTagElementKey.Linked(77, 3), AutoTagCategory.FlexDucts, false, [], true, new(1000, 2000), new(3000, 2000), 2200, 150, "250", "SA-1", [])
        };

        var plan = AutoTagPlanner.Plan(inputs, viewScale: 100);

        Assert.Equal(3, plan.Targets.Count);
        Assert.All(plan.Targets, t => Assert.False(t.PreferModelOrientation));
    }

    [Fact]
    public void PlacementSolver_LeaderTagUsesEstimatedHeadBoxInsteadOfHugeFullBoundingBox()
    {
        // Untouched leaderless tag of type 10 measures 1000x350 mm.
        // Leader tag of type 10 has head at (5000, 5000) but a huge bounding box covering (0, 0) to (5500, 5200).
        // Leader tag of type 20 (no leaderless reference) falls back to 12x4 paper mm * 100 = 1200x400 mm.
        var existingMeasurements = new List<ExistingTagMeasurement>
        {
            new(TypeId: 10, HasLeader: false, HeadPosition2D: new(10000, 10000), FullBoundingBox2D: AutoTagBox2D.FromCenterSize(new(10000, 10000), 1000, 350)),
            new(TypeId: 10, HasLeader: true, HeadPosition2D: new(5000, 5000), FullBoundingBox2D: new(0, 0, 5500, 5200)),
            new(TypeId: 20, HasLeader: true, HeadPosition2D: new(-5000, -5000), FullBoundingBox2D: new(-6000, -6000, 2000, 2000))
        };

        var obstacles = AutoTagPlacementSolver.BuildExistingTagObstacleBoxes(existingMeasurements, viewScale: 100);

        Assert.Equal(3, obstacles.Count);
        // Second obstacle is estimated around (5000, 5000) with size 1000x350 (NOT the huge 5500x5200 box)
        Assert.Equal(1000, obstacles[1].WidthMm, 1);
        Assert.Equal(350, obstacles[1].HeightMm, 1);
        Assert.Equal(5000, obstacles[1].Center.UMm, 1);
        Assert.Equal(5000, obstacles[1].Center.VMm, 1);

        // Third obstacle uses paper fallback 1200x400 around (-5000, -5000)
        Assert.Equal(1200, obstacles[2].WidthMm, 1);
        Assert.Equal(400, obstacles[2].HeightMm, 1);

        // A new tag at (1000, 1000) would have been blocked by the huge leader bounding boxes,
        // but with head-only boxes it lands freely right at its anchor with no leader!
        var decisions = AutoTagPlacementSolver.Solve(
            [new(0, new(1000, 1000), 1000, 350, new(1, 0), 200, IsLinearRun: true)],
            obstacles,
            viewScale: 100);

        var d = Assert.Single(decisions);
        Assert.False(d.NeedsLeader);
        Assert.False(d.CheckPosition);
        Assert.Equal(1000, d.HeadPosition2D.UMm, 1);
        Assert.Equal(1000, d.HeadPosition2D.VMm, 1);
    }

    [Fact]
    public void PlacementSolver_FreeSpotUsesNoLeaderAndAvoidsExistingAndNewTagOverlaps()
    {
        var existing = new List<AutoTagBox2D>
        {
            // Existing tag right on top of request 0's anchor (0, 0)
            AutoTagBox2D.FromCenterSize(new(0, 0), 1200, 400)
        };

        var requests = new List<AutoTagPlacementRequest>
        {
            new(0, new(0, 0), 1200, 400, new(1, 0), 200, IsLinearRun: true),
            // Second tag near the same anchor must also avoid both existing and tag 0
            new(1, new(100, 0), 1200, 400, new(1, 0), 200, IsLinearRun: true),
            // Third tag in open space needs no leader
            new(2, new(8000, 0), 1200, 400, new(1, 0), 200, IsLinearRun: true)
        };

        var decisions = AutoTagPlacementSolver.Solve(requests, existing, viewScale: 100);

        Assert.Equal(3, decisions.Count);
        Assert.True(decisions[0].NeedsLeader);
        Assert.False(decisions[0].CheckPosition);
        Assert.True(decisions[1].NeedsLeader);
        Assert.False(decisions[1].CheckPosition);
        Assert.False(decisions[2].NeedsLeader);
        Assert.False(decisions[2].CheckPosition);

        // No newly placed tag overlaps existing tags or another newly placed tag
        Assert.False(decisions[0].FinalBox.Intersects(existing[0]));
        Assert.False(decisions[1].FinalBox.Intersects(existing[0]));
        Assert.False(decisions[0].FinalBox.Intersects(decisions[1].FinalBox));
    }

    [Fact]
    public void PlacementSolver_CrowdedRegionStillPlacesAtBestSpotAndFlagsCheckPosition()
    {
        // Tight crop region completely blanketed by an existing tag
        var crop = new AutoTagBox2D(-1000, -1000, 1000, 1000);
        var existing = new List<AutoTagBox2D>
        {
            new(-1000, -1000, 1000, 1000)
        };

        var requests = new List<AutoTagPlacementRequest>
        {
            new(0, new(0, 0), 1200, 400, new(1, 0), 150, IsLinearRun: false)
        };

        var decisions = AutoTagPlacementSolver.Solve(requests, existing, viewScale: 100, cropBox: crop);

        var decision = Assert.Single(decisions);
        Assert.True(decision.CheckPosition);
    }

    [Fact]
    public void Preferences_DamagedJsonFallsBackToDefaultsAndValidRoundTrips()
    {
        var damaged = AutoTagPreferencesStore.Parse("{ not valid json !!!");
        Assert.Empty(damaged.CategoryEnabled);
        Assert.Empty(damaged.SelectedTagTypeByCategory);

        var wrongTypes = AutoTagPreferencesStore.Parse("""{"CategoryEnabled":"oops"}""");
        Assert.Empty(wrongTypes.CategoryEnabled);

        var tempFile = Path.Combine(Path.GetTempPath(), $"acmv-autotag-test-{Guid.NewGuid():N}.json");
        try
        {
            var prefs = new AutoTagPreferences();
            prefs.CategoryEnabled["Ducts"] = true;
            prefs.CategoryEnabled["PipeAccessories"] = true;
            prefs.SelectedTagTypeByCategory["Ducts"] = "M_Duct Size Tag:Standard";

            AutoTagPreferencesStore.Save(tempFile, prefs);
            var loaded = AutoTagPreferencesStore.Load(tempFile);

            Assert.True(loaded.CategoryEnabled["Ducts"]);
            Assert.True(loaded.CategoryEnabled["PipeAccessories"]);
            Assert.Equal("M_Duct Size Tag:Standard", loaded.SelectedTagTypeByCategory["Ducts"]);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void TagTypeSelector_PrefersLastUsedThenMostUsedThenFirstLoaded()
    {
        var options = AutoTagTypeSelector.SortOptions(
        [
            new(3, "Multi:Std", "[Multi-Category] Multi : Std", IsMultiCategory: true, ProjectUsageCount: 10),
            new(1, "DuctA:Std", "DuctA : Std", IsMultiCategory: false, ProjectUsageCount: 2),
            new(2, "DuctB:Std", "DuctB : Std", IsMultiCategory: false, ProjectUsageCount: 25)
        ]);

        // Category-specific sorted before multi-category
        Assert.Equal("DuctA:Std", options[0].Key);
        Assert.Equal("DuctB:Std", options[1].Key);
        Assert.Equal("Multi:Std", options[2].Key);

        // 1. Last used wins even if another type has higher project usage
        Assert.Equal(0, AutoTagTypeSelector.ChooseDefaultTagTypeIndex(options, "DuctA:Std"));
        // 2. When last used is missing/unloaded, most used in project wins
        Assert.Equal(1, AutoTagTypeSelector.ChooseDefaultTagTypeIndex(options, "DeletedFamily:Type"));
        // 3. When none are used in project, first loaded wins
        var unused = options.Select(o => o with { ProjectUsageCount = 0 }).ToList();
        Assert.Equal(0, AutoTagTypeSelector.ChooseDefaultTagTypeIndex(unused, null));
    }

    [Fact]
    public void CategoryRowState_CountForModels_SumsSelectedModels()
    {
        var row = new AutoTagCategoryRowState(
            Info: AutoTagCatalog.Get(AutoTagCategory.Ducts),
            UntaggedCountAll: 30,
            UntaggedCountSelected: 4,
            AvailableTagTypes: [],
            InitialSelectedTagTypeIndex: -1,
            InitialChecked: false,
            UntaggedCountByModel: new Dictionary<long, int>
            {
                [AutoTagElementKey.HostLinkInstanceId] = 10,
                [501] = 12,
                [502] = 8
            });

        Assert.Equal(10, row.CountForModels([AutoTagElementKey.HostLinkInstanceId]));
        Assert.Equal(22, row.CountForModels([AutoTagElementKey.HostLinkInstanceId, 501]));
        Assert.Equal(20, row.CountForModels([501, 502]));
        Assert.Equal(0, row.CountForModels(Array.Empty<long>()));
    }

    [Fact]
    public void SummaryFormatter_DetectsBlankAndPartlyBlankSeparatelyAndFormatsAllSections()
    {
        Assert.Equal(AutoTagTextStatus.Blank, AutoTagSummaryFormatter.ClassifyTagText(null));
        Assert.Equal(AutoTagTextStatus.Blank, AutoTagSummaryFormatter.ClassifyTagText("   "));
        Assert.Equal(AutoTagTextStatus.Blank, AutoTagSummaryFormatter.ClassifyTagText("?"));
        Assert.Equal(AutoTagTextStatus.Blank, AutoTagSummaryFormatter.ClassifyTagText("? / ?"));
        Assert.Equal(AutoTagTextStatus.PartlyBlank, AutoTagSummaryFormatter.ClassifyTagText("600x400 / ?"));
        Assert.Equal(AutoTagTextStatus.PartlyBlank, AutoTagSummaryFormatter.ClassifyTagText("AHU-01 (? L/s)"));
        Assert.Equal(AutoTagTextStatus.Filled, AutoTagSummaryFormatter.ClassifyTagText("600x400"));
        Assert.Equal(AutoTagTextStatus.Filled, AutoTagSummaryFormatter.ClassifyTagText("AHU-01"));

        Assert.True(AutoTagSummaryFormatter.IsBlankTagText("? / ?"));
        Assert.False(AutoTagSummaryFormatter.IsBlankTagText("600x400 / ?"));
        Assert.True(AutoTagSummaryFormatter.IsPartlyBlankTagText("600x400 / ?"));

        var summary = new AutoTagRunSummary(
            ViewName: "Level 1 Mechanical",
            AddedByCategory: new Dictionary<AutoTagCategory, int>
            {
                [AutoTagCategory.Ducts] = 12,
                [AutoTagCategory.AirTerminals] = 8
            },
            SkippedByReason: new Dictionary<AutoTagSkipReason, int>
            {
                [AutoTagSkipReason.AlreadyTagged] = 5,
                [AutoTagSkipReason.Short] = 3,
                [AutoTagSkipReason.Vertical] = 2,
                [AutoTagSkipReason.SameRun] = 7
            },
            BlankByCategory: new Dictionary<AutoTagCategory, int>
            {
                [AutoTagCategory.AirTerminals] = 2
            },
            CheckPositionCount: 1,
            FailedCount: 0,
            Warnings: [],
            PartlyBlankByCategory: new Dictionary<AutoTagCategory, int>
            {
                [AutoTagCategory.Ducts] = 3
            });

        var text = AutoTagSummaryFormatter.Format(summary);

        Assert.Contains("Tags added: 20", text);
        Assert.Contains("Ducts: 12", text);
        Assert.Contains("Air terminals: 8", text);
        Assert.Contains("Already tagged in this view: 5", text);
        Assert.Contains("Too short for a tag: 3", text);
        Assert.Contains("Vertical or end-on in this view: 2", text);
        Assert.Contains("Same duct/pipe run (already covered): 7", text);
        Assert.Contains("Tags with blank text: 2", text);
        Assert.Contains("Tags partly blank (contains '?'): 3", text);
        Assert.Contains("Mark / Type Mark / Flow", text);
        Assert.Contains("Check position: 1", text);
        Assert.Contains("Press Ctrl+Z to undo.", text);
    }
}
