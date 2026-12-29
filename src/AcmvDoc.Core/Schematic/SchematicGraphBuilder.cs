using System.Globalization;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Schematic;

/// <summary>
/// Unified MEP piping and ductwork graph builder.
/// Walks physical connectors with visited cycle protection, contracts inline pipe/duct fittings
/// and segmented runs into logical edges, detects risers and broken/open ends, optionally groups
/// repeated branch terminals (e.g. "SAD x 12", "SPR x 8"), and logs unconnected connectors and
/// unknown-system elements with ElementId.
/// </summary>
public static class SchematicGraphBuilder
{
    public const string UnassignedLevelName = "Unassigned Level";
    private const double RiserVerticalThresholdMm = 500.0;

    public static MepSchematicGraph Build(
        IReadOnlyList<MepModelElementSnapshot> elements,
        IReadOnlyList<MepSystemDescriptor>? systemDescriptors = null,
        AcmvDocConfig? config = null,
        SchematicGraphOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(elements);

        var opts = options ?? new SchematicGraphOptions(config?.Schematic?.GroupRepeatedTerminalsByDefault ?? true);

        if (elements.Count == 0)
        {
            return new MepSchematicGraph(
                Array.Empty<SchematicGraphNode>(),
                Array.Empty<SchematicGraphEdge>(),
                Array.Empty<SchematicLevelInfo>(),
                Array.Empty<SchematicDiagnosticIssue>(),
                new Dictionary<string, MepSystemDescriptor>(StringComparer.OrdinalIgnoreCase));
        }

        // Index elements by ElementId
        var byId = new Dictionary<long, MepModelElementSnapshot>(elements.Count);
        foreach (var elem in elements)
        {
            byId.TryAdd(elem.ElementId, elem);
        }

        // Build system registry (from explicit Revit descriptors + observed element systems)
        var systemsByKey = BuildSystemRegistry(elements, systemDescriptors);

        // Collect unconnected connector & unknown-system diagnostics before contraction
        var diagnostics = CollectDiagnostics(byId);

        // Build undirected physical adjacency list
        var adjacency = BuildPhysicalAdjacency(byId);

        // Traverse every component with visited set so loops never hang
        var reachableIds = TraverseAllWithVisited(byId, adjacency);

        // Determine retained nodes vs contracted conduits & degree-2 inline fittings
        var retainedIds = new HashSet<long>();
        foreach (var id in reachableIds)
        {
            var elem = byId[id];
            var degree = adjacency[id].Count;

            if (elem.ElementRole == SchematicElementRole.DeviceOrEquipment)
            {
                retainedIds.Add(id);
            }
            else if (degree >= 3)
            {
                // Tee / cross / wye / tap junction
                retainedIds.Add(id);
            }
        }

        EnsureEveryComponentHasAnchor(reachableIds, byId, adjacency, retainedIds);

        // Create nodes for retained elements
        var nodesByKey = new Dictionary<string, SchematicGraphNode>(StringComparer.Ordinal);
        foreach (var id in retainedIds.OrderBy(x => x))
        {
            var elem = byId[id];
            var symbolKind = elem.ElementRole == SchematicElementRole.DeviceOrEquipment
                ? SchematicClassifier.ResolveSymbolKind(elem.BuiltInCategoryName, elem.CategoryName, elem.PartTypeName, elem.FamilyAndType, elem.Mark, config)
                : SchematicSymbolKind.Junction;

            var sysKey = ResolveElementSystemKey(elem);
            var sysDisplay = ResolveSystemDisplayName(sysKey, systemsByKey);
            var nodeId = MakeElementNodeId(id);

            nodesByKey[nodeId] = new SchematicGraphNode(
                NodeId: nodeId,
                SourceElementId: id,
                SymbolKind: symbolKind,
                Medium: elem.Medium,
                SystemKey: sysKey,
                SystemDisplayName: sysDisplay,
                Mark: symbolKind == SchematicSymbolKind.Junction
                    ? $"J-{id}"
                    : SchematicClassifier.NormalizeTagOrTbc(elem.Mark),
                CategoryName: elem.CategoryName,
                FamilyAndType: elem.FamilyAndType,
                LevelName: NormalizeLevelName(elem.LevelName),
                LevelElevationMm: elem.LevelElevationMm,
                FlowDisplay: NormalizeString(elem.FlowDisplay),
                FlowNumeric: NormalizePositive(elem.FlowNumeric),
                FlowUnitLabel: NormalizeString(elem.FlowUnitLabel),
                SortXMm: elem.XMm,
                SortYMm: elem.YMm,
                SortZMm: elem.ZMm,
                GroupedCount: 1,
                GroupedElementIds: [id]);
        }

        // Trace maximal contracted conduit+fitting chains between retained nodes (and open ends)
        var consumedLinks = new HashSet<(long A, long B)>();
        var edges = new List<SchematicGraphEdge>();
        var edgeCounter = 0;
        var openEndCounter = 0;

        foreach (var startId in retainedIds.OrderBy(x => x))
        {
            foreach (var firstNeighbor in adjacency[startId].OrderBy(x => x))
            {
                var firstLink = MakeLinkKey(startId, firstNeighbor);
                if (!consumedLinks.Add(firstLink))
                    continue;

                var chainElements = new List<MepModelElementSnapshot>();
                var prevId = startId;
                var currId = firstNeighbor;
                var chainVisited = new HashSet<long> { startId };

                while (!retainedIds.Contains(currId))
                {
                    if (!chainVisited.Add(currId))
                        break;

                    chainElements.Add(byId[currId]);

                    var nextCandidates = adjacency[currId]
                        .Where(n => n != prevId)
                        .OrderBy(n => n)
                        .ToList();

                    if (nextCandidates.Count == 0)
                        break;

                    var nextId = nextCandidates[0];
                    if (!consumedLinks.Add(MakeLinkKey(currId, nextId)))
                        break;

                    prevId = currId;
                    currId = nextId;
                }

                var fromNodeId = MakeElementNodeId(startId);
                string toNodeId;

                if (retainedIds.Contains(currId))
                {
                    toNodeId = MakeElementNodeId(currId);
                }
                else
                {
                    openEndCounter++;
                    var terminalElem = byId[currId];
                    var sysKey = ResolveElementSystemKey(terminalElem);
                    toNodeId = $"OPEN_{openEndCounter}_{terminalElem.ElementId}";
                    nodesByKey[toNodeId] = new SchematicGraphNode(
                        NodeId: toNodeId,
                        SourceElementId: terminalElem.ElementId,
                        SymbolKind: SchematicSymbolKind.OpenEnd,
                        Medium: terminalElem.Medium,
                        SystemKey: sysKey,
                        SystemDisplayName: ResolveSystemDisplayName(sysKey, systemsByKey),
                        Mark: $"OPEN #{terminalElem.ElementId}",
                        CategoryName: terminalElem.CategoryName,
                        FamilyAndType: terminalElem.FamilyAndType,
                        LevelName: NormalizeLevelName(terminalElem.LevelName),
                        LevelElevationMm: terminalElem.LevelElevationMm,
                        FlowDisplay: null,
                        FlowNumeric: null,
                        FlowUnitLabel: null,
                        SortXMm: terminalElem.XMm,
                        SortYMm: terminalElem.YMm,
                        SortZMm: terminalElem.ZMm,
                        GroupedCount: 1,
                        GroupedElementIds: [terminalElem.ElementId],
                        IsSynthetic: true);
                }

                edgeCounter++;
                edges.Add(BuildContractedEdge(
                    edgeId: $"E{edgeCounter}",
                    fromNode: nodesByKey[fromNodeId],
                    toNode: nodesByKey[toNodeId],
                    startElement: byId[startId],
                    endElement: byId[currId],
                    chainElements: chainElements,
                    systemsByKey: systemsByKey));
            }
        }

        // Preserve isolated single conduits (0 neighbors) as OpenEnd nodes so broken stray pipes/ducts stay visible
        foreach (var id in reachableIds.OrderBy(x => x))
        {
            if (retainedIds.Contains(id) || adjacency[id].Count > 0)
                continue;

            var stray = byId[id];
            var sysKey = ResolveElementSystemKey(stray);
            openEndCounter++;
            var openNodeId = $"OPEN_{openEndCounter}_{stray.ElementId}";
            nodesByKey[openNodeId] = new SchematicGraphNode(
                NodeId: openNodeId,
                SourceElementId: stray.ElementId,
                SymbolKind: SchematicSymbolKind.OpenEnd,
                Medium: stray.Medium,
                SystemKey: sysKey,
                SystemDisplayName: ResolveSystemDisplayName(sysKey, systemsByKey),
                Mark: $"OPEN #{stray.ElementId}",
                CategoryName: stray.CategoryName,
                FamilyAndType: stray.FamilyAndType,
                LevelName: NormalizeLevelName(stray.LevelName),
                LevelElevationMm: stray.LevelElevationMm,
                FlowDisplay: NormalizeString(stray.FlowDisplay),
                FlowNumeric: NormalizePositive(stray.FlowNumeric),
                FlowUnitLabel: NormalizeString(stray.FlowUnitLabel),
                SortXMm: stray.XMm,
                SortYMm: stray.YMm,
                SortZMm: stray.ZMm,
                GroupedCount: 1,
                GroupedElementIds: [stray.ElementId],
                IsSynthetic: true);
        }

        // Optionally group repeated branch terminals (AirTerminal, Sprinkler, PlumbingFixture -> e.g. "SAD x 12")
        if (opts.GroupRepeatedTerminals)
        {
            CollapseRepeatedBranchTerminals(nodesByKey, edges);
        }

        var levels = BuildOrderedLevels(nodesByKey.Values);

        var orderedNodes = nodesByKey.Values
            .OrderBy(n => n.LevelElevationMm ?? double.NegativeInfinity)
            .ThenBy(n => n.LevelName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => GetSymbolOrderRank(n.SymbolKind))
            .ThenBy(n => n.SortXMm)
            .ThenBy(n => n.Mark, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.SourceElementId)
            .ToList();

        return new MepSchematicGraph(orderedNodes, edges, levels, diagnostics, systemsByKey);
    }

