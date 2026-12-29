namespace AcmvDoc.Core.Schematic;

/// <summary>A connection drawn as part of a tree: straight on from the parent, or down a trunk beside it.</summary>
internal sealed record SchematicBranch(SchematicGraphEdge Edge, string ParentId, string ChildId, int TrunkIndex);

/// <summary>Row and column of every node in a tree. Row 0 is the top row of its level.</summary>
internal sealed record SchematicPlacement(
    IReadOnlyDictionary<string, (int Row, int Column)> Cells,
    IReadOnlyList<SchematicBranch> Branches,
    IReadOnlyList<SchematicGraphEdge> OtherEdges,
    IReadOnlyDictionary<string, List<string>> LooseNodesByLevel);

/// <summary>
/// Orders the nodes of each level as trees that read from left (source) to right (terminals): the longest
/// run stays on the parent's row and every other branch gets rows of its own below it. No two branches can
/// share a line, so each connection can be followed. Connections that are not part of a tree (risers between
/// levels, loops, a second system between the same equipment) are returned separately.
/// </summary>
internal static class SchematicTreePlacer
{
    private sealed record Tree(
        List<string> Visit,
        Dictionary<string, List<(string Child, SchematicGraphEdge Edge)>> Children);

    public static SchematicPlacement Place(MepSchematicGraph graph)
    {
        var nodes = graph.Nodes.ToDictionary(n => n.NodeId, StringComparer.Ordinal);
        var order = graph.Nodes.Select((n, i) => (n.NodeId, i)).ToDictionary(p => p.NodeId, p => p.i, StringComparer.Ordinal);
        var edges = graph.Edges.Where(e => nodes.ContainsKey(e.FromNodeId) && nodes.ContainsKey(e.ToNodeId)).ToList();

        bool SameLevel(SchematicGraphEdge e) =>
            string.Equals(nodes[e.FromNodeId].LevelName, nodes[e.ToNodeId].LevelName, StringComparison.OrdinalIgnoreCase);

        var neighbours = edges
            .Where(e => e.FromNodeId != e.ToNodeId && SameLevel(e))
            .SelectMany(e => new[] { (Node: e.FromNodeId, Other: e.ToNodeId, Edge: e), (Node: e.ToNodeId, Other: e.FromNodeId, Edge: e) })
            .ToLookup(l => l.Node, l => (l.Other, l.Edge), StringComparer.Ordinal);
        var feeds = edges.ToLookup(e => e.ToNodeId, StringComparer.Ordinal);
        var riserEnds = edges.Where(e => !SameLevel(e)).SelectMany(e => new[] { e.FromNodeId, e.ToNodeId }).ToHashSet(StringComparer.Ordinal);

        // A tree starts at a source: equipment first (a panel nothing feeds before a fed one), else where a riser arrives.
        var roots = graph.Nodes
            .OrderBy(n => IsSource(n.SymbolKind) ? 0 : 1)
            .ThenBy(n => n.SymbolKind is SchematicSymbolKind.Panel or SchematicSymbolKind.Controller ? feeds[n.NodeId].Count() : 0)
            .ThenBy(n => riserEnds.Contains(n.NodeId) ? 0 : 1)
            .ThenBy(n => order[n.NodeId]);

        var cells = new Dictionary<string, (int Row, int Column)>(StringComparer.Ordinal);
        var branches = new List<SchematicBranch>();
        var rowsUsed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var loose = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        foreach (var root in roots)
        {
            if (!visited.Add(root.NodeId))
                continue;

            var tree = Walk(root.NodeId, neighbours, visited, order);
            if (tree.Visit.Count == 1)
            {
                if (!loose.TryGetValue(root.LevelName, out var list))
                    loose[root.LevelName] = list = [];
                list.Add(root.NodeId);
                continue;
            }

            var firstRow = rowsUsed.GetValueOrDefault(root.LevelName);
            rowsUsed[root.LevelName] = firstRow + AssignCells(tree, firstRow, cells, branches);
        }

        var drawn = branches.Select(b => b.Edge).ToHashSet(ReferenceEqualityComparer.Instance);
        return new SchematicPlacement(cells, branches, edges.Where(e => !drawn.Contains(e)).ToList(), loose);
    }

    private static bool IsSource(SchematicSymbolKind kind) => kind is
        SchematicSymbolKind.Equipment or SchematicSymbolKind.Pump or SchematicSymbolKind.Fan
        or SchematicSymbolKind.Panel or SchematicSymbolKind.Controller;

    private static Tree Walk(
        string root,
        ILookup<string, (string Other, SchematicGraphEdge Edge)> neighbours,
        HashSet<string> visited,
        Dictionary<string, int> order)
    {
        var visit = new List<string> { root };
        var children = new Dictionary<string, List<(string Child, SchematicGraphEdge Edge)>>(StringComparer.Ordinal);
        for (var i = 0; i < visit.Count; i++)
        {
            var own = children[visit[i]] = [];
            foreach (var (other, edge) in neighbours[visit[i]].OrderBy(l => order[l.Other]))
            {
                if (!visited.Add(other))
                    continue;
                own.Add((other, edge));
                visit.Add(other);
            }
        }
        return new Tree(visit, children);
    }

    /// <summary>Returns the number of rows used. Works on lists, not recursion: a duct main can be thousands of parts long.</summary>
    private static int AssignCells(
        Tree tree,
        int firstRow,
        Dictionary<string, (int Row, int Column)> cells,
        List<SchematicBranch> branches)
    {
        var length = new Dictionary<string, int>(StringComparer.Ordinal);
        var rows = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in Enumerable.Reverse(tree.Visit))
        {
            var own = tree.Children[id];
            length[id] = own.Count == 0 ? 1 : 1 + own.Max(c => length[c.Child]);
            rows[id] = Math.Max(1, own.Sum(c => rows[c.Child]));
        }

        cells[tree.Visit[0]] = (firstRow, 0);
        foreach (var id in tree.Visit)
        {
            var (row, column) = cells[id];
            var own = tree.Children[id].OrderByDescending(c => length[c.Child]).ToList();
            var systems = own.Select(c => c.Edge.SystemKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var (child, edge) in own)
            {
                cells[child] = (row, column + 1);
                branches.Add(new SchematicBranch(edge, id, child, systems.FindIndex(s => string.Equals(s, edge.SystemKey, StringComparison.OrdinalIgnoreCase))));
                row += rows[child];
            }
        }
        return rows[tree.Visit[0]];
    }
}
