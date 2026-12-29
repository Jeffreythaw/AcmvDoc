using AcmvDoc.Core.Config;
using AcmvDoc.Core.Models;
using AcmvDoc.Core.Schematic;
using AcmvDoc.Core.Standards;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class SchematicTests
{
    private static MepModelElementSnapshot MakeElement(
        long id,
        string builtInCategory,
        string categoryName,
        SchematicElementRole role,
        MepMedium medium,
        string? mark,
        string? systemName,
        string? systemAbbr = null,
        string? systemClass = null,
        string? levelName = "L01",
        double? levelElevMm = 0,
        string? sizeDisplay = null,
        string? flowDisplay = null,
        double? flowNumeric = null,
        string? flowUnit = null,
        string? slopeDisplay = null,
        string? familyAndType = null,
        string? partTypeName = null,
        double xMm = 0,
        double yMm = 0,
        double zMm = 0,
        double? startZMm = null,
        double? endZMm = null,
        double horizontalLengthMm = 2000,
        params (long? TargetId, bool IsConnected, string? ConnSize, string? ConnFlow, double? ConnFlowNum)[] connections)
    {
        var connectors = new List<MepConnectorSnapshot>();
        for (var i = 0; i < connections.Length; i++)
        {
            var c = connections[i];
            connectors.Add(new MepConnectorSnapshot(
                ConnectorId: i + 1,
                OwnerElementId: id,
                Medium: medium,
                IsConnected: c.IsConnected,
                ConnectedElementIds: c.IsConnected && c.TargetId.HasValue ? [c.TargetId.Value] : Array.Empty<long>(),
                XMm: xMm,
                YMm: yMm,
                ZMm: zMm,
                SizeDisplay: c.ConnSize ?? sizeDisplay,
                FlowDisplay: c.ConnFlow ?? flowDisplay,
                FlowNumeric: c.ConnFlowNum ?? flowNumeric,
                SystemName: systemName,
                SystemAbbreviation: systemAbbr,
                SystemClassification: systemClass));
        }

        return new MepModelElementSnapshot(
            ElementId: id,
            CategoryName: categoryName,
            BuiltInCategoryName: builtInCategory,
            FamilyAndType: familyAndType ?? categoryName,
            PartTypeName: partTypeName,
            Mark: mark,
            Medium: medium,
            ElementRole: role,
            SystemName: systemName,
            SystemAbbreviation: systemAbbr,
            SystemClassification: systemClass,
            LevelName: levelName,
            LevelElevationMm: levelElevMm,
            SizeDisplay: sizeDisplay,
            FlowDisplay: flowDisplay,
            FlowNumeric: flowNumeric,
            FlowUnitLabel: flowUnit,
            SlopeDisplay: slopeDisplay,
            XMm: xMm,
            YMm: yMm,
            ZMm: zMm,
            StartZMm: startZMm ?? zMm,
            EndZMm: endZMm ?? zMm,
            Connectors: connectors)
        {
            HorizontalLengthMm = horizontalLengthMm
        };
    }

    [Fact]
    public void EmptySystem_ProducesEmptyGraphAndLayoutWithoutThrowing()
    {
        var graph = SchematicGraphBuilder.Build(Array.Empty<MepModelElementSnapshot>());
        var layout = SchematicLayoutEngine.ComputeLayout(graph);

        Assert.True(graph.IsEmpty);
        Assert.Empty(graph.Nodes);
        Assert.Empty(graph.Edges);
        Assert.Empty(graph.Levels);
        Assert.Empty(graph.Diagnostics);

        Assert.True(layout.IsEmpty);
        Assert.Empty(layout.PlacedNodes);
        Assert.Equal(0, layout.TotalWidthMm);
    }

    [Fact]
    public void DuctTree_FormatsRectangularAndRoundDuctsWithAirflowAndContractsFittings()
    {
        // AHU-1(1) -> Rect Duct(10, 600x400 mm, 1200 L/s) -> Elbow(11) -> Rect Duct(12) -> Damper(2) -> Round Duct(13, Ø250 mm, 350 L/s) -> Diffuser(3)
        var elements = new List<MepModelElementSnapshot>
        {
            MakeElement(1, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: "AHU-1", systemName: "SA-01", systemAbbr: "SA", systemClass: "Supply Air",
                familyAndType: "AHU: Floor Mounted", flowDisplay: "1200 L/s", flowNumeric: 1200, flowUnit: "L/s", xMm: 0,
                connections: [(10, true, "600x400 mm", "1200 L/s", 1200)]),
            MakeElement(10, "OST_DuctCurves", "Ducts", SchematicElementRole.Conduit, MepMedium.Ductwork,
                mark: null, systemName: "SA-01", systemAbbr: "SA", systemClass: "Supply Air",
                sizeDisplay: "600x400 mm", flowDisplay: "1200 L/s", flowNumeric: 1200, flowUnit: "L/s", xMm: 1000,
                connections: [(1, true, null, null, null), (11, true, null, null, null)]),
            MakeElement(11, "OST_DuctFitting", "Duct Fittings", SchematicElementRole.Fitting, MepMedium.Ductwork,
                mark: null, systemName: "SA-01", systemAbbr: "SA", systemClass: "Supply Air", xMm: 1500,
                connections: [(10, true, null, null, null), (12, true, null, null, null)]),
            MakeElement(12, "OST_DuctCurves", "Ducts", SchematicElementRole.Conduit, MepMedium.Ductwork,
                mark: null, systemName: "SA-01", systemAbbr: "SA", systemClass: "Supply Air",
                sizeDisplay: "600x400 mm", flowDisplay: "1200 L/s", flowNumeric: 1200, flowUnit: "L/s", xMm: 2000,
                connections: [(11, true, null, null, null), (2, true, null, null, null)]),
            MakeElement(2, "OST_DuctAccessory", "Duct Accessories", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: "VCD-1", systemName: "SA-01", systemAbbr: "SA", systemClass: "Supply Air",
                familyAndType: "Volume Control Damper", partTypeName: "Damper", xMm: 3000,
                connections: [(12, true, null, null, null), (13, true, null, null, null)]),
            MakeElement(13, "OST_DuctCurves", "Ducts", SchematicElementRole.Conduit, MepMedium.Ductwork,
                mark: null, systemName: "SA-01", systemAbbr: "SA", systemClass: "Supply Air",
                sizeDisplay: "Ø250 mm", flowDisplay: "350 L/s", flowNumeric: 350, flowUnit: "L/s", xMm: 4000,
                connections: [(2, true, null, null, null), (3, true, null, null, null)]),
            MakeElement(3, "OST_DuctTerminal", "Air Terminals", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: "SAD-01", systemName: "SA-01", systemAbbr: "SA", systemClass: "Supply Air",
                familyAndType: "Supply Diffuser", partTypeName: "AirTerminal", flowDisplay: "350 L/s", flowNumeric: 350, flowUnit: "L/s", xMm: 5000,
                connections: [(13, true, null, null, null)])
        };

        var graph = SchematicGraphBuilder.Build(elements, config: AcmvDocConfigDefaults.CreateDefault());
        var layout = SchematicLayoutEngine.ComputeLayout(graph, AcmvDocConfigDefaults.CreateDefault());

        // Elbow 11 contracted into AHU -> Damper edge
        Assert.Equal(3, graph.Nodes.Count);
        Assert.Contains(graph.Nodes, n => n.Mark == "AHU-1" && n.SymbolKind == SchematicSymbolKind.Equipment);
        Assert.Contains(graph.Nodes, n => n.Mark == "VCD-1" && n.SymbolKind == SchematicSymbolKind.Damper);
        Assert.Contains(graph.Nodes, n => n.Mark == "SAD-01" && n.SymbolKind == SchematicSymbolKind.AirTerminal);
        Assert.Equal(2, graph.Edges.Count);
        Assert.Contains(layout.Texts, t => t.Text.Contains("600x400 mm") && t.Text.Contains("1200 L/s"));
        Assert.Contains(layout.Texts, t => t.Text.Contains("Ø250 mm") && t.Text.Contains("350 L/s"));
    }

    [Fact]
    public void PipeLoopAndSupplyReturnTogether_TerminatesCleanlyAndSeparatesLanesAndRisers()
    {
        // Multi-level CHWS + CHWR loop:
        // B1: Chiller(1) -> Pump(2) -> CHWS riser pipe(20) -> L01 AHU-1(3) -> CHWR riser pipe(21) -> Valve(4) -> Chiller(1)
        var elements = new List<MepModelElementSnapshot>
        {
            MakeElement(1, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "CH-1", systemName: "CHWS-1", systemAbbr: "CHWS", systemClass: "Hydronic Supply",
                levelName: "B1", levelElevMm: -4000, familyAndType: "Water-Cooled Chiller", flowDisplay: "45.0 L/s", flowNumeric: 45, xMm: 0, zMm: -4000,
                connections: [(10, true, "150 mm", "45.0 L/s", 45), (22, true, "150 mm", "45.0 L/s", 45)]),
            MakeElement(10, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: "CHWS-1", systemAbbr: "CHWS", systemClass: "Hydronic Supply",
                levelName: "B1", levelElevMm: -4000, sizeDisplay: "150 mm", flowDisplay: "45.0 L/s", flowNumeric: 45, xMm: 1000, zMm: -4000,
                connections: [(1, true, null, null, null), (2, true, null, null, null)]),
            MakeElement(2, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "CHWP-1", systemName: "CHWS-1", systemAbbr: "CHWS", systemClass: "Hydronic Supply",
                levelName: "B1", levelElevMm: -4000, familyAndType: "End Suction Pump", partTypeName: "Pump", flowDisplay: "45.0 L/s", flowNumeric: 45, xMm: 2000, zMm: -4000,
                connections: [(10, true, null, null, null), (20, true, null, null, null)]),
            MakeElement(20, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: "CHWS-1", systemAbbr: "CHWS", systemClass: "Hydronic Supply",
                levelName: "B1", levelElevMm: -4000, sizeDisplay: "150 mm", flowDisplay: "45.0 L/s", flowNumeric: 45,
                xMm: 2500, zMm: -2000, startZMm: -4000, endZMm: 4000, horizontalLengthMm: 0,
                connections: [(2, true, null, null, null), (3, true, null, null, null)]),
            MakeElement(3, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "AHU-L01", systemName: "CHWS-1", systemAbbr: "CHWS", systemClass: "Hydronic Supply",
                levelName: "L01", levelElevMm: 4000, familyAndType: "AHU", flowDisplay: "45.0 L/s", flowNumeric: 45, xMm: 4000, zMm: 4000,
                connections: [(20, true, null, null, null), (21, true, null, null, null)]),
            MakeElement(21, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: "CHWR-1", systemAbbr: "CHWR", systemClass: "Hydronic Return",
                levelName: "L01", levelElevMm: 4000, sizeDisplay: "150 mm", flowDisplay: "45.0 L/s", flowNumeric: 45,
                xMm: 3000, zMm: 0, startZMm: 4000, endZMm: -4000, horizontalLengthMm: 0,
                connections: [(3, true, null, null, null), (4, true, null, null, null)]),
            MakeElement(4, "OST_PipeAccessory", "Pipe Accessories", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "BFV-1", systemName: "CHWR-1", systemAbbr: "CHWR", systemClass: "Hydronic Return",
                levelName: "B1", levelElevMm: -4000, familyAndType: "Butterfly Valve", partTypeName: "Valve", xMm: 3000, zMm: -4000,
                connections: [(21, true, null, null, null), (22, true, null, null, null)]),
            MakeElement(22, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: "CHWR-1", systemAbbr: "CHWR", systemClass: "Hydronic Return",
                levelName: "B1", levelElevMm: -4000, sizeDisplay: "150 mm", flowDisplay: "45.0 L/s", flowNumeric: 45, xMm: 1500, zMm: -4000,
                connections: [(4, true, null, null, null), (1, true, null, null, null)])
        };

        var cfg = AcmvDocConfigDefaults.CreateDefault();
        var graph = SchematicGraphBuilder.Build(elements, config: cfg);
        var layout = SchematicLayoutEngine.ComputeLayout(graph, cfg);

        Assert.Equal(4, graph.Nodes.Count);
        Assert.Equal(4, graph.Edges.Count);
        Assert.Equal(2, graph.Levels.Count);
        Assert.Equal("B1", graph.Levels[0].LevelName);
        Assert.Equal("L01", graph.Levels[1].LevelName);
        Assert.Empty(graph.Diagnostics);

        // Both CHWS-1 and CHWR-1 drawn together with distinct riser X columns and legend entries
        Assert.Equal(2, layout.LegendStyles.Count);
        var chwsRisers = layout.Lines.Where(l => l.StyleKey == "CHWS-1" && Math.Abs(l.Start.XMm - l.End.XMm) < 0.01 && Math.Abs(l.End.YMm - l.Start.YMm) > 30).ToList();
        var chwrRisers = layout.Lines.Where(l => l.StyleKey == "CHWR-1" && Math.Abs(l.Start.XMm - l.End.XMm) < 0.01 && Math.Abs(l.End.YMm - l.Start.YMm) > 30).ToList();
        Assert.NotEmpty(chwsRisers);
        Assert.NotEmpty(chwrRisers);
        Assert.NotEqual(chwsRisers[0].Start.XMm, chwrRisers[0].Start.XMm);
    }

    [Fact]
    public void DrainPipeWithSlope_DisplaysSlopeInProjectUnitsAndTbcWhenMissing()
    {
        var elements = new List<MepModelElementSnapshot>
        {
            MakeElement(1, "OST_PlumbingFixtures", "Plumbing Fixtures", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "WC-1", systemName: "SAN-01", systemAbbr: "SAN", systemClass: "Sanitary",
                familyAndType: "Water Closet", xMm: 0,
                connections: [(10, true, "100 mm", "2.0 L/s", 2.0)]),
            MakeElement(10, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: "SAN-01", systemAbbr: "SAN", systemClass: "Sanitary",
                sizeDisplay: "100 mm", flowDisplay: "2.0 L/s", flowNumeric: 2.0, slopeDisplay: "1:100", xMm: 1000,
                connections: [(1, true, null, null, null), (2, true, null, null, null)]),
            MakeElement(2, "OST_PipeAccessory", "Pipe Accessories", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "FT-1", systemName: "SAN-01", systemAbbr: "SAN", systemClass: "Sanitary",
                familyAndType: "Floor Trap", xMm: 2000,
                connections: [(10, true, null, null, null), (11, true, null, null, null)]),
            // Second drain pipe missing slope -> should print Slope:TBC
            MakeElement(11, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: "SAN-01", systemAbbr: "SAN", systemClass: "Sanitary",
                sizeDisplay: "100 mm", flowDisplay: "2.0 L/s", flowNumeric: 2.0, slopeDisplay: null, xMm: 3000,
                connections: [(2, true, null, null, null), (3, true, null, null, null)]),
            MakeElement(3, "OST_PlumbingFixtures", "Plumbing Fixtures", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "MH-1", systemName: "SAN-01", systemAbbr: "SAN", systemClass: "Sanitary",
                familyAndType: "Manhole", xMm: 4000,
                connections: [(11, true, null, null, null)])
        };

        var graph = SchematicGraphBuilder.Build(elements);
        var layout = SchematicLayoutEngine.ComputeLayout(graph);

        Assert.All(graph.Edges, e => Assert.True(e.IsDrainSystem));
        Assert.Contains(layout.Texts, t => t.Text.Contains("Slope 1:100"));
        Assert.Contains(layout.Texts, t => t.Text.Contains("Slope:TBC"));
    }

    [Fact]
    public void RepeatedBranchTerminals_GroupedIntoCountWhenEnabledAndKeptSeparateWhenDisabled()
    {
        // Build a comb duct branch: AHU(1) -> Tee1(101) -> Tee2(102) -> ... -> Tee11(111),
        // with 12 Supply Diffusers SAD-01..SAD-12 (each 100 L/s) hanging off the branch!
        var elements = new List<MepModelElementSnapshot>();
        var ahuConns = new List<(long?, bool, string?, string?, double?)> { (101, true, "500x300 mm", "1200 L/s", 1200) };
        elements.Add(MakeElement(1, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
            mark: "AHU-1", systemName: "SA-L01", systemAbbr: "SA", systemClass: "Supply Air",
            familyAndType: "AHU", flowDisplay: "1200 L/s", flowNumeric: 1200, flowUnit: "L/s", xMm: 0,
            connections: ahuConns.ToArray()));

        const int totalDiffusers = 12;
        // Tees 101..111 (11 tees; last tee connects to SAD-11 and SAD-12)
        for (var i = 1; i <= totalDiffusers - 1; i++)
        {
            var teeId = 100 + i;
            var upstreamId = i == 1 ? 1L : teeId - 1;
            var sadId = 200 + i;
            var nextId = i < totalDiffusers - 1 ? teeId + 1 : 200 + totalDiffusers;

            elements.Add(MakeElement(teeId, "OST_DuctFitting", "Duct Fittings", SchematicElementRole.Fitting, MepMedium.Ductwork,
                mark: null, systemName: "SA-L01", systemAbbr: "SA", systemClass: "Supply Air", xMm: i * 1000,
                connections: [(upstreamId, true, "400x300 mm", null, null), (sadId, true, "Ø200 mm", "100 L/s", 100), (nextId, true, "400x300 mm", null, null)]));
        }

        for (var i = 1; i <= totalDiffusers; i++)
        {
            var sadId = 200 + i;
            var parentTee = i < totalDiffusers ? 100 + i : 100 + (totalDiffusers - 1);
            elements.Add(MakeElement(sadId, "OST_DuctTerminal", "Air Terminals", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: $"SAD-{i:00}", systemName: "SA-L01", systemAbbr: "SA", systemClass: "Supply Air",
                familyAndType: "Supply Diffuser", partTypeName: "AirTerminal",
                flowDisplay: "100 L/s", flowNumeric: 100, flowUnit: "L/s", xMm: i * 1000,
                connections: [(parentTee, true, "Ø200 mm", "100 L/s", 100)]));
        }

        // Default ON: collapses all 12 diffusers on the comb branch into "SAD x 12" with summed 1200.0 L/s
        var groupedGraph = SchematicGraphBuilder.Build(elements, options: new SchematicGraphOptions(GroupRepeatedTerminals: true));
        var groupedNode = Assert.Single(groupedGraph.Nodes, n => n.SymbolKind == SchematicSymbolKind.AirTerminal);
        Assert.Equal("SAD x 12", groupedNode.Mark);
        Assert.Equal(12, groupedNode.GroupedCount);
        Assert.Equal(1200.0, groupedNode.FlowNumeric);
        Assert.Equal(SchematicClassifier.TbcText, SchematicClassifier.FormatNodeFlowDisplay(
            groupedNode with { FlowDisplay = null, FlowUnitLabel = null }));

        foreach (var unit in new[] { "m³/s", null, "mixed" })
        {
            var small = elements.Select(e => e.ElementId > 200
                ? e with { FlowNumeric = 0.000125, FlowUnitLabel = unit == "mixed" && e.ElementId == 201 ? "L/s" : unit }
                : e).ToList();
            var result = SchematicGraphBuilder.Build(small, options: new SchematicGraphOptions(GroupRepeatedTerminals: true));
            var terminal = Assert.Single(result.Nodes, n => n.SymbolKind == SchematicSymbolKind.AirTerminal);
            Assert.Equal(unit == "m³/s" ? "0.0015 m³/s" : null, terminal.FlowDisplay);
            Assert.All(result.Edges.Where(e => e.ToNodeId == terminal.NodeId || e.FromNodeId == terminal.NodeId),
                edge => Assert.Equal(terminal.FlowDisplay, edge.FlowDisplay));
        }

        // Option OFF: keeps all 12 diffusers individually
        var ungroupedGraph = SchematicGraphBuilder.Build(elements, options: new SchematicGraphOptions(GroupRepeatedTerminals: false));
        Assert.Equal(12, ungroupedGraph.Nodes.Count(n => n.SymbolKind == SchematicSymbolKind.AirTerminal));
    }

    [Fact]
    public void UnknownCategory_RendersAsGenericBoxWithoutGuessing()
    {
        var elements = new List<MepModelElementSnapshot>
        {
            MakeElement(901, "OST_SpecialityEquipment", "Specialty Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "CUSTOM-01", systemName: "CW-1", systemAbbr: "CW", systemClass: "Other",
                familyAndType: "Vendor Skid Module", xMm: 0,
                connections: [(902, true, "50 mm", "1.5 L/s", 1.5)]),
            MakeElement(902, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: "CW-1", systemAbbr: "CW", systemClass: "Other",
                sizeDisplay: "50 mm", flowDisplay: "1.5 L/s", flowNumeric: 1.5, xMm: 1000,
                connections: [(901, true, null, null, null), (903, true, null, null, null)]),
            MakeElement(903, "OST_GenericModel", "Generic Models", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "PKG-02", systemName: "CW-1", systemAbbr: "CW", systemClass: "Other",
                familyAndType: "Unknown Box", xMm: 2000,
                connections: [(902, true, null, null, null)])
        };

        var graph = SchematicGraphBuilder.Build(elements);
        var layout = SchematicLayoutEngine.ComputeLayout(graph);

        Assert.All(graph.Nodes, n => Assert.Equal(SchematicSymbolKind.GenericBox, n.SymbolKind));
        Assert.Contains(layout.Texts, t => t.Text.Contains("CUSTOM-01 (BOX)"));
        Assert.Contains(layout.Texts, t => t.Text.Contains("PKG-02 (BOX)"));
    }

    [Fact]
    public void MultipleSystemsSelected_ConfigRulesFirstThenRevitSystemTypeFallback()
    {
        // Select 3 systems together:
        // 1) SA-01 (matches config SupplyAir -> RGB 0,127,255, LW 5)
        // 2) CHWS-1 (matches config ChilledWaterSupply -> RGB 0,0,255, LW 5)
        // 3) DHW-1 (not in config -> falls back to Revit MEPSystemType graphics RGB 220,100,20, LW 4)
        var descriptors = new List<MepSystemDescriptor>
        {
            new("SA-01", "SA-01", "SA", "Supply Air", MepMedium.Ductwork, new RgbColor(1, 1, 1), 1),
            new("CHWS-1", "CHWS-1", "CHWS", "Hydronic Supply", MepMedium.Piping, new RgbColor(2, 2, 2), 2),
            new("DHW-1", "DHW-1", "DHW", "Domestic Hot Water", MepMedium.Piping, new RgbColor(220, 100, 20), 4)
        };

        var elements = new List<MepModelElementSnapshot>
        {
            MakeElement(1, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: "FAN-1", systemName: "SA-01", systemAbbr: "SA", systemClass: "Supply Air", familyAndType: "Supply Fan", partTypeName: "Fan",
                levelName: "L01", levelElevMm: 0, xMm: 0, connections: [(10, true, "Ø300 mm", "500 L/s", 500)]),
            MakeElement(10, "OST_DuctCurves", "Ducts", SchematicElementRole.Conduit, MepMedium.Ductwork,
                mark: null, systemName: "SA-01", systemAbbr: "SA", systemClass: "Supply Air", levelName: "L01", levelElevMm: 0,
                sizeDisplay: "Ø300 mm", flowDisplay: "500 L/s", flowNumeric: 500, xMm: 1000,
                connections: [(1, true, null, null, null), (2, true, null, null, null)]),
            MakeElement(2, "OST_DuctTerminal", "Air Terminals", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: "SAD-1", systemName: "SA-01", systemAbbr: "SA", systemClass: "Supply Air", levelName: "L02", levelElevMm: 4000, xMm: 2000,
                connections: [(10, true, null, null, null)]),

            MakeElement(3, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "CH-1", systemName: "CHWS-1", systemAbbr: "CHWS", systemClass: "Hydronic Supply", familyAndType: "Chiller",
                levelName: "L01", levelElevMm: 0, xMm: 3000, connections: [(11, true, "150 mm", "30 L/s", 30)]),
            MakeElement(11, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: "CHWS-1", systemAbbr: "CHWS", systemClass: "Hydronic Supply", levelName: "L01", levelElevMm: 0,
                sizeDisplay: "150 mm", flowDisplay: "30 L/s", flowNumeric: 30, xMm: 3500,
                connections: [(3, true, null, null, null), (4, true, null, null, null)]),
            MakeElement(4, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "AHU-2", systemName: "CHWS-1", systemAbbr: "CHWS", systemClass: "Hydronic Supply", familyAndType: "AHU",
                levelName: "L02", levelElevMm: 4000, xMm: 4000, connections: [(11, true, null, null, null)]),

            MakeElement(5, "OST_PlumbingEquipment", "Plumbing Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "P-DHW", systemName: "DHW-1", systemAbbr: "DHW", systemClass: "Domestic Hot Water", familyAndType: "Booster Pump",
                levelName: "L01", levelElevMm: 0, xMm: 5000, connections: [(12, true, "40 mm", "1.2 L/s", 1.2)]),
            MakeElement(12, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: "DHW-1", systemAbbr: "DHW", systemClass: "Domestic Hot Water", levelName: "L01", levelElevMm: 0,
                sizeDisplay: "40 mm", flowDisplay: "1.2 L/s", flowNumeric: 1.2, xMm: 5500,
                connections: [(5, true, null, null, null), (6, true, null, null, null)]),
            MakeElement(6, "OST_PlumbingFixtures", "Plumbing Fixtures", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: "SINK-1", systemName: "DHW-1", systemAbbr: "DHW", systemClass: "Domestic Hot Water",
                levelName: "L02", levelElevMm: 4000, xMm: 6000, connections: [(12, true, null, null, null)])
        };

        var cfg = AcmvDocConfigDefaults.CreateDefault();
        var graph = SchematicGraphBuilder.Build(elements, descriptors, cfg);
        var layout = SchematicLayoutEngine.ComputeLayout(graph, cfg);

        Assert.Equal(3, layout.LegendStyles.Count);

        // Config wins for SA-01 and CHWS-1
        var saStyle = layout.LineStyles["SA-01"];
        Assert.True(saStyle.IsFromConfig);
        Assert.Equal((byte)0, saStyle.Rgb.R);
        Assert.Equal((byte)127, saStyle.Rgb.G);
        Assert.Equal((byte)255, saStyle.Rgb.B);
        Assert.Equal(5, saStyle.LineWeight);

        var chwsStyle = layout.LineStyles["CHWS-1"];
        Assert.True(chwsStyle.IsFromConfig);
        Assert.Equal((byte)0, chwsStyle.Rgb.R);
        Assert.Equal((byte)0, chwsStyle.Rgb.G);
        Assert.Equal((byte)255, chwsStyle.Rgb.B);

        // Revit SystemType fallback wins for DHW-1
        var dhwStyle = layout.LineStyles["DHW-1"];
        Assert.False(dhwStyle.IsFromConfig);
        Assert.Equal((byte)220, dhwStyle.Rgb.R);
        Assert.Equal((byte)100, dhwStyle.Rgb.G);
        Assert.Equal((byte)20, dhwStyle.Rgb.B);
        Assert.Equal(4, dhwStyle.LineWeight);

        // All 3 systems get distinct vertical riser X columns
        var riserXs = new[] { "SA-01", "CHWS-1", "DHW-1" }
            .Select(k => layout.Lines.First(l => l.StyleKey == k && Math.Abs(l.Start.XMm - l.End.XMm) < 0.01 && Math.Abs(l.End.YMm - l.Start.YMm) > 30).Start.XMm)
            .Distinct()
            .ToList();
        Assert.Equal(3, riserXs.Count);
    }

    [Fact]
    public void BrokenPipeUnknownSystemAndMissingParameters_FlaggedWithElementIdAndTbc()
    {
        var elements = new List<MepModelElementSnapshot>
        {
            MakeElement(501, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: null, systemName: "CHWS-1", systemAbbr: "CHWS", systemClass: "Hydronic Supply", familyAndType: "Pump",
                levelName: "L01", levelElevMm: null, xMm: 0, connections: [(502, true, null, null, null)]),
            MakeElement(502, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: "CHWS-1", systemAbbr: "CHWS", systemClass: "Hydronic Supply",
                levelName: "L01", levelElevMm: null, sizeDisplay: null, flowDisplay: null, xMm: 2000,
                connections: [(501, true, null, null, null), (null, false, null, null, null)]),
            MakeElement(503, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping,
                mark: null, systemName: null, levelName: "L01", levelElevMm: null, xMm: 4000,
                connections: [(null, false, null, null, null)])
        };

        var graph = SchematicGraphBuilder.Build(elements);
        var layout = SchematicLayoutEngine.ComputeLayout(graph);

        Assert.Contains(graph.Nodes, n => n.SymbolKind == SchematicSymbolKind.OpenEnd && n.SourceElementId == 502);
        Assert.Contains(graph.Diagnostics, d => d.ElementId == 502 && d.IssueType == SchematicDiagnosticIssueType.UnconnectedConnector);
        Assert.Contains(graph.Diagnostics, d => d.ElementId == 503 && d.IssueType == SchematicDiagnosticIssueType.UnknownSystem);
        Assert.Contains(graph.Diagnostics, d => d.ElementId == 503 && d.IssueType == SchematicDiagnosticIssueType.UnconnectedConnector);

        Assert.Contains(layout.Texts, t => t.Text.Contains("Size:TBC") && t.Text.Contains("Flow:TBC"));
        Assert.Contains(layout.Texts, t => t.Text.Contains("TBC (PUMP) | TBC"));
        Assert.Contains(layout.Texts, t => t.Text.Contains("EL TBC"));

        var csv = SchematicDiagnosticWriter.BuildDiagnosticsCsv(graph.Diagnostics);
        Assert.Contains("ElementId,IssueType,Category,FamilyAndType,Mark,Level,SystemName,Details", csv);
        Assert.Contains("502,UnconnectedConnector", csv);
        Assert.Contains("503,UnknownSystem", csv);
    }

    [Fact]
    public void LargeMultiLevelLayout_ZeroOverlapsAndAllSegmentsAboveMinimumLength()
    {
        var elements = new List<MepModelElementSnapshot>();
        long nextId = 1000;

        for (var lvl = 0; lvl < 4; lvl++)
        {
            var levelName = $"L0{lvl + 1}";
            var elev = lvl * 4000.0;

            elements.Add(MakeElement(nextId++, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: $"CH-{lvl + 1}", systemName: "CHWS-1", systemAbbr: "CHWS", familyAndType: "Chiller", levelName: levelName, levelElevMm: elev, xMm: 0));
            elements.Add(MakeElement(nextId++, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: $"P-{lvl + 1}", systemName: "CHWS-1", systemAbbr: "CHWS", familyAndType: "Pump", levelName: levelName, levelElevMm: elev, xMm: 1000));
            elements.Add(MakeElement(nextId++, "OST_MechanicalEquipment", "Mechanical Equipment", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: $"EF-{lvl + 1}", systemName: "EA-1", systemAbbr: "EA", familyAndType: "Exhaust Fan", levelName: levelName, levelElevMm: elev, xMm: 2000));
            elements.Add(MakeElement(nextId++, "OST_PipeAccessory", "Pipe Accessories", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: $"V-{lvl + 1}", systemName: "CHWS-1", systemAbbr: "CHWS", familyAndType: "Valve", levelName: levelName, levelElevMm: elev, xMm: 3000));
            elements.Add(MakeElement(nextId++, "OST_DuctAccessory", "Duct Accessories", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: $"FD-{lvl + 1}", systemName: "EA-1", systemAbbr: "EA", familyAndType: "Fire Damper", levelName: levelName, levelElevMm: elev, xMm: 4000));
            elements.Add(MakeElement(nextId++, "OST_DuctTerminal", "Air Terminals", SchematicElementRole.DeviceOrEquipment, MepMedium.Ductwork,
                mark: $"EAG-{lvl + 1}", systemName: "EA-1", systemAbbr: "EA", familyAndType: "Grille", levelName: levelName, levelElevMm: elev, xMm: 5000));
            elements.Add(MakeElement(nextId++, "OST_Sprinklers", "Sprinklers", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: $"SPR-{lvl + 1}", systemName: "FP-1", systemAbbr: "FP", familyAndType: "Sprinkler", levelName: levelName, levelElevMm: elev, xMm: 6000));
            elements.Add(MakeElement(nextId++, "OST_PlumbingFixtures", "Plumbing Fixtures", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: $"WC-{lvl + 1}", systemName: "SAN-1", systemAbbr: "SAN", familyAndType: "WC", levelName: levelName, levelElevMm: elev, xMm: 7000));
            elements.Add(MakeElement(nextId++, "OST_GenericModel", "Generic Models", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping,
                mark: $"UNK-{lvl + 1}", systemName: "FP-1", systemAbbr: "FP", familyAndType: "Custom Skid", levelName: levelName, levelElevMm: elev, xMm: 8000));
        }

        var graph = SchematicGraphBuilder.Build(elements);
        var layout = SchematicLayoutEngine.ComputeLayout(graph);

        Assert.Equal(4, layout.LevelBands.Count);
        Assert.Equal(36, layout.PlacedNodes.Count);

        for (var i = 0; i < layout.PlacedNodes.Count; i++)
        {
            for (var j = i + 1; j < layout.PlacedNodes.Count; j++)
            {
                Assert.False(
                    layout.PlacedNodes[i].Bounds.Intersects(layout.PlacedNodes[j].Bounds),
                    $"Overlap between {layout.PlacedNodes[i].Node.Mark} and {layout.PlacedNodes[j].Node.Mark}");
            }
        }

        foreach (var seg in layout.Lines)
        {
            var dx = seg.End.XMm - seg.Start.XMm;
            var dy = seg.End.YMm - seg.Start.YMm;
            var len = Math.Sqrt(dx * dx + dy * dy);
            Assert.True(len >= SchematicLayoutEngine.MinSegmentLengthMm - 1e-6, $"Segment {seg.SourceRef} too short: {len:F3} mm");
        }
    }

    [Fact]
    public void CustomConfigSymbolMapping_OverridesDefaultSymbolSelection()
    {
        var cfg = AcmvDocConfigDefaults.CreateDefault();
        cfg.Schematic.SymbolMappings.Insert(0, new SchematicSymbolRule
        {
            Symbol = "Sprinkler",
            Categories = ["OST_GenericModel"],
            Keywords = ["MIST"]
        });

        var resolved = SchematicClassifier.ResolveSymbolKind("OST_GenericModel", "Generic Models", null, "Water Mist Nozzle", "WM-1", cfg);
        Assert.Equal(SchematicSymbolKind.Sprinkler, resolved);

        // Verify CP 83 layer mapping exposes schematic line subcategories
        var rules = Cp83LayerMapper.BuildDwgExportLayerRules(cfg);
        Assert.Contains(rules, r => r.RevitCategoryName == "Lines" && r.RevitSubCategoryName == "ACMV_SCHEM_ChilledWaterSupply" && r.ProjectionAciColor == 5);
        Assert.Contains(rules, r => r.RevitCategoryName == "Lines" && r.RevitSubCategoryName == "ACMV_SCHEM_ChilledWaterReturn" && r.ProjectionAciColor == 130);
        Assert.Contains(rules, r => r.RevitCategoryName == "Lines" && r.RevitSubCategoryName == "ACMV_SCHEM_SupplyAir" && r.ProjectionAciColor == 150);
    }
}