    /// <summary>
    /// Collapses comb-style and star-style branch subtrees of identical leaf terminals
    /// (AirTerminal, Sprinkler, PlumbingFixture) on the same level and system into a single
    /// grouped terminal node (e.g., "SAD x 12", "SPR x 8"), summing flow when present.
    /// </summary>
    private static void CollapseRepeatedBranchTerminals(
        Dictionary<string, SchematicGraphNode> nodesByKey,
        List<SchematicGraphEdge> edges)
    {
        var groupCounter = 0;

        // Build adjacency map over the contracted graph
        Dictionary<string, List<SchematicGraphEdge>> BuildEdgeMap()
        {
            var map = new Dictionary<string, List<SchematicGraphEdge>>(StringComparer.Ordinal);
            foreach (var key in nodesByKey.Keys)
                map[key] = new List<SchematicGraphEdge>();

            foreach (var e in edges)
            {
                if (map.ContainsKey(e.FromNodeId))
                    map[e.FromNodeId].Add(e);
                if (e.ToNodeId != e.FromNodeId && map.ContainsKey(e.ToNodeId))
                    map[e.ToNodeId].Add(e);
            }
            return map;
        }

        static string OtherEnd(SchematicGraphEdge e, string nodeId) =>
            string.Equals(e.FromNodeId, nodeId, StringComparison.Ordinal) ? e.ToNodeId : e.FromNodeId;

        // Step A: Collapse pure-junction comb branches where every leaf off a branch junction
        // (same level & system) is a groupable terminal of the exact same (SymbolKind, GroupPrefix).
        bool changed;
        do
        {
            changed = false;
            var edgeMap = BuildEdgeMap();

            foreach (var junction in nodesByKey.Values
                         .Where(n => n.SymbolKind == SchematicSymbolKind.Junction)
                         .OrderBy(n => n.SourceElementId)
                         .ToList())
            {
                if (!nodesByKey.ContainsKey(junction.NodeId))
                    continue;

                var incident = edgeMap[junction.NodeId];
                if (incident.Count < 2)
                    continue;

                // Identify which neighbors are leaf groupable terminals on the same level
                var terminalLeaves = new List<(SchematicGraphNode Node, SchematicGraphEdge Edge, string Prefix)>();
                var nonLeafEdges = new List<SchematicGraphEdge>();

                foreach (var edge in incident)
                {
                    var neighborId = OtherEnd(edge, junction.NodeId);
                    if (!nodesByKey.TryGetValue(neighborId, out var neighbor))
                        continue;

                    if (IsGroupableTerminal(neighbor.SymbolKind)
                        && edgeMap[neighborId].Count == 1
                        && string.Equals(neighbor.LevelName, junction.LevelName, StringComparison.OrdinalIgnoreCase)
                        && !edge.IsRiser)
                    {
                        var prefix = SchematicClassifier.BuildTerminalGroupPrefix(neighbor.Mark, neighbor.FamilyAndType, neighbor.SymbolKind);
                        terminalLeaves.Add((neighbor, edge, prefix));
                    }
                    else
                    {
                        nonLeafEdges.Add(edge);
                    }
                }

                // Case A1: Junction has ONLY 1 upstream link + >= 2 identical terminal leaves -> replace whole junction + leaves with one grouped node
                if (nonLeafEdges.Count == 1 && terminalLeaves.Count >= 2)
                {
                    var first = terminalLeaves[0];
                    var allSameGroup = terminalLeaves.All(t =>
                        t.Node.SymbolKind == first.Node.SymbolKind
                        && string.Equals(t.Prefix, first.Prefix, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(t.Edge.SystemKey, first.Edge.SystemKey, StringComparison.OrdinalIgnoreCase));

                    if (allSameGroup)
                    {
                        var upstreamEdge = nonLeafEdges[0];
                        var upstreamNodeId = OtherEnd(upstreamEdge, junction.NodeId);
                        var groupedNode = CreateGroupedNode(++groupCounter, first.Prefix, terminalLeaves.Select(t => t.Node).ToList());

                        nodesByKey[groupedNode.NodeId] = groupedNode;

                        // Remove leaves, leaf edges, and the collapsed junction
                        foreach (var leaf in terminalLeaves)
                        {
                            nodesByKey.Remove(leaf.Node.NodeId);
                            edges.Remove(leaf.Edge);
                        }
                        nodesByKey.Remove(junction.NodeId);

                        // Redirect upstream edge to point directly to the grouped terminal node
                        var idx = edges.IndexOf(upstreamEdge);
                        if (idx >= 0)
                        {
                            var combinedIds = upstreamEdge.SourceElementIds
                                .Concat(terminalLeaves.SelectMany(t => t.Edge.SourceElementIds))
                                .Distinct()
                                .ToList();

                            edges[idx] = upstreamEdge with
                            {
                                FromNodeId = string.Equals(upstreamEdge.FromNodeId, junction.NodeId, StringComparison.Ordinal)
                                    ? groupedNode.NodeId
                                    : upstreamEdge.FromNodeId,
                                ToNodeId = string.Equals(upstreamEdge.ToNodeId, junction.NodeId, StringComparison.Ordinal)
                                    ? groupedNode.NodeId
                                    : upstreamEdge.ToNodeId,
                                FlowDisplay = groupedNode.FlowDisplay ?? upstreamEdge.FlowDisplay,
                                SourceElementIds = combinedIds
                            };
                        }

                        // Guard against dangling reference if upstream was somehow missing
                        _ = upstreamNodeId;
                        changed = true;
                        break;
                    }
                }

                // Case A2: Junction is on a comb chain (e.g. Upstream -> J1 -> J2 -> Leaf2, plus J1 -> Leaf1)
                // If J2 has already become a grouped terminal (degree 1) of the SAME prefix as Leaf1,
                // then J1 now has 1 upstream edge + 2 matching terminal leaves (Leaf1 + GroupedLeaf2),
                // which Case A1 automatically collapses on the next iteration!
                // Case A3: Parent node (Equipment / Damper / Valve / Junction with >1 non-leaf edges) has >=2 direct identical leaf terminals
                if (terminalLeaves.Count >= 2)
                {
                    var groupedByKey = terminalLeaves
                        .GroupBy(t => (t.Node.SymbolKind, Prefix: t.Prefix.ToUpperInvariant(), System: t.Edge.SystemKey.ToUpperInvariant()))
                        .Where(g => g.Count() >= 2)
                        .ToList();

                    foreach (var grp in groupedByKey)
                    {
                        var members = grp.ToList();
                        var groupedNode = CreateGroupedNode(++groupCounter, members[0].Prefix, members.Select(m => m.Node).ToList());
                        nodesByKey[groupedNode.NodeId] = groupedNode;

                        var templateEdge = members[0].Edge;
                        var combinedSourceIds = members.SelectMany(m => m.Edge.SourceElementIds).Distinct().ToList();

                        foreach (var m in members)
                        {
                            nodesByKey.Remove(m.Node.NodeId);
                            edges.Remove(m.Edge);
                        }

                        edges.Add(templateEdge with
                        {
                            EdgeId = $"{templateEdge.EdgeId}_GRP{groupCounter}",
                            FromNodeId = junction.NodeId,
                            ToNodeId = groupedNode.NodeId,
                            FlowDisplay = groupedNode.FlowDisplay ?? templateEdge.FlowDisplay,
                            SourceElementIds = combinedSourceIds
                        });

                        changed = true;
                    }

                    if (changed)
                        break;
                }
            }

            // Step B: Also group repeated identical leaf terminals hanging directly off non-junction parents (e.g. AHU / Damper / Valve)
            if (!changed)
            {
                foreach (var parent in nodesByKey.Values
                             .Where(n => n.SymbolKind != SchematicSymbolKind.Junction && !IsGroupableTerminal(n.SymbolKind))
                             .OrderBy(n => n.SourceElementId)
                             .ToList())
                {
                    if (!nodesByKey.ContainsKey(parent.NodeId))
                        continue;

                    var leafCandidates = new List<(SchematicGraphNode Node, SchematicGraphEdge Edge, string Prefix)>();
                    foreach (var edge in edgeMap[parent.NodeId])
                    {
                        var neighborId = OtherEnd(edge, parent.NodeId);
                        if (!nodesByKey.TryGetValue(neighborId, out var neighbor))
                            continue;

                        if (IsGroupableTerminal(neighbor.SymbolKind)
                            && edgeMap[neighborId].Count == 1
                            && string.Equals(neighbor.LevelName, parent.LevelName, StringComparison.OrdinalIgnoreCase)
                            && !edge.IsRiser)
                        {
                            var prefix = SchematicClassifier.BuildTerminalGroupPrefix(neighbor.Mark, neighbor.FamilyAndType, neighbor.SymbolKind);
                            leafCandidates.Add((neighbor, edge, prefix));
                        }
                    }

                    var groups = leafCandidates
                        .GroupBy(t => (t.Node.SymbolKind, Prefix: t.Prefix.ToUpperInvariant(), System: t.Edge.SystemKey.ToUpperInvariant()))
                        .Where(g => g.Count() >= 2)
                        .ToList();

                    foreach (var grp in groups)
                    {
                        var members = grp.ToList();
                        var groupedNode = CreateGroupedNode(++groupCounter, members[0].Prefix, members.Select(m => m.Node).ToList());
                        nodesByKey[groupedNode.NodeId] = groupedNode;

                        var templateEdge = members[0].Edge;
                        var combinedSourceIds = members.SelectMany(m => m.Edge.SourceElementIds).Distinct().ToList();

                        foreach (var m in members)
                        {
                            nodesByKey.Remove(m.Node.NodeId);
                            edges.Remove(m.Edge);
                        }

                        edges.Add(templateEdge with
                        {
                            EdgeId = $"{templateEdge.EdgeId}_GRP{groupCounter}",
                            FromNodeId = parent.NodeId,
                            ToNodeId = groupedNode.NodeId,
                            FlowDisplay = groupedNode.FlowDisplay ?? templateEdge.FlowDisplay,
                            SourceElementIds = combinedSourceIds
                        });

                        changed = true;
                    }

                    if (changed)
                        break;
                }
            }
        }
        while (changed);
    }

    private static SchematicGraphNode CreateGroupedNode(
        int groupIndex,
        string prefix,
        List<SchematicGraphNode> members)
    {
        var first = members[0];
        var totalCount = members.Sum(m => m.GroupedCount);
        var allElementIds = members
            .SelectMany(m => m.GroupedElementIds ?? [m.SourceElementId])
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        double? totalFlow = null;
        string? flowDisplay = null;
        var unitLabel = members.Select(m => m.FlowUnitLabel).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));

