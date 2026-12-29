using System.Diagnostics;
using AcmvDoc.Core.Schematic;
using Xunit;
using Xunit.Abstractions;

namespace AcmvDoc.Core.Tests;

/// <summary>A whole-building selection with the open ends and missing data that real models have must still give a drawing.</summary>
public sealed class SchematicLargeModelTests(ITestOutputHelper output)
{
    private const int LevelCount = 10;
    private const int BranchesPerLevel = 40;

    [Fact]
    public void WholeBuildingWithOpenEndsIsDrawnCompletelyAndQuickly()
    {
        // Arrange
        var elements = Building();
        var watch = Stopwatch.StartNew();

        // Act
        var graph = SchematicGraphBuilder.Build(elements, [], null, new SchematicGraphOptions(true));
        var check = SchematicModelChecker.CheckMepNetwork(elements, graph);
        var layout = SchematicLayoutEngine.ComputeLayout(
            graph, null, "TEST", new SchematicLayoutOptions(true, check.GetErrorElementIds()));
        watch.Stop();
        output.WriteLine($"{elements.Count} elements, {graph.Nodes.Count} nodes, {layout.Lines.Count} lines, "
            + $"{layout.TotalWidthMm / 1000:0.0} x {layout.TotalHeightMm / 1000:0.0} m, {check.ErrorCount} errors, {watch.ElapsedMilliseconds} ms");

        // Assert
        Assert.True(check.HasErrors);
        Assert.False(graph.IsEmpty);
        Assert.Equal(graph.Nodes.Count, layout.PlacedNodes.Count);
        Assert.True(SchematicModelChecker.VerifyPostDrawCounts(graph, layout).IsMatch);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"Took {watch.Elapsed}");
    }

    [Fact]
    public void ConnectionsThatDoNotMeetNeverShareALine()
    {
        AssertEveryConnectionCanBeFollowed(SchematicGraphBuilder.Build(Building(), [], null, new SchematicGraphOptions(false)));
        AssertEveryConnectionCanBeFollowed(ChilledWaterGraph());
    }

    private static void AssertEveryConnectionCanBeFollowed(MepSchematicGraph graph)
    {
        var layout = SchematicLayoutEngine.ComputeLayout(graph);
        var edges = graph.Edges.ToDictionary(e => e.EdgeId);
        var drawn = layout.Lines.Where(l => edges.ContainsKey(l.SourceRef)).ToList();
        Assert.Equal(edges.Count, drawn.Select(l => l.SourceRef).Distinct().Count());

        var runs = drawn.Select(l => Math.Abs(l.Start.XMm - l.End.XMm) < 0.01
            ? (Line: l, Vertical: true, At: l.Start.XMm, Low: Math.Min(l.Start.YMm, l.End.YMm), High: Math.Max(l.Start.YMm, l.End.YMm))
            : (Line: l, Vertical: false, At: l.Start.YMm, Low: Math.Min(l.Start.XMm, l.End.XMm), High: Math.Max(l.Start.XMm, l.End.XMm)));
        foreach (var sameLine in runs.GroupBy(r => (r.Vertical, Math.Round(r.At, 1))))
        {
            var sorted = sameLine.OrderBy(r => r.Low).ToList();
            for (var i = 0; i < sorted.Count; i++)
                for (var j = i + 1; j < sorted.Count && sorted[j].Low < sorted[i].High - 0.01; j++)
                {
                    var (a, b) = (edges[sorted[i].Line.SourceRef], edges[sorted[j].Line.SourceRef]);
                    Assert.True(
                        new[] { a.FromNodeId, a.ToNodeId }.Intersect([b.FromNodeId, b.ToNodeId]).Any(),
                        $"{a.EdgeId} and {b.EdgeId} are drawn on top of each other");
                }
        }
    }

    /// <summary>A chiller feeding two AHUs on each of three levels, with a supply and a return riser that close the loop.</summary>
    internal static MepSchematicGraph ChilledWaterGraph()
    {
        var nodes = new List<SchematicGraphNode> { Node("CH-1", SchematicSymbolKind.Equipment, 0), Node("P-1", SchematicSymbolKind.Pump, 0) };
        var edges = new List<SchematicGraphEdge> { Edge("CH-1", "P-1", "CHWS") };
        for (var level = 0; level < 3; level++)
        {
            foreach (var system in new[] { "CHWS", "CHWR" })
            {
                nodes.Add(Node($"{system}{level}", SchematicSymbolKind.Junction, level));
                edges.Add(level > 0
                    ? Edge($"{system}{level - 1}", $"{system}{level}", system)
                    : Edge(system == "CHWS" ? "P-1" : "CH-1", $"{system}{level}", system));
            }
            for (var i = 1; i <= 2; i++)
            {
                nodes.Add(Node($"AHU-{level}-{i}", SchematicSymbolKind.Equipment, level));
                edges.Add(Edge($"CHWS{level}", $"AHU-{level}-{i}", "CHWS"));
                edges.Add(Edge($"AHU-{level}-{i}", $"CHWR{level}", "CHWR"));
            }
        }
        var levels = Enumerable.Range(0, 3).Select(i => new SchematicLevelInfo($"Level {i}", i * 4000, i)).ToList();
        return new MepSchematicGraph(nodes, edges, levels, [], new Dictionary<string, MepSystemDescriptor>());

        SchematicGraphNode Node(string id, SchematicSymbolKind kind, int level) => new(
            id, id.GetHashCode(StringComparison.Ordinal), kind, MepMedium.Piping, "CHWS", "CHWS", id, "Equipment", "Family: Type",
            $"Level {level}", level * 4000, "12 L/s", 12, "L/s", 0, 0, 0);
        SchematicGraphEdge Edge(string from, string to, string system) => new(
            $"{from}>{to}:{system}", from, to, MepMedium.Piping, system, system, "150 mm", "12 L/s", null, false, false, []);
    }

    /// <summary>Per level: AHU, a main with one tee per branch, and per branch a damper, duct and four diffusers; every fifth branch ends open.</summary>
    private static List<MepModelElementSnapshot> Building()
    {
        var links = new Dictionary<long, List<long>>();
        var made = new List<(long Id, string Category, SchematicElementRole Role, int Level, bool Open)>();
        long next = 1;

        long Add(string category, SchematicElementRole role, int level, long? from, bool open = false)
        {
            var id = next++;
            made.Add((id, category, role, level, open));
            links[id] = [];
            if (from is { } f)
            {
                links[f].Add(id);
                links[id].Add(f);
            }
            return id;
        }

        for (var level = 0; level < LevelCount; level++)
        {
            var main = Add("OST_MechanicalEquipment", SchematicElementRole.DeviceOrEquipment, level, null);
            for (var b = 0; b < BranchesPerLevel; b++)
            {
                main = Add("OST_DuctCurves", SchematicElementRole.Conduit, level, main);
                main = Add("OST_DuctFitting", SchematicElementRole.Fitting, level, main);
                var branch = Add("OST_DuctCurves", SchematicElementRole.Conduit, level, main, open: b % 5 == 0);
                if (b % 5 == 0)
                    continue;
                branch = Add("OST_DuctAccessory", SchematicElementRole.DeviceOrEquipment, level, branch);
                for (var t = 0; t < 4; t++)
                {
                    branch = Add("OST_DuctCurves", SchematicElementRole.Conduit, level, branch);
                    if (t < 3)
                        branch = Add("OST_DuctFitting", SchematicElementRole.Fitting, level, branch);
                    Add("OST_DuctTerminal", SchematicElementRole.DeviceOrEquipment, level, branch);
                }
            }
        }

        return made.Select(m => Snapshot(m.Id, m.Category, m.Role, m.Level, m.Open, links[m.Id])).ToList();
    }

    private static MepModelElementSnapshot Snapshot(long id, string category, SchematicElementRole role, int level, bool open, List<long> to)
    {
        var connectors = to.Select(t => (long?)t).Concat(open ? [null] : [])
            .Select((t, i) => new MepConnectorSnapshot(
                i + 1, id, MepMedium.Ductwork, t is not null, t is { } target ? [target] : [], id * 10, 0, 0,
                "300x200", null, null, $"Supply {level}", "SA", "Supply Air"))
            .ToList();
        return new MepModelElementSnapshot(
            id, category, category, "Family: Type", null, null, MepMedium.Ductwork, role,
            $"Supply {level}", "SA", "Supply Air", $"Level {level}", level * 4000,
            "300x200", null, null, null, null, id * 10, 0, 0, 0, 0, connectors);
    }
}
