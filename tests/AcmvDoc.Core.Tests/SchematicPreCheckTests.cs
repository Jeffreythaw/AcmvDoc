using AcmvDoc.Core.Config;
using AcmvDoc.Core.Schematic;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class SchematicPreCheckTests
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
        var elements = new List<MepModelElementSnapshot>
        {
            MakeSnapshot(10, "OST_PipeCurves", "Pipes", SchematicElementRole.Conduit, MepMedium.Piping, null, "CHWS-1",
                conns: [(11, true, MepConnectorDirection.Out, 10), (null, false, MepConnectorDirection.In, 10)]),
            MakeSnapshot(11, "OST_PipeAccessory", "Pipe Accessories", SchematicElementRole.DeviceOrEquipment, MepMedium.Piping, "V-1", "CHWS-1",
                familyAndType: "Gate Valve",
                conns: [(10, true, MepConnectorDirection.In, 10)]),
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
        Assert.True(SchematicModelChecker.RequiresReplacementConfirmation(null, "MEP"));
        Assert.True(SchematicModelChecker.RequiresReplacementConfirmation("SLD", "MEP"));
        Assert.False(SchematicModelChecker.RequiresReplacementConfirmation("MEP", "MEP"));
    }

    [Fact]
    public void PostDrawVerification_MatchesGroupedCountsAndDetectsMissingNodes()
    {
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

        var partialRendered = new[] { layout.PlacedNodes[0].Node.NodeId };
        var mismatch = SchematicModelChecker.VerifyPostDrawCounts(graph, layout, partialRendered);
        Assert.False(mismatch.IsMatch);
        Assert.NotEmpty(mismatch.MissingNodeIds);
    }
}