        if (members.All(m => m.FlowNumeric is > 0))
        {
            totalFlow = members.Sum(m => m.FlowNumeric!.Value);
            var resolvedUnit = string.IsNullOrWhiteSpace(unitLabel) ? "L/s" : unitLabel;
            flowDisplay = $"{totalFlow.Value.ToString("0.0", CultureInfo.InvariantCulture)} {resolvedUnit}";
        }

        return new SchematicGraphNode(
            NodeId: $"GRP_{groupIndex}_{first.SourceElementId}",
            SourceElementId: allElementIds[0],
            SymbolKind: first.SymbolKind,
            Medium: first.Medium,
            SystemKey: first.SystemKey,
            SystemDisplayName: first.SystemDisplayName,
            Mark: $"{prefix} x {totalCount}",
            CategoryName: first.CategoryName,
            FamilyAndType: first.FamilyAndType,
            LevelName: first.LevelName,
            LevelElevationMm: first.LevelElevationMm,
            FlowDisplay: flowDisplay,
            FlowNumeric: totalFlow,
            FlowUnitLabel: unitLabel,
            SortXMm: members.Average(m => m.SortXMm),
            SortYMm: members.Average(m => m.SortYMm),
            SortZMm: members.Average(m => m.SortZMm),
            GroupedCount: totalCount,
            GroupedElementIds: allElementIds,
            IsSynthetic: true);
    }

    private static bool IsGroupableTerminal(SchematicSymbolKind kind) =>
        kind is SchematicSymbolKind.AirTerminal
            or SchematicSymbolKind.Sprinkler
            or SchematicSymbolKind.PlumbingFixture;

    private static Dictionary<string, MepSystemDescriptor> BuildSystemRegistry(
        IReadOnlyList<MepModelElementSnapshot> elements,
        IReadOnlyList<MepSystemDescriptor>? explicitDescriptors)
    {
        var map = new Dictionary<string, MepSystemDescriptor>(StringComparer.OrdinalIgnoreCase);

        if (explicitDescriptors is not null)
        {
            foreach (var desc in explicitDescriptors)
            {
                if (!string.IsNullOrWhiteSpace(desc.SystemKey))
                    map.TryAdd(desc.SystemKey, desc);
            }
        }

        foreach (var elem in elements)
        {
            var key = ResolveElementSystemKey(elem);
            if (map.ContainsKey(key))
                continue;

            map[key] = new MepSystemDescriptor(
                SystemKey: key,
                SystemName: string.Equals(key, SchematicClassifier.UnknownSystemKey, StringComparison.Ordinal)
                    ? string.Empty
                    : key,
                SystemAbbreviation: elem.SystemAbbreviation?.Trim() ?? string.Empty,
                SystemClassification: elem.SystemClassification?.Trim() ?? string.Empty,
                Medium: elem.Medium);
        }

        return map;
    }

    private static List<SchematicDiagnosticIssue> CollectDiagnostics(Dictionary<long, MepModelElementSnapshot> byId)
    {
        var issues = new List<SchematicDiagnosticIssue>();
        var seenUnknown = new HashSet<long>();

        foreach (var elem in byId.Values.OrderBy(e => e.ElementId))
        {
            var mark = SchematicClassifier.NormalizeTagOrTbc(elem.Mark);
            var level = NormalizeLevelName(elem.LevelName);
            var sysName = string.IsNullOrWhiteSpace(elem.SystemName) ? SchematicClassifier.TbcText : elem.SystemName.Trim();

            var sysKey = ResolveElementSystemKey(elem);
            if (string.Equals(sysKey, SchematicClassifier.UnknownSystemKey, StringComparison.Ordinal)
                && seenUnknown.Add(elem.ElementId))
            {
                issues.Add(new SchematicDiagnosticIssue(
                    ElementId: elem.ElementId,
                    IssueType: SchematicDiagnosticIssueType.UnknownSystem,
                    Category: elem.CategoryName,
                    FamilyAndType: elem.FamilyAndType,
                    Mark: mark,
                    LevelName: level,
                    SystemName: sysName,
                    Details: "Element has no assigned MEP system."));
            }

            var unconnectedCount = 0;
            foreach (var conn in elem.Connectors)
            {
                var hasPhysicalTarget = conn.IsConnected && conn.ConnectedElementIds.Any(id => id != elem.ElementId);
                if (!hasPhysicalTarget)
                    unconnectedCount++;
            }

            if (unconnectedCount > 0)
            {
                issues.Add(new SchematicDiagnosticIssue(
                    ElementId: elem.ElementId,
                    IssueType: SchematicDiagnosticIssueType.UnconnectedConnector,
                    Category: elem.CategoryName,
                    FamilyAndType: elem.FamilyAndType,
                    Mark: mark,
                    LevelName: level,
                    SystemName: sysName,
                    Details: unconnectedCount == 1
                        ? "1 unconnected MEP connector."
                        : $"{unconnectedCount} unconnected MEP connectors."));
            }
        }

        return issues
            .OrderBy(i => i.IssueType)
            .ThenBy(i => i.ElementId)
            .ToList();
    }

    private static Dictionary<long, HashSet<long>> BuildPhysicalAdjacency(Dictionary<long, MepModelElementSnapshot> byId)
    {
        var adjacency = new Dictionary<long, HashSet<long>>(byId.Count);
        foreach (var id in byId.Keys)
            adjacency[id] = new HashSet<long>();

        foreach (var elem in byId.Values)
        {
            foreach (var conn in elem.Connectors)
            {
                if (!conn.IsConnected)
                    continue;

                foreach (var targetId in conn.ConnectedElementIds)
                {
                    if (targetId == elem.ElementId || !byId.ContainsKey(targetId))
                        continue;

                    adjacency[elem.ElementId].Add(targetId);
                    adjacency[targetId].Add(elem.ElementId);
                }
            }
        }

        return adjacency;
    }

    private static List<long> TraverseAllWithVisited(
        Dictionary<long, MepModelElementSnapshot> byId,
        Dictionary<long, HashSet<long>> adjacency)
    {
        var orderedSeeds = byId.Values
            .OrderBy(e => e.ElementRole == SchematicElementRole.DeviceOrEquipment ? 0 : 1)
            .ThenBy(e => e.ElementId)
            .Select(e => e.ElementId)
            .ToList();

        var visited = new HashSet<long>(byId.Count);
        var order = new List<long>(byId.Count);
        var queue = new Queue<long>();

        foreach (var seed in orderedSeeds)
        {
            if (!visited.Add(seed))
                continue;

            queue.Enqueue(seed);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                order.Add(current);

                foreach (var next in adjacency[current].OrderBy(x => x))
                {
                    if (visited.Add(next))
                        queue.Enqueue(next);
                }
            }
        }

        return order;
    }

    private static void EnsureEveryComponentHasAnchor(
        List<long> reachableIds,
        Dictionary<long, MepModelElementSnapshot> byId,
        Dictionary<long, HashSet<long>> adjacency,
        HashSet<long> retainedIds)
    {
        var seen = new HashSet<long>();
        var queue = new Queue<long>();

        foreach (var id in reachableIds)
        {
            if (!seen.Add(id))
                continue;

            var component = new List<long>();
            queue.Enqueue(id);
            while (queue.Count > 0)
            {
                var curr = queue.Dequeue();
                component.Add(curr);
                foreach (var n in adjacency[curr])
                {
                    if (seen.Add(n))
                        queue.Enqueue(n);
                }
            }

            if (component.Count <= 1)
                continue;

            if (!component.Any(retainedIds.Contains))
            {
                var anchor = component
                    .OrderBy(cid => adjacency[cid].Count == 1 ? 0 : 1)
                    .ThenBy(cid => byId[cid].ElementId)
                    .First();
                retainedIds.Add(anchor);
            }
        }
    }

    private static SchematicGraphEdge BuildContractedEdge(
        string edgeId,
        SchematicGraphNode fromNode,
        SchematicGraphNode toNode,
        MepModelElementSnapshot startElement,
        MepModelElementSnapshot endElement,
        List<MepModelElementSnapshot> chainElements,
        Dictionary<string, MepSystemDescriptor> systemsByKey)
    {
        var sourceIds = chainElements.Select(e => e.ElementId).ToList();
        if (sourceIds.Count == 0)
        {
            sourceIds.Add(startElement.ElementId);
            if (endElement.ElementId != startElement.ElementId)
                sourceIds.Add(endElement.ElementId);
        }

        var conduits = chainElements.Where(e => e.ElementRole == SchematicElementRole.Conduit).ToList();

        var medium = conduits.Select(e => e.Medium).FirstOrDefault(m => m != MepMedium.Unknown);
        if (medium == MepMedium.Unknown)
            medium = chainElements.Select(e => e.Medium).FirstOrDefault(m => m != MepMedium.Unknown);
        if (medium == MepMedium.Unknown)
            medium = startElement.Medium != MepMedium.Unknown ? startElement.Medium : endElement.Medium;

        var sysKey = ResolveChainSystemKey(conduits, chainElements, startElement, endElement);
        var sysDisplay = ResolveSystemDisplayName(sysKey, systemsByKey);
        systemsByKey.TryGetValue(sysKey, out var sysDesc);

        var isDrain = medium == MepMedium.Piping && SchematicClassifier.IsDrainOrSanitarySystem(
            sysDesc?.SystemName ?? sysDisplay,
            sysDesc?.SystemAbbreviation,
            sysDesc?.SystemClassification);

        // Size & Flow strictly from model parameters (project-unit display string); never guessed.
        var sizeDisplay = conduits.Select(e => NormalizeString(e.SizeDisplay)).FirstOrDefault(s => s is not null)
            ?? chainElements.Select(e => NormalizeString(e.SizeDisplay)).FirstOrDefault(s => s is not null)
            ?? FindConnectingSize(startElement, endElement);

        var flowDisplay = conduits
            .OrderByDescending(e => e.FlowNumeric ?? 0)
            .Select(e => NormalizeString(e.FlowDisplay))
            .FirstOrDefault(s => s is not null)
            ?? chainElements
                .OrderByDescending(e => e.FlowNumeric ?? 0)
                .Select(e => NormalizeString(e.FlowDisplay))
                .FirstOrDefault(s => s is not null)
            ?? FindConnectingFlow(startElement, endElement);

        var slopeDisplay = conduits.Select(e => NormalizeString(e.SlopeDisplay)).FirstOrDefault(s => s is not null)
            ?? chainElements.Select(e => NormalizeString(e.SlopeDisplay)).FirstOrDefault(s => s is not null);

        var crossesLevels = !string.Equals(fromNode.LevelName, toNode.LevelName, StringComparison.OrdinalIgnoreCase);
        var hasVerticalConduit = conduits.Any(e =>
            Math.Abs(e.EndZMm - e.StartZMm) >= RiserVerticalThresholdMm
            && Math.Abs(e.EndZMm - e.StartZMm) >= e.HorizontalLengthMm);

        return new SchematicGraphEdge(
            EdgeId: edgeId,
            FromNodeId: fromNode.NodeId,
            ToNodeId: toNode.NodeId,
            Medium: medium,
            SystemKey: sysKey,
            SystemDisplayName: sysDisplay,
            SizeDisplay: sizeDisplay,
            FlowDisplay: flowDisplay,
            SlopeDisplay: slopeDisplay,
            IsDrainSystem: isDrain,
            IsRiser: crossesLevels || hasVerticalConduit,
            SourceElementIds: sourceIds);
    }

    private static string ResolveElementSystemKey(MepModelElementSnapshot elem)
    {
        if (!string.IsNullOrWhiteSpace(elem.SystemName))
            return elem.SystemName.Trim();

        foreach (var c in elem.Connectors)
        {
            if (!string.IsNullOrWhiteSpace(c.SystemName))
                return c.SystemName.Trim();
        }

        return SchematicClassifier.UnknownSystemKey;
    }

    private static string ResolveChainSystemKey(
        List<MepModelElementSnapshot> conduits,
        List<MepModelElementSnapshot> chainElements,
        MepModelElementSnapshot startElement,
        MepModelElementSnapshot endElement)
    {
        foreach (var c in conduits)
        {
            var key = ResolveElementSystemKey(c);
            if (!string.Equals(key, SchematicClassifier.UnknownSystemKey, StringComparison.Ordinal))
                return key;
        }

        foreach (var item in chainElements)
        {
            var key = ResolveElementSystemKey(item);
            if (!string.Equals(key, SchematicClassifier.UnknownSystemKey, StringComparison.Ordinal))
                return key;
        }

        foreach (var conn in startElement.Connectors)
        {
            if (conn.ConnectedElementIds.Contains(endElement.ElementId) && !string.IsNullOrWhiteSpace(conn.SystemName))
                return conn.SystemName.Trim();
        }

        var startKey = ResolveElementSystemKey(startElement);
        if (!string.Equals(startKey, SchematicClassifier.UnknownSystemKey, StringComparison.Ordinal))
            return startKey;

        return ResolveElementSystemKey(endElement);
    }

    private static string ResolveSystemDisplayName(string sysKey, Dictionary<string, MepSystemDescriptor> systemsByKey)
    {
        if (string.Equals(sysKey, SchematicClassifier.UnknownSystemKey, StringComparison.Ordinal))
            return string.Empty;

        if (systemsByKey.TryGetValue(sysKey, out var desc))
        {
            if (!string.IsNullOrWhiteSpace(desc.SystemAbbreviation))
                return desc.SystemAbbreviation.Trim();
            if (!string.IsNullOrWhiteSpace(desc.SystemName))
                return desc.SystemName.Trim();
        }

        return sysKey;
    }

    private static string? FindConnectingSize(MepModelElementSnapshot a, MepModelElementSnapshot b)
    {
        foreach (var c in a.Connectors)
        {
            if (c.ConnectedElementIds.Contains(b.ElementId) && !string.IsNullOrWhiteSpace(c.SizeDisplay))
                return c.SizeDisplay.Trim();
        }
        return NormalizeString(a.SizeDisplay) ?? NormalizeString(b.SizeDisplay);
    }

    private static string? FindConnectingFlow(MepModelElementSnapshot a, MepModelElementSnapshot b)
    {
        foreach (var c in a.Connectors)
        {
            if (c.ConnectedElementIds.Contains(b.ElementId) && !string.IsNullOrWhiteSpace(c.FlowDisplay))
                return c.FlowDisplay.Trim();
        }
        return null;
    }

    private static List<SchematicLevelInfo> BuildOrderedLevels(IEnumerable<SchematicGraphNode> nodes)
    {
        var grouped = nodes
            .GroupBy(n => n.LevelName, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Name = g.First().LevelName,
                Elevation = g.Where(n => n.LevelElevationMm.HasValue).Select(n => n.LevelElevationMm!.Value).DefaultIfEmpty().FirstOrDefault(),
                HasElevation = g.Any(n => n.LevelElevationMm.HasValue)
            })
            .OrderBy(x => x.HasElevation ? 0 : 1)
            .ThenBy(x => x.HasElevation ? x.Elevation : 0.0)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new List<SchematicLevelInfo>(grouped.Count);
        for (var i = 0; i < grouped.Count; i++)
        {
            result.Add(new SchematicLevelInfo(
                LevelName: grouped[i].Name,
                ElevationMm: grouped[i].HasElevation ? grouped[i].Elevation : null,
                BandIndex: i));
        }

        return result;
    }

    private static int GetSymbolOrderRank(SchematicSymbolKind kind) => kind switch
    {
        SchematicSymbolKind.Equipment => 0,
        SchematicSymbolKind.Pump => 1,
        SchematicSymbolKind.Fan => 2,
        SchematicSymbolKind.Valve => 3,
        SchematicSymbolKind.Damper => 4,
        SchematicSymbolKind.AirTerminal => 5,
        SchematicSymbolKind.Sprinkler => 6,
        SchematicSymbolKind.PlumbingFixture => 7,
        SchematicSymbolKind.GenericBox => 8,
        SchematicSymbolKind.Junction => 9,
        SchematicSymbolKind.OpenEnd => 10,
        _ => 11
    };

    private static string MakeElementNodeId(long elementId) => $"EL_{elementId}";

    private static (long A, long B) MakeLinkKey(long id1, long id2) =>
        id1 <= id2 ? (id1, id2) : (id2, id1);

    private static string NormalizeLevelName(string? levelName) =>
        string.IsNullOrWhiteSpace(levelName) ? UnassignedLevelName : levelName.Trim();

    private static string? NormalizeString(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static double? NormalizePositive(double? value) =>
        value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value) && value.Value > 0
            ? value.Value
            : null;
}
