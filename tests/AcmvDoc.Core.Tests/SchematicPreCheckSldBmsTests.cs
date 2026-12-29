using AcmvDoc.Core.Config;
using AcmvDoc.Core.Schematic;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class SchematicPreCheckSldBmsTests
{
    private static MepModelElementSnapshot MakeSnapshot(
        long id,
        string bic,
        string cat,
        SchematicElementRole role,
        MepMedium medium,
        string? mark,
        string? sysName,
        string? levelName = "L01",
        string? sizeDisplay = "100 mm",
        string? flowDisplay = "10.0 L/s",
        double? flowNumeric = 10.0,
        string? familyAndType = null,
        params (long? TargetId, bool IsConnected, MepConnectorDirection Dir, double? FlowNum)[] conns)
    {
        var list = new List<MepConnectorSnapshot>();
        for (var i = 0; i < conns.Length; i++)
        {
            var c = conns[i];
            list.Add(new MepConnectorSnapshot(
                ConnectorId: i + 1,
                OwnerElementId: id,
                Medium: medium,
                IsConnected: c.IsConnected,
                ConnectedElementIds: c.IsConnected && c.TargetId.HasValue ? [c.TargetId.Value] : Array.Empty<long>(),
                XMm: id * 100.0,
                YMm: 0,
                ZMm: 0,
                SizeDisplay: sizeDisplay,
                FlowDisplay: c.FlowNum.HasValue ? $"{c.FlowNum.Value:0.0} L/s" : flowDisplay,
                FlowNumeric: c.FlowNum ?? flowNumeric,
                SystemName: sysName,
                SystemAbbreviation: sysName,
                SystemClassification: "Hydronic Supply")
            {
                Direction = c.Dir
            });
        }

        return new MepModelElementSnapshot(
            ElementId: id,
            CategoryName: cat,
            BuiltInCategoryName: bic,
            FamilyAndType: familyAndType ?? cat,
            PartTypeName: null,
            Mark: mark,
            Medium: medium,
            ElementRole: role,
            SystemName: sysName,
            SystemAbbreviation: sysName,
            SystemClassification: "Hydronic Supply",
            LevelName: levelName,
            LevelElevationMm: levelName is null ? null : 0,
            SizeDisplay: sizeDisplay,
            FlowDisplay: flowDisplay,
            FlowNumeric: flowNumeric,
            FlowUnitLabel: "L/s",
            SlopeDisplay: null,
            XMm: id * 100.0,
            YMm: 0,
            ZMm: 0,
            StartZMm: 0,
            EndZMm: 0,
            Connectors: list);
    }

    [Fact]
    public void PreCheck_EmptySelection_ReturnsEmptySelectionError()
    {
        var graph = SchematicGraphBuilder.Build(Array.Empty<MepModelElementSnapshot>());
        var report = SchematicModelChecker.CheckMepNetwork(Array.Empty<MepModelElementSnapshot>(), graph);

        Assert.True(report.HasErrors);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Error && f.Code == SchematicCheckCode.EmptySelection);
    }

    [Fact]
    public void PreCheck_DetectsAllRequiredErrors_Unconnected_Disconnected_MissingSource()
    {
        // Two disconnected pipe fragments, one with an unconnected connector, and NO equipment/source at all!
        var elements = new List<MepModelElementSnapshot>
        {
            MakeSnapshot(10, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping, null, "CHWS-1",
                conns: [(11, true, MepConnectorDirection.Out, 10), (null, false, MepConnectorDirection.In, 10)]),
            MakeSnapshot(11, "OST_PipeAccessory", "Pipe Accessories", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping, "V-1", "CHWS-1",
                familyAndType: "Gate Valve",
                conns: [(10, true, MepConnectorDirection.In, 10)]),
            // Disconnected second segment on the same system CHWS-1
            MakeSnapshot(20, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping, null, "CHWS-1",
                conns: [(21, true, MepConnectorDirection.Out, 5)]),
            MakeSnapshot(21, "OST_PipeAccessory", "Pipe Accessories", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping, "V-2", "CHWS-1",
                familyAndType: "Gate Valve",
                conns: [(20, true, MepConnectorDirection.In, 5)])
        };

        var graph = SchematicGraphBuilder.Build(elements);
        var report = SchematicModelChecker.CheckMepNetwork(elements, graph);

        Assert.True(report.HasErrors);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Error && f.Code == SchematicCheckCode.UnconnectedConnector && f.ElementId == 10);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Error && f.Code == SchematicCheckCode.DisconnectedSystem && f.ElementId == 20);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Error && f.Code == SchematicCheckCode.MissingSourceEquipment);

        // Draw anyway marks INCOMPLETE - see check report on layout
        var layout = SchematicLayoutEngine.ComputeLayout(
            graph,
            options: new SchematicLayoutOptions(
                MarkIncomplete: true,
                BrokenElementIds: report.GetErrorElementIds()));

        Assert.Contains(layout.Texts, t => t.Text.Contains(SchematicClassifier.IncompleteBannerText));
        Assert.Contains(layout.Lines, l => l.StyleKey == SchematicClassifier.StyleKeyAlert);
    }

    [Fact]
    public void PreCheck_DetectsAllRequiredWarnings_MissingMarkSizeFlowLevel_DuplicateMark_Direction_FlowBalance()
    {
        var cfg = AcmvDocConfigDefaults.CreateDefault();
        cfg.Schematic.FlowBalanceTolerancePercent = 5.0;

        // Pump(1, missing Mark & missing Level) -> Out connected to Pipe(2, Out -> direction conflict! missing Size & Flow) -> Tee(3, In=20 vs Out=10 -> 50% balance mismatch!) -> Duplicate-mark AHUs(4, 5)
        var elements = new List<MepModelElementSnapshot>
        {
            MakeSnapshot(1, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: null, sysName: "CHWS-1", levelName: null, flowDisplay: null, flowNumeric: null, familyAndType: "Pump",
                conns: [(2, true, MepConnectorDirection.Out, 20)]),
            MakeSnapshot(2, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, sysName: "CHWS-1", levelName: "L01", sizeDisplay: null, flowDisplay: null, flowNumeric: null,
                conns: [(1, true, MepConnectorDirection.Out, 20), (3, true, MepConnectorDirection.Out, 20)]),
            MakeSnapshot(3, "OST_PipeFitting", "Pipe Fittings", SchematicElementRole.Fitting, MepMedium.Piping,
                mark: null, sysName: "CHWS-1", levelName: "L01",
                conns: [
                    (2, true, MepConnectorDirection.In, 20),
                    (4, true, MepConnectorDirection.Out, 5),
                    (5, true, MepConnectorDirection.Out, 5)
                ]),
            MakeSnapshot(4, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "AHU-DUP", sysName: "CHWS-1", levelName: "L01", flowDisplay: "5.0 L/s", flowNumeric: 5, familyAndType: "AHU",
                conns: [(3, true, MepConnectorDirection.In, 5)]),
            MakeSnapshot(5, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "AHU-DUP", sysName: "CHWS-1", levelName: "L01", flowDisplay: "5.0 L/s", flowNumeric: 5, familyAndType: "AHU",
                conns: [(3, true, MepConnectorDirection.In, 5)])
        };

        var graph = SchematicGraphBuilder.Build(elements, config: cfg);
        var report = SchematicModelChecker.CheckMepNetwork(elements, graph, cfg);

        Assert.False(report.HasErrors);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Warning && f.Code == SchematicCheckCode.MissingMark && f.ElementId == 1);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Warning && f.Code == SchematicCheckCode.MissingLevel && f.ElementId == 1);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Warning && f.Code == SchematicCheckCode.MissingSize && f.ElementId == 2);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Warning && f.Code == SchematicCheckCode.MissingFlow && f.ElementId == 2);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Warning && f.Code == SchematicCheckCode.DuplicateMark && f.ElementId == 4);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Warning && f.Code == SchematicCheckCode.DuplicateMark && f.ElementId == 5);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Warning && f.Code == SchematicCheckCode.FlowDirectionMismatch);
        Assert.Contains(report.Findings, f => f.Severity == SchematicCheckSeverity.Warning && f.Code == SchematicCheckCode.FlowBalanceMismatch && f.ElementId == 3);

        var csv = SchematicModelChecker.BuildCheckCsv(report);
        Assert.Contains("Severity,Code,ElementId,Category,FamilyAndType,Mark,Level,SystemName,Details", csv);
        Assert.Contains("Warning,DuplicateMark,4", csv);
    }

    [Fact]
    public void ReplacementRequiresConfirmationForUnknownAndDifferentTypes()
    {
        Assert.True(SchematicModelChecker.RequiresReplacementConfirmation(null, "BMS"));
        Assert.True(SchematicModelChecker.RequiresReplacementConfirmation("MEP", "BMS"));
        Assert.False(SchematicModelChecker.RequiresReplacementConfirmation("MEP", "MEP"));
    }

    [Fact]
    public void PostDrawVerification_MatchesGroupedCountsAndDetectsMissingNodes()
    {
        // AHU(1) connected to 3 identical diffusers -> grouped into "SAD x 3" (1 AHU + 3 grouped diffusers = 4 items across 2 nodes)
        var elements = new List<MepModelElementSnapshot>
        {
            MakeSnapshot(1, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: "AHU-1", sysName: "SA-1", familyAndType: "AHU",
                conns: [(2, true, MepConnectorDirection.Out, 10), (3, true, MepConnectorDirection.Out, 10), (4, true, MepConnectorDirection.Out, 10)]),
            MakeSnapshot(2, "OST_DuctTerminal", "Air Terminals", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: "SAD-01", sysName: "SA-1", familyAndType: "Diffuser", conns: [(1, true, MepConnectorDirection.In, 10)]),
            MakeSnapshot(3, "OST_DuctTerminal", "Air Terminals", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: "SAD-02", sysName: "SA-1", familyAndType: "Diffuser", conns: [(1, true, MepConnectorDirection.In, 10)]),
            MakeSnapshot(4, "OST_DuctTerminal", "Air Terminals", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: "SAD-03", sysName: "SA-1", familyAndType: "Diffuser", conns: [(1, true, MepConnectorDirection.In, 10)])
        };

        var graph = SchematicGraphBuilder.Build(elements, options: new SchematicGraphOptions(GroupRepeatedTerminals: true));
        var layout = SchematicLayoutEngine.ComputeLayout(graph);

        var ok = SchematicModelChecker.VerifyPostDrawCounts(graph, layout);
        Assert.True(ok.IsMatch);
        Assert.Equal(4, ok.GraphEquipmentAndTerminalCount);
        Assert.Equal(4, ok.DrawnEquipmentAndTerminalCount);
        Assert.Equal(2, ok.GraphNodeCount);

        var noText = SchematicModelChecker.VerifyPostDrawCounts(graph, layout, createdTextNotes: 0);
        Assert.False(noText.IsMatch);
        Assert.Contains("text notes or tags", noText.Summary);
        Assert.DoesNotContain("Verified", noText.Summary);

        // Simulate missing one node during Revit rendering -> must report mismatch!
        var partialRendered = new[] { layout.PlacedNodes[0].Node.NodeId };
        var mismatch = SchematicModelChecker.VerifyPostDrawCounts(graph, layout, partialRendered);
        Assert.False(mismatch.IsMatch);
        Assert.NotEmpty(mismatch.MissingNodeIds);
    }

    [Fact]
    public void ElectricalSld_ThreeTierPanelHierarchy_GroupsLoadsByCircuitAndNeverGuessesMissingRatings()
    {
        // MSB(100) -> SMSB-1(200) -> DB-L01(300) -> Circuit 3 with 8 Lighting Fixtures
        var panels = new List<ElectricalPanelSnapshot>
        {
            new(100, "MSB-01", "Electrical Equipment", "Main Switchboard", "L01", 0, "400 V", "450 kVA", 0),
            new(200, "SMSB-01", "Electrical Equipment", "Sub-Main Switchboard", "L01", 0, "400 V", "180 kVA", 1000),
            new(300, "DB-L01", "Electrical Equipment", "Distribution Board", "L01", 0, "400 V", "45 kVA", 2000)
        };

        var lightingLoads = Enumerable.Range(1, 8)
            .Select(i => new ElectricalLoadSnapshot(400 + i, $"LT-{i:00}", "Lighting Fixtures", "LED Panel", "L01", 0, "0.2 kVA", i * 500))
            .ToList();

        var circuits = new List<ElectricalCircuitSnapshot>
        {
            new(1001, "F1", 100, "400 A", "4x185 mm²", "400 V", "3P", "180 kVA", [200], Array.Empty<ElectricalLoadSnapshot>()),
            // Second feeder intentionally omits rating and wire size -> must print TBC, never calculate!
            new(1002, "F2", 200, null, null, "400 V", "3P", "45 kVA", [300], Array.Empty<ElectricalLoadSnapshot>()),
            new(1003, "L1", 300, "10 A", "2.5 mm²", "230 V", "1P", "1.6 kVA", Array.Empty<long>(), lightingLoads)
        };

        var result = ElectricalSldBuilder.Build(panels, circuits);
        var layout = SchematicLayoutEngine.ComputeLayout(
            result.Graph,
            title: "ELECTRICAL SLD",
            options: new SchematicLayoutOptions(CoordinationDisclaimer: SchematicClassifier.CoordinationDisclaimerText));

        Assert.False(result.PreCheck.HasErrors);
        // 4 tiers: MSB (top), SMSB, DB, Final Loads (bottom)
        Assert.Equal(4, result.Graph.Levels.Count);
        Assert.Equal("Final Loads", result.Graph.Levels[0].LevelName);
        Assert.Equal("Tier 3 - Distribution Board (DB)", result.Graph.Levels[1].LevelName);
        Assert.Equal("Tier 2 - Sub-Main Switchboard (SMSB)", result.Graph.Levels[2].LevelName);
        Assert.Equal("Tier 1 - Main Switchboard (MSB)", result.Graph.Levels[3].LevelName);

        // Circuit L1 grouped 8 lighting loads into 1 node with GroupedCount == 8
        var loadNode = Assert.Single(result.Graph.Nodes, n => n.SymbolKind == SchematicSymbolKind.ElectricalLoad);
        Assert.Equal(8, loadNode.GroupedCount);
        Assert.Contains("x 8", loadNode.Mark);

        // Missing rating & wire size strictly rendered as TBC
        Assert.Contains(layout.Texts, t => t.Text.Contains("Rating:TBC") && t.Text.Contains("Wire:TBC"));
        // Mandatory coordination disclaimer present on drawing
        Assert.Contains(layout.Texts, t => t.Text == SchematicClassifier.CoordinationDisclaimerText);

        // Post-draw check counts 3 panels + 8 grouped loads = 11 items
        var post = SchematicModelChecker.VerifyPostDrawCounts(result.Graph, layout);
        Assert.True(post.IsMatch);
        Assert.Equal(11, post.GraphEquipmentAndTerminalCount);
    }

    [Fact]
    public void ElectricalSld_PanelLoop_TerminatesCleanlyAndFlagsPanelCycleError()
    {
        // Cyclic loop: MSB(1) -> SMSB(2) -> DB(3) -> MSB(1)
        var panels = new List<ElectricalPanelSnapshot>
        {
            new(1, "MSB-1", "Electrical Equipment", "MSB", "L01", 0, "400 V", "100 kVA", 0),
            new(2, "SMSB-1", "Electrical Equipment", "SMSB", "L01", 0, "400 V", "50 kVA", 1000),
            new(3, "DB-1", "Electrical Equipment", "DB", "L01", 0, "400 V", "20 kVA", 2000)
        };

        var circuits = new List<ElectricalCircuitSnapshot>
        {
            new(10, "1", 1, "200 A", "95 mm²", "400 V", "3P", "50 kVA", [2], Array.Empty<ElectricalLoadSnapshot>()),
            new(11, "2", 2, "100 A", "35 mm²", "400 V", "3P", "20 kVA", [3], Array.Empty<ElectricalLoadSnapshot>()),
            new(12, "3", 3, "63 A", "16 mm²", "400 V", "3P", "10 kVA", [1], Array.Empty<ElectricalLoadSnapshot>())
        };

        var result = ElectricalSldBuilder.Build(panels, circuits);

        Assert.True(result.PreCheck.HasErrors);
        Assert.Contains(result.PreCheck.Findings, f => f.Severity == SchematicCheckSeverity.Error && f.Code == SchematicCheckCode.PanelCycle);
        Assert.Equal(3, result.Graph.Nodes.Count);
    }

    [Fact]
    public void BmsSchematic_TemplateValidCsvAndInvalidOrUnknownEquipmentErrors()
    {
        var equipment = new List<BmsEquipmentItem>
        {
            new(501, "AHU-01", "Mechanical Equipment", "AHU", "L01", 0),
            new(502, "CHWP-01", "Mechanical Equipment", "Chilled Water Pump", "B1", 1000)
        };

        // 1. Auto-generated template includes selected equipment tags
        var templateCsv = BmsSchematicBuilder.BuildPointsTemplateCsv(equipment);
        Assert.Contains("ControllerTag,EquipmentTag,PointType,PointName,Description", templateCsv);
        Assert.Contains("AHU-01", templateCsv);
        Assert.Contains("CHWP-01", templateCsv);

        // 2. Valid user-filled CSV + model control circuit -> Controller -> Equipment -> Points (no invented points!)
        var validCsv = """
            ControllerTag,EquipmentTag,PointType,PointName,Description
            DDC-01,AHU-01,AI,Supply Air Temp,Duct sensor
            DDC-01,AHU-01,DI,Fan Run Status,Current switch
            DDC-01,AHU-01,DO,Fan Start/Stop,Relay
            DDC-01,CHWP-01,AO,VSD Speed,0-10V
            """;

        var parsedOk = BmsSchematicBuilder.ParsePointsCsv(validCsv);
        Assert.Empty(parsedOk.Errors);
        Assert.Equal(4, parsedOk.Points.Count);

        var buildOk = BmsSchematicBuilder.Build(Array.Empty<BmsControlCircuitSnapshot>(), equipment, parsedOk);
        Assert.False(buildOk.PreCheck.HasErrors);
        Assert.Contains(buildOk.Graph.Nodes, n => n.SymbolKind == SchematicSymbolKind.Controller && n.Mark == "DDC-01");
        Assert.Contains(buildOk.Graph.Nodes, n => n.Mark == "AHU-01");
        Assert.Contains(buildOk.Graph.Nodes, n => n.SymbolKind == SchematicSymbolKind.BmsPoint && n.Mark == "AHU-01 AI x 1");
        Assert.Contains(buildOk.Graph.Nodes, n => n.SymbolKind == SchematicSymbolKind.BmsPoint && n.Mark == "CHWP-01 AO x 1");
        // Strictly 4 points total (never fabricates extra points!)
        Assert.Equal(4, buildOk.Graph.Nodes.Where(n => n.SymbolKind == SchematicSymbolKind.BmsPoint).Sum(n => n.GroupedCount));

        var bmsLayout = SchematicLayoutEngine.ComputeLayout(
            buildOk.Graph,
            title: "BMS SCHEMATIC",
            options: new SchematicLayoutOptions(CoordinationDisclaimer: SchematicClassifier.CoordinationDisclaimerText));
        Assert.Contains(bmsLayout.Texts, t => t.Text == SchematicClassifier.CoordinationDisclaimerText);

        // 3. Invalid CSV (bad point type + unknown equipment tag)
        var badCsv = """
            ControllerTag,EquipmentTag,PointType,PointName,Description
            DDC-01,AHU-01,INVALID_TYPE,Bad Point,Should error
            DDC-01,UNKNOWN-EQ-99,DI,Status,Not in model
            """;

        var parsedBad = BmsSchematicBuilder.ParsePointsCsv(badCsv);
        Assert.Contains(parsedBad.Errors, e => e.Code == SchematicCheckCode.InvalidBmsCsv);

        var buildBad = BmsSchematicBuilder.Build(Array.Empty<BmsControlCircuitSnapshot>(), equipment, parsedBad);
        Assert.True(buildBad.PreCheck.HasErrors);
        Assert.Contains(buildBad.PreCheck.Findings, f => f.Code == SchematicCheckCode.InvalidBmsCsv);
        Assert.Contains(buildBad.PreCheck.Findings, f => f.Code == SchematicCheckCode.UnknownBmsEquipment && f.Mark == "UNKNOWN-EQ-99");
        // Unknown equipment point must NOT be fabricated into the graph
        Assert.DoesNotContain(buildBad.Graph.Nodes, n => n.Mark.Contains("UNKNOWN-EQ-99"));
    }
}
