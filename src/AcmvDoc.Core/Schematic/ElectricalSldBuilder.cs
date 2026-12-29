using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Schematic;

public sealed record ElectricalPanelSnapshot(
    long ElementId,
    string? PanelName,
    string CategoryName,
    string FamilyAndType,
    string? LevelName,
    double? LevelElevationMm,
    string? VoltageDisplay,
    string? ApparentLoadDisplay,
    double XMm);

public sealed record ElectricalLoadSnapshot(
    long ElementId,
    string? Mark,
    string CategoryName,
    string FamilyAndType,
    string? LevelName,
    double? LevelElevationMm,
    string? ApparentLoadDisplay,
    double XMm);

public sealed record ElectricalCircuitSnapshot(
    long ElementId,
    string? CircuitNumber,
    long? UpstreamPanelId,
    string? RatingDisplay,
    string? WireSizeDisplay,
    string? VoltageDisplay,
    string? PolesOrPhaseDisplay,
    string? ApparentLoadDisplay,
    IReadOnlyList<long> DownstreamPanelIds,
    IReadOnlyList<ElectricalLoadSnapshot> EndLoads);

public sealed record ElectricalSldBuildResult(
    MepSchematicGraph Graph,
    SchematicPreCheckReport PreCheck);

/// <summary>
/// Builds a hierarchical Electrical Single-Line Diagram (MSB -> SMSB -> DB -> Load) graph
/// strictly from Revit model parameters (panel name, circuit number, rating, wire size,
/// voltage, phase/poles, apparent load). Missing values are always marked "TBC"; breaker
/// ratings and cable sizes are NEVER calculated or guessed.
/// Reuses MepSchematicGraph and SchematicLayoutEngine directly.
/// </summary>
public static class ElectricalSldBuilder
{
    public const string ElectricalSystemKey = "EL_POWER";

    public static ElectricalSldBuildResult Build(
        IReadOnlyList<ElectricalPanelSnapshot> panels,
        IReadOnlyList<ElectricalCircuitSnapshot> circuits)
    {
        ArgumentNullException.ThrowIfNull(panels);
        ArgumentNullException.ThrowIfNull(circuits);

        var findings = new List<SchematicCheckFinding>();

        if (panels.Count == 0 && circuits.Count == 0)
        {
            findings.Add(new SchematicCheckFinding(
                SchematicCheckSeverity.Error,
                SchematicCheckCode.EmptySelection,
                0,
                "Electrical Systems",
                string.Empty,
                SchematicClassifier.TbcText,
                string.Empty,
                string.Empty,
                "No electrical panels or power circuits were selected."));

            return new ElectricalSldBuildResult(
                new MepSchematicGraph(
                    Array.Empty<SchematicGraphNode>(),
                    Array.Empty<SchematicGraphEdge>(),
                    Array.Empty<SchematicLevelInfo>(),
                    Array.Empty<SchematicDiagnosticIssue>(),
                    new Dictionary<string, MepSystemDescriptor>(StringComparer.OrdinalIgnoreCase)),
                SchematicModelChecker.BuildSortedReport(findings));
        }

        var panelById = new Dictionary<long, ElectricalPanelSnapshot>(panels.Count);
        foreach (var p in panels)
            panelById.TryAdd(p.ElementId, p);

        // Build upstream -> downstream panel edges and detect cycles using visited + recursion stack
        var childrenByPanel = new Dictionary<long, List<(ElectricalCircuitSnapshot Circuit, long ChildPanelId)>>();
        var fedPanels = new HashSet<long>();
        foreach (var pId in panelById.Keys)
            childrenByPanel[pId] = new List<(ElectricalCircuitSnapshot, long)>();

        foreach (var ckt in circuits)
        {
            if (!ckt.UpstreamPanelId.HasValue || !panelById.ContainsKey(ckt.UpstreamPanelId.Value))
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Error,
                    SchematicCheckCode.UnconnectedConnector,
                    ckt.ElementId,
                    "Electrical Circuits",
                    "ElectricalSystem",
                    SchematicClassifier.NormalizeTagOrTbc(ckt.CircuitNumber),
                    string.Empty,
                    ElectricalSystemKey,
                    $"Circuit '{SchematicClassifier.NormalizeTagOrTbc(ckt.CircuitNumber)}' has no upstream panel (BaseEquipment)."));
                continue;
            }

            foreach (var childId in ckt.DownstreamPanelIds)
            {
                if (!panelById.ContainsKey(childId))
                    continue;

                childrenByPanel[ckt.UpstreamPanelId.Value].Add((ckt, childId));
                fedPanels.Add(childId);
            }
        }

        // Assign hierarchy depths (MSB = 0, SMSB = 1, DB = 2, etc.) with cycle detection so panel loops never hang
        var depthByPanel = new Dictionary<long, int>();
        var cyclePanelIds = new HashSet<long>();
        var roots = panelById.Keys.Where(id => !fedPanels.Contains(id)).OrderBy(x => x).ToList();
        if (roots.Count == 0 && panelById.Count > 0)
        {
            // Every panel is fed by another panel -> guaranteed cycle; start from lowest ElementId deterministically
            roots.Add(panelById.Keys.Min());
        }

        var globalVisited = new HashSet<long>();
        var activeStack = new HashSet<long>();

        void DfsPanel(long panelId, int depth)
        {
            if (activeStack.Contains(panelId))
            {
                if (cyclePanelIds.Add(panelId))
                {
                    var p = panelById[panelId];
                    findings.Add(new SchematicCheckFinding(
                        SchematicCheckSeverity.Error,
                        SchematicCheckCode.PanelCycle,
                        panelId,
                        p.CategoryName,
                        p.FamilyAndType,
                        SchematicClassifier.NormalizeTagOrTbc(p.PanelName),
                        p.LevelName ?? SchematicGraphBuilder.UnassignedLevelName,
                        ElectricalSystemKey,
                        $"Cyclic panel feeder loop detected involving panel '{SchematicClassifier.NormalizeTagOrTbc(p.PanelName)}' (ElementId {panelId})."));
                }
                return;
            }

            if (depthByPanel.TryGetValue(panelId, out var existingDepth) && existingDepth >= depth && globalVisited.Contains(panelId))
                return;

            depthByPanel[panelId] = depthByPanel.TryGetValue(panelId, out var prev) ? Math.Max(prev, depth) : depth;
            globalVisited.Add(panelId);
            activeStack.Add(panelId);

            foreach (var (_, childId) in childrenByPanel[panelId].OrderBy(x => x.ChildPanelId))
            {
                DfsPanel(childId, depth + 1);
            }

            activeStack.Remove(panelId);
        }

        foreach (var root in roots)
            DfsPanel(root, 0);

        // Cover any remaining disconnected panel islands or isolated cycles
        foreach (var id in panelById.Keys.OrderBy(x => x))
        {
            if (!globalVisited.Contains(id))
            {
                DfsPanel(id, 0);
                var p = panelById[id];
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Error,
                    SchematicCheckCode.DisconnectedSystem,
                    id,
                    p.CategoryName,
                    p.FamilyAndType,
                    SchematicClassifier.NormalizeTagOrTbc(p.PanelName),
                    p.LevelName ?? SchematicGraphBuilder.UnassignedLevelName,
                    ElectricalSystemKey,
                    $"Panel '{SchematicClassifier.NormalizeTagOrTbc(p.PanelName)}' is disconnected from the main electrical distribution tree."));
            }
        }

        var maxPanelDepth = depthByPanel.Count > 0 ? depthByPanel.Values.Max() : 0;
        var hasAnyEndLoads = circuits.Any(c => c.EndLoads.Count > 0);
        var totalTiers = maxPanelDepth + 1 + (hasAnyEndLoads ? 1 : 0);

        // Map tier depth 0 (MSB) to TOP band (highest elevation value), loads to BOTTOM band (elevation 0)
        // so SchematicLayoutEngine draws MSB -> SMSB -> DB -> Load cleanly from top to bottom!
        string TierNameForDepth(int depth, bool isLoadTier)
        {
            if (isLoadTier) return "Final Loads";
            return depth switch
            {
                0 => "Tier 1 - Main Switchboard (MSB)",
                1 => "Tier 2 - Sub-Main Switchboard (SMSB)",
                2 => "Tier 3 - Distribution Board (DB)",
                _ => $"Tier {depth + 1} - Sub-Distribution"
            };
        }

        double TierElevation(int depth, bool isLoadTier)
        {
            var tierFromBottom = isLoadTier ? 0 : (totalTiers - 1 - depth);
            return tierFromBottom * 4000.0;
        }

        // Check warnings on panels (missing name, duplicate name, missing level)
        var panelNamesSeen = new Dictionary<string, List<ElectricalPanelSnapshot>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in panelById.Values.OrderBy(x => x.ElementId))
        {
            if (string.IsNullOrWhiteSpace(p.PanelName))
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Warning,
                    SchematicCheckCode.MissingMark,
                    p.ElementId,
                    p.CategoryName,
                    p.FamilyAndType,
                    SchematicClassifier.TbcText,
                    p.LevelName ?? SchematicGraphBuilder.UnassignedLevelName,
                    ElectricalSystemKey,
                    "Electrical panel is missing Panel Name / Mark."));
            }
            else
            {
                var key = p.PanelName.Trim();
                if (!panelNamesSeen.TryGetValue(key, out var list))
                {
                    list = new List<ElectricalPanelSnapshot>();
                    panelNamesSeen[key] = list;
                }
                list.Add(p);
            }

            if (string.IsNullOrWhiteSpace(p.LevelName))
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Warning,
                    SchematicCheckCode.MissingLevel,
                    p.ElementId,
                    p.CategoryName,
                    p.FamilyAndType,
                    SchematicClassifier.NormalizeTagOrTbc(p.PanelName),
                    SchematicGraphBuilder.UnassignedLevelName,
                    ElectricalSystemKey,
                    "Electrical panel has no assigned Level."));
            }
        }

        foreach (var (dupName, list) in panelNamesSeen.Where(kv => kv.Value.Count > 1))
        {
            var ids = string.Join(", ", list.Select(x => x.ElementId));
            foreach (var p in list)
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Warning,
                    SchematicCheckCode.DuplicateMark,
                    p.ElementId,
                    p.CategoryName,
                    p.FamilyAndType,
                    dupName,
                    p.LevelName ?? SchematicGraphBuilder.UnassignedLevelName,
                    ElectricalSystemKey,
                    $"Duplicate panel name '{dupName}' shared by ElementIds: {ids}."));
            }
        }

        // Build graph nodes and edges
        var nodes = new List<SchematicGraphNode>();
        var edges = new List<SchematicGraphEdge>();
        var edgeCounter = 0;

        foreach (var p in panelById.Values.OrderBy(x => depthByPanel[x.ElementId]).ThenBy(x => x.XMm).ThenBy(x => x.ElementId))
        {
            var depth = depthByPanel[p.ElementId];
            var tierName = TierNameForDepth(depth, isLoadTier: false);
            var panelTag = SchematicClassifier.NormalizeTagOrTbc(p.PanelName);
            var voltagePart = string.IsNullOrWhiteSpace(p.VoltageDisplay) ? $"V:{SchematicClassifier.TbcText}" : p.VoltageDisplay.Trim();
            var loadPart = string.IsNullOrWhiteSpace(p.ApparentLoadDisplay) ? $"Load:{SchematicClassifier.TbcText}" : p.ApparentLoadDisplay.Trim();

            nodes.Add(new SchematicGraphNode(
                NodeId: $"PANEL_{p.ElementId}",
                SourceElementId: p.ElementId,
                SymbolKind: SchematicSymbolKind.Panel,
                Medium: MepMedium.Electrical,
                SystemKey: ElectricalSystemKey,
                SystemDisplayName: "Power Feeder",
                Mark: panelTag,
                CategoryName: p.CategoryName,
                FamilyAndType: p.FamilyAndType,
                LevelName: tierName,
                LevelElevationMm: TierElevation(depth, isLoadTier: false),
                FlowDisplay: $"{voltagePart} | {loadPart}",
                FlowNumeric: null,
                FlowUnitLabel: null,
                SortXMm: p.XMm,
                SortYMm: 0,
                SortZMm: TierElevation(depth, isLoadTier: false),
                GroupedCount: 1,
                GroupedElementIds: [p.ElementId]));
        }

        foreach (var ckt in circuits.OrderBy(c => c.UpstreamPanelId ?? 0).ThenBy(c => c.CircuitNumber, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.ElementId))
        {
            if (!ckt.UpstreamPanelId.HasValue || !panelById.ContainsKey(ckt.UpstreamPanelId.Value))
                continue;

            var cktNum = SchematicClassifier.NormalizeTagOrTbc(ckt.CircuitNumber);
            var rating = string.IsNullOrWhiteSpace(ckt.RatingDisplay) ? $"Rating:{SchematicClassifier.TbcText}" : ckt.RatingDisplay.Trim();
            var poles = string.IsNullOrWhiteSpace(ckt.PolesOrPhaseDisplay) ? $"Phase:{SchematicClassifier.TbcText}" : ckt.PolesOrPhaseDisplay.Trim();
            var voltage = string.IsNullOrWhiteSpace(ckt.VoltageDisplay) ? $"V:{SchematicClassifier.TbcText}" : ckt.VoltageDisplay.Trim();
            var wire = string.IsNullOrWhiteSpace(ckt.WireSizeDisplay) ? $"Wire:{SchematicClassifier.TbcText}" : ckt.WireSizeDisplay.Trim();
            var load = string.IsNullOrWhiteSpace(ckt.ApparentLoadDisplay) ? $"Load:{SchematicClassifier.TbcText}" : ckt.ApparentLoadDisplay.Trim();

            if (string.IsNullOrWhiteSpace(ckt.WireSizeDisplay))
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Warning,
                    SchematicCheckCode.MissingSize,
                    ckt.ElementId,
                    "Electrical Circuits",
                    "ElectricalSystem",
                    cktNum,
                    string.Empty,
                    ElectricalSystemKey,
                    $"Circuit '{cktNum}' is missing Wire Size parameter (displayed as TBC; not calculated)."));
            }

            if (string.IsNullOrWhiteSpace(ckt.ApparentLoadDisplay))
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Warning,
                    SchematicCheckCode.MissingFlow,
                    ckt.ElementId,
                    "Electrical Circuits",
                    "ElectricalSystem",
                    cktNum,
                    string.Empty,
                    ElectricalSystemKey,
                    $"Circuit '{cktNum}' is missing Apparent Load parameter (displayed as TBC)."));
            }

            var callout = $"Ckt {cktNum} | {rating} | {poles} | {voltage} | {wire} | {load}";

            // Feeder edges to downstream panels
            foreach (var childPanelId in ckt.DownstreamPanelIds.Where(panelById.ContainsKey))
            {
                edgeCounter++;
                edges.Add(new SchematicGraphEdge(
                    EdgeId: $"SLD_E{edgeCounter}",
                    FromNodeId: $"PANEL_{ckt.UpstreamPanelId.Value}",
                    ToNodeId: $"PANEL_{childPanelId}",
                    Medium: MepMedium.Electrical,
                    SystemKey: ElectricalSystemKey,
                    SystemDisplayName: "Power Feeder",
                    SizeDisplay: ckt.WireSizeDisplay,
                    FlowDisplay: ckt.ApparentLoadDisplay,
                    SlopeDisplay: null,
                    IsDrainSystem: false,
                    IsRiser: true,
                    SourceElementIds: [ckt.ElementId])
                {
                    CustomCallout = callout
                });
            }

            // Final end loads grouped cleanly by circuit when >1 load exists on the circuit
            if (ckt.EndLoads.Count > 0)
            {
                var firstLoad = ckt.EndLoads[0];
                var loadNodeId = $"LOAD_CKT_{ckt.ElementId}";
                var loadLabel = ckt.EndLoads.Count == 1
                    ? SchematicClassifier.NormalizeTagOrTbc(firstLoad.Mark)
                    : $"Ckt {cktNum}: {ResolveCircuitLoadGroupName(ckt.EndLoads)} x {ckt.EndLoads.Count}";

                nodes.Add(new SchematicGraphNode(
                    NodeId: loadNodeId,
                    SourceElementId: firstLoad.ElementId,
                    SymbolKind: SchematicSymbolKind.ElectricalLoad,
                    Medium: MepMedium.Electrical,
                    SystemKey: ElectricalSystemKey,
                    SystemDisplayName: "Final Circuit",
                    Mark: loadLabel,
                    CategoryName: firstLoad.CategoryName,
                    FamilyAndType: firstLoad.FamilyAndType,
                    LevelName: TierNameForDepth(0, isLoadTier: true),
                    LevelElevationMm: TierElevation(0, isLoadTier: true),
                    FlowDisplay: load,
                    FlowNumeric: null,
                    FlowUnitLabel: null,
                    SortXMm: ckt.EndLoads.Average(l => l.XMm),
                    SortYMm: 0,
                    SortZMm: 0,
                    GroupedCount: ckt.EndLoads.Count,
                    GroupedElementIds: ckt.EndLoads.Select(l => l.ElementId).ToList(),
                    IsSynthetic: ckt.EndLoads.Count > 1));

                edgeCounter++;
                edges.Add(new SchematicGraphEdge(
                    EdgeId: $"SLD_E{edgeCounter}",
                    FromNodeId: $"PANEL_{ckt.UpstreamPanelId.Value}",
                    ToNodeId: loadNodeId,
                    Medium: MepMedium.Electrical,
                    SystemKey: ElectricalSystemKey,
                    SystemDisplayName: "Final Circuit",
                    SizeDisplay: ckt.WireSizeDisplay,
                    FlowDisplay: ckt.ApparentLoadDisplay,
                    SlopeDisplay: null,
                    IsDrainSystem: false,
                    IsRiser: true,
                    SourceElementIds: [ckt.ElementId])
                {
                    CustomCallout = callout
                });
            }
        }

        // Build ordered levels from bottom (Final Loads) to top (MSB)
        var levels = nodes
            .GroupBy(n => n.LevelName, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Name = g.First().LevelName, Elev = g.First().LevelElevationMm ?? 0.0 })
            .OrderBy(x => x.Elev)
            .Select((x, idx) => new SchematicLevelInfo(x.Name, x.Elev, idx))
            .ToList();

        var systems = new Dictionary<string, MepSystemDescriptor>(StringComparer.OrdinalIgnoreCase)
        {
            [ElectricalSystemKey] = new MepSystemDescriptor(
                ElectricalSystemKey,
                "Electrical Power Distribution",
                "EL",
                "Power",
                MepMedium.Electrical,
                new RgbColor(180, 40, 40),
                5)
        };

        var graph = new MepSchematicGraph(
            nodes,
            edges,
            levels,
            Array.Empty<SchematicDiagnosticIssue>(),
            systems);

        return new ElectricalSldBuildResult(graph, SchematicModelChecker.BuildSortedReport(findings));
    }

    private static string ResolveCircuitLoadGroupName(IReadOnlyList<ElectricalLoadSnapshot> loads)
    {
        var cats = loads
            .Select(l => string.IsNullOrWhiteSpace(l.CategoryName) ? l.FamilyAndType : l.CategoryName)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return cats.Count == 1 ? cats[0] : "Loads";
    }
}
