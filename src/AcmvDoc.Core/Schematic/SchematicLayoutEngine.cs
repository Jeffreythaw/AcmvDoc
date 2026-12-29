using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Schematic;

/// <summary>
/// Unified 2D MEP schematic layout engine (coordinates in mm at 1:1 Drafting View scale).
/// Supports any combination of piping and ductwork systems drawn together:
/// - One horizontal band per level, sorted by elevation, as high as its rows need
/// - Inside a band every network reads left to right as a tree, so each connection can be followed
/// - Risers and loop connections run in their own columns left of the trees
/// - Pure detail-line, arc, filled-region, and text symbols (no external families):
///   Equipment, Pump, Fan, Valve, Damper, AirTerminal, Sprinkler, PlumbingFixture, GenericBox, Junction, OpenEnd
/// - Guaranteed zero overlapping equipment bounding boxes and all curve segments >= 3.0 mm
/// </summary>
public static class SchematicLayoutEngine
{
    public const double LevelLabelWidthMm = 48.0;
    public const double RiserColumnStartXMm = 56.0;
    public const double RiserColumnSpacingMm = 4.0;
    public const double TreeStartGapMm = 8.0;
    public const double TrunkSpacingMm = 3.5;
    public const double TrackSpacingMm = 3.5;
    public const double RowGapMm = 3.0;
    public const double BandMarginMm = 6.0;
    public const double MinimumBandHeightMm = 34.0;
    public const double LooseNodeGapMm = 8.0;
    public const double LooseRowWidthMm = 420.0;
    public const double MinimumWidthMm = 270.0;
    public const double EdgeLabelHeightMm = 2.0;
    public const double RightMarginMm = 26.0;
    public const double MinSegmentLengthMm = 3.0;

    public static MepSchematicLayout ComputeLayout(
        MepSchematicGraph graph,
        AcmvDocConfig? config = null,
        string? title = null,
        SchematicLayoutOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var layoutOpts = options ?? new SchematicLayoutOptions();
        var resolvedTitle = string.IsNullOrWhiteSpace(title)
            ? "MEP SYSTEM SCHEMATIC"
            : title.Trim();

        var lineStyles = new Dictionary<string, SchematicResolvedLineStyle>(StringComparer.OrdinalIgnoreCase)
        {
            [SchematicClassifier.StyleKeyEquipment] = SchematicClassifier.BuildEquipmentLineStyle(config),
            [SchematicClassifier.StyleKeyGrid] = SchematicClassifier.BuildGridLineStyle(config),
            [SchematicClassifier.StyleKeyAlert] = SchematicClassifier.BuildAlertLineStyle()
        };

        if (graph.IsEmpty)
        {
            return new MepSchematicLayout(
                Title: resolvedTitle,
                LineStyles: lineStyles,
                LegendStyles: Array.Empty<SchematicResolvedLineStyle>(),
                LevelBands: Array.Empty<SchematicLevelBand>(),
                PlacedNodes: Array.Empty<PlacedSchematicNode>(),
                Lines: Array.Empty<SchematicLineSegment>(),
                Arcs: Array.Empty<SchematicArcPrimitive>(),
                FilledRegions: Array.Empty<SchematicFilledRegionPrimitive>(),
                Texts: Array.Empty<SchematicTextPrimitive>(),
                TotalWidthMm: 0,
                TotalHeightMm: 0);
        }

        // 1. Resolve line style for every active system in the graph (config first, Revit system type fallback)
        var activeSystemKeys = graph.Edges.Select(e => e.SystemKey)
            .Concat(graph.Nodes.Select(n => n.SystemKey))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => string.Equals(k, SchematicClassifier.UnknownSystemKey, StringComparison.Ordinal) ? 1 : 0)
            .ThenBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var legendStyles = new List<SchematicResolvedLineStyle>();
        foreach (var sysKey in activeSystemKeys)
        {
            var descriptor = graph.Systems.TryGetValue(sysKey, out var found)
                ? found
                : new MepSystemDescriptor(sysKey, sysKey == SchematicClassifier.UnknownSystemKey ? string.Empty : sysKey, string.Empty, string.Empty, MepMedium.Unknown);

            var resolved = SchematicClassifier.ResolveSystemLineStyle(descriptor, config);
            lineStyles[sysKey] = resolved;
            legendStyles.Add(resolved);
        }

        // 2. Place nodes as left-to-right trees, then measure each symbol with its texts to size rows and columns
        var placement = SchematicTreePlacer.Place(graph);
        var nodesById = graph.Nodes.ToDictionary(n => n.NodeId, StringComparer.Ordinal);
        var sizes = graph.Nodes.ToDictionary(n => n.NodeId, n => Measure(n, IsBroken(n, layoutOpts)), StringComparer.Ordinal);
        var rowPlan = PlanRows(graph, placement, nodesById, sizes);

        // 3. Risers and loop connections share the zone left of the trees; vertical runs that would touch get their own column
        var routes = BuildRoutes(placement.OtherEdges, rowPlan);
        var treeStartX = RiserColumnStartXMm + routes.Select(r => r.Column + 1).DefaultIfEmpty(0).Max() * RiserColumnSpacingMm + TreeStartGapMm;

        // 4. Column positions: node, its label, the trunk, then room for the size and flow text of the next connection
        var (columnX, trunkX) = PlanColumns(placement, sizes, treeStartX);
        var placedByNodeId = PlaceNodes(placement, nodesById, rowPlan, columnX, treeStartX);
        var placedNodes = graph.Nodes.Where(n => placedByNodeId.ContainsKey(n.NodeId)).Select(n => placedByNodeId[n.NodeId]).ToList();
        var levelBands = rowPlan.Bands;
        var maxRightX = Math.Max(MinimumWidthMm, RightMarginMm + placedNodes
            .Select(n => n.Bounds.LeftMm + sizes[n.Node.NodeId].Width)
            .Concat(routes.Select(r => placedByNodeId[r.Edge.FromNodeId].Bounds.RightMm + EdgeLabelWidth(r.Edge)))
            .DefaultIfEmpty(0).Max());

        var lines = new List<SchematicLineSegment>();
        var arcs = new List<SchematicArcPrimitive>();
        var filledRegions = new List<SchematicFilledRegionPrimitive>();
        var texts = new List<SchematicTextPrimitive>();

        // 5. Draw level band dividers and level labels
        foreach (var band in levelBands)
        {
            AddSegment(lines, new(0, band.BottomYMm), new(maxRightX, band.BottomYMm), SchematicClassifier.StyleKeyGrid, $"BAND_{band.Level.BandIndex}");

            var elevText = band.Level.ElevationMm.HasValue
                ? $"EL {band.Level.ElevationMm.Value / 1000.0:+0.00;-0.00;0.00} m"
                : $"EL {SchematicClassifier.TbcText}";
            var centerY = (band.BottomYMm + band.TopYMm) * 0.5;

            texts.Add(new SchematicTextPrimitive(new(4.0, centerY + 5.0), band.Level.LevelName, 3.2, true, $"LEVEL_{band.Level.BandIndex}"));
            texts.Add(new SchematicTextPrimitive(new(4.0, centerY - 2.0), elevText, 2.2, false, $"LEVEL_EL_{band.Level.BandIndex}"));
        }

        var topBandY = levelBands.Select(l => l.TopYMm).DefaultIfEmpty(0).Max();
        AddSegment(lines, new(0, topBandY), new(maxRightX, topBandY), SchematicClassifier.StyleKeyGrid, "BAND_TOP");
        AddSegment(lines, new(LevelLabelWidthMm, 0), new(LevelLabelWidthMm, topBandY), SchematicClassifier.StyleKeyGrid, "LEVEL_DIVIDER");

        // 6. Draw all node symbols
        foreach (var placed in placedNodes)
            EmitNodeSymbol(placed, IsBroken(placed.Node, layoutOpts), lines, arcs, filledRegions, texts);

        // 7a. Tree connections: straight on, or down a trunk beside the parent and across to the child
        foreach (var branch in placement.Branches)
        {
            var parent = placedByNodeId[branch.ParentId].Bounds;
            var child = placedByNodeId[branch.ChildId].Bounds;
            var trunk = trunkX[placement.Cells[branch.ParentId].Column] + branch.TrunkIndex * TrunkSpacingMm;
            var startY = parent.CenterYMm - Math.Min(branch.TrunkIndex * 1.5, parent.HeightMm * 0.4);
            EmitPolyline(
                lines,
                Math.Abs(startY - child.CenterYMm) < 0.01
                    ? [new(parent.RightMm, startY), new(child.LeftMm, startY)]
                    : [new(parent.RightMm, startY), new(trunk, startY), new(trunk, child.CenterYMm), new(child.LeftMm, child.CenterYMm)],
                branch.Edge.SystemKey,
                branch.Edge.EdgeId);
            texts.Add(EdgeLabel(branch.Edge, new(child.LeftMm - EdgeLabelWidth(branch.Edge) - 2.0, child.CenterYMm + 3.6)));
        }

        // 7b. Risers and loops: up to a track above the row, across to the riser zone, along it and back in
        foreach (var route in routes)
        {
            var from = placedByNodeId[route.Edge.FromNodeId].Bounds;
            var to = placedByNodeId[route.Edge.ToNodeId].Bounds;
            var fromX = from.LeftMm + from.WidthMm * route.FromShare;
            var toX = to.LeftMm + to.WidthMm * route.ToShare;
            var riserX = RiserColumnStartXMm + route.Column * RiserColumnSpacingMm;
            EmitPolyline(
                lines,
                [
                    new(fromX, from.TopMm), new(fromX, route.FromY), new(riserX, route.FromY),
                    new(riserX, route.ToY), new(toX, route.ToY), new(toX, to.TopMm)
                ],
                route.Edge.SystemKey,
                route.Edge.EdgeId);
            texts.Add(EdgeLabel(route.Edge, new(from.RightMm + 1.0, route.FromY + 1.5)));
        }

        // 8. Title banner + dynamic legend covering ALL drawn systems + optional disclaimer / INCOMPLETE banner
        var legendRows = Math.Max(2, legendStyles.Count);
        var extraBannerRows = (layoutOpts.MarkIncomplete ? 1 : 0)
            + (!string.IsNullOrWhiteSpace(layoutOpts.CoordinationDisclaimer) ? 1 : 0);
        var headerHeight = Math.Max(28.0 + extraBannerRows * 8.0, 14.0 + legendRows * 7.0);
        var totalHeight = topBandY + headerHeight;
        EmitHeaderAndLegend(resolvedTitle, topBandY, headerHeight, maxRightX, legendStyles, layoutOpts, lines, texts);

        return new MepSchematicLayout(
            Title: resolvedTitle,
            LineStyles: lineStyles,
            LegendStyles: legendStyles,
            LevelBands: levelBands,
            PlacedNodes: placedNodes,
            Lines: lines,
            Arcs: arcs,
            FilledRegions: filledRegions,
            Texts: texts,
            TotalWidthMm: maxRightX,
            TotalHeightMm: totalHeight);
    }

    private static (double WidthMm, double HeightMm) GetSymbolDimensionsMm(SchematicSymbolKind kind) => kind switch
    {
        SchematicSymbolKind.Equipment => (26.0, 14.0),
        SchematicSymbolKind.Pump => (12.0, 12.0),
        SchematicSymbolKind.Fan => (12.0, 12.0),
        SchematicSymbolKind.Valve => (10.0, 6.0),
        SchematicSymbolKind.Damper => (12.0, 8.0),
        SchematicSymbolKind.AirTerminal => (12.0, 10.0),
        SchematicSymbolKind.Sprinkler => (10.0, 10.0),
        SchematicSymbolKind.PlumbingFixture => (16.0, 10.0),
        SchematicSymbolKind.Panel => (28.0, 14.0),
        SchematicSymbolKind.ElectricalLoad => (20.0, 10.0),
        SchematicSymbolKind.Controller => (26.0, 14.0),
        SchematicSymbolKind.BmsPoint => (24.0, 10.0),
        SchematicSymbolKind.GenericBox => (22.0, 12.0),
        SchematicSymbolKind.Junction => (4.0, 4.0),
        SchematicSymbolKind.OpenEnd => (8.0, 6.0),
        _ => (20.0, 12.0)
    };

    /// <summary>Room a symbol and its texts take, measured from the left edge and the centre line of the symbol.</summary>
    private sealed record NodeSize(double Width, double Above, double Below);

    /// <summary>One end of a riser or loop connection: how far along the node's top it leaves, and the height it runs at.</summary>
    private sealed record RouteEnd(double Share, double TrackY);

    private sealed record Route(SchematicGraphEdge Edge, double FromShare, double FromY, double ToShare, double ToY, int Column);

    private sealed record RowPlan(
        IReadOnlyList<SchematicLevelBand> Bands,
        IReadOnlyDictionary<string, double> CenterY,
        IReadOnlyDictionary<string, double> LooseX,
        IReadOnlyDictionary<(string EdgeId, bool IsTo), RouteEnd> RouteEnds);

    private static bool IsBroken(SchematicGraphNode node, SchematicLayoutOptions options) =>
        options.MarkIncomplete
        && (node.SymbolKind == SchematicSymbolKind.OpenEnd || options.BrokenElementIds?.Contains(node.SourceElementId) == true);

    // Bold Arial at Revit's text height; a little wide on purpose, so that texts do not touch.
    private static double TextWidth(string text, double heightMm) => text.Length * heightMm * 0.8;

    private static double EdgeLabelWidth(SchematicGraphEdge edge) => TextWidth(SchematicClassifier.FormatEdgeCallout(edge), EdgeLabelHeightMm);

    private static SchematicTextPrimitive EdgeLabel(SchematicGraphEdge edge, SchematicPointMm position) =>
        new(position, SchematicClassifier.FormatEdgeCallout(edge), EdgeLabelHeightMm, false, $"LBL_{edge.EdgeId}");

    private static NodeSize Measure(SchematicGraphNode node, bool isBroken)
    {
        var (w, h) = GetSymbolDimensionsMm(node.SymbolKind);
        var lines = new List<SchematicLineSegment>();
        var texts = new List<SchematicTextPrimitive>();
        EmitNodeSymbol(new PlacedSchematicNode(node, new SchematicRectMm(0, -h * 0.5, w, h * 0.5), 0), isBroken, lines, [], [], texts);

        var ys = lines.SelectMany(l => new[] { l.Start.YMm, l.End.YMm })
            .Concat(texts.SelectMany(t => new[] { t.Position.YMm, t.Position.YMm - t.HeightMm * 1.5 }))
            .Append(h * 0.5).Append(-h * 0.5).ToList();
        var right = texts.Where(t => !t.SourceRef.StartsWith("INC_", StringComparison.Ordinal))
            .Select(t => t.Position.XMm + TextWidth(t.Text, t.HeightMm)).Append(w).Max();
        return new NodeSize(right, ys.Max(), -ys.Min());
    }

    /// <summary>Stacks levels bottom-up and rows top-down. Every riser or loop end in a row gets a track of its own above that row.</summary>
    private static RowPlan PlanRows(
        MepSchematicGraph graph,
        SchematicPlacement placement,
        Dictionary<string, SchematicGraphNode> nodesById,
        Dictionary<string, NodeSize> sizes)
    {
        var endsByNode = placement.OtherEdges
            .SelectMany(e => new[] { (Node: e.FromNodeId, Ref: (e.EdgeId, IsTo: false)), (Node: e.ToNodeId, Ref: (e.EdgeId, IsTo: true)) })
            .ToLookup(e => e.Node, e => e.Ref, StringComparer.Ordinal);
        var treeNodes = placement.Cells.ToLookup(c => nodesById[c.Key].LevelName, StringComparer.OrdinalIgnoreCase);
        var bands = new List<SchematicLevelBand>(graph.Levels.Count);
        var centerY = new Dictionary<string, double>(StringComparer.Ordinal);
        var looseX = new Dictionary<string, double>(StringComparer.Ordinal);
        var routeEnds = new Dictionary<(string EdgeId, bool IsTo), RouteEnd>();
        var bottom = 0.0;

        foreach (var level in graph.Levels)
        {
            var rows = treeNodes[level.LevelName]
                .GroupBy(c => c.Value.Row)
                .OrderBy(g => g.Key)
                .Select(g => g.OrderBy(c => c.Value.Column).Select(c => c.Key).ToList())
                .Concat(LooseRows(placement.LooseNodesByLevel.GetValueOrDefault(level.LevelName, []), sizes, looseX))
                .Select(row => (
                    Nodes: row,
                    Above: row.Max(id => sizes[id].Above) + MinSegmentLengthMm,
                    Tracks: row.Sum(id => endsByNode[id].Count()),
                    Below: row.Max(id => sizes[id].Below) + RowGapMm))
                .ToList();

            var height = 2 * BandMarginMm + rows.Sum(r => r.Above + r.Tracks * TrackSpacingMm + r.Below);
            var top = bottom + Math.Max(MinimumBandHeightMm, height);
            var y = top - BandMarginMm;
            foreach (var row in rows)
            {
                y -= row.Tracks * TrackSpacingMm + row.Above;
                var trackY = y + row.Above;
                foreach (var id in row.Nodes)
                {
                    centerY[id] = y;
                    var ends = endsByNode[id].ToList();
                    for (var i = 0; i < ends.Count; i++, trackY += TrackSpacingMm)
                        routeEnds[ends[i]] = new RouteEnd((i + 1.0) / (ends.Count + 1), trackY);
                }
                y -= row.Below;
            }

            bands.Add(new SchematicLevelBand(level, bottom, top));
            bottom = top;
        }

        return new RowPlan(bands, centerY, looseX, routeEnds);
    }

    /// <summary>Nodes without a connection on their level do not need a row each: they are listed side by side below the trees.</summary>
    private static List<List<string>> LooseRows(IReadOnlyList<string> nodeIds, Dictionary<string, NodeSize> sizes, Dictionary<string, double> looseX)
    {
        var rows = new List<List<string>>();
        var x = double.MaxValue;
        foreach (var id in nodeIds)
        {
            if (x + sizes[id].Width > LooseRowWidthMm)
            {
                rows.Add([]);
                x = 0;
            }
            rows[^1].Add(id);
            looseX[id] = x;
            x += sizes[id].Width + LooseNodeGapMm;
        }
        return rows;
    }

    private static List<Route> BuildRoutes(IReadOnlyList<SchematicGraphEdge> edges, RowPlan rows)
    {
        var highestInColumn = new List<double>();
        var routes = new List<Route>(edges.Count);
        foreach (var (edge, from, to) in edges
            .Where(e => rows.RouteEnds.ContainsKey((e.EdgeId, false)) && rows.RouteEnds.ContainsKey((e.EdgeId, true)))
            .Select(e => (Edge: e, From: rows.RouteEnds[(e.EdgeId, false)], To: rows.RouteEnds[(e.EdgeId, true)]))
            .OrderBy(r => Math.Min(r.From.TrackY, r.To.TrackY)))
        {
            var low = Math.Min(from.TrackY, to.TrackY);
            var column = highestInColumn.FindIndex(high => high + 1.0 < low);
            if (column < 0)
            {
                column = highestInColumn.Count;
                highestInColumn.Add(0);
            }
            highestInColumn[column] = Math.Max(from.TrackY, to.TrackY);
            routes.Add(new Route(edge, from.Share, from.TrackY, to.Share, to.TrackY, column));
        }
        return routes;
    }

    private static (double[] ColumnX, double[] TrunkX) PlanColumns(SchematicPlacement placement, Dictionary<string, NodeSize> sizes, double startX)
    {
        var count = placement.Cells.Values.Select(c => c.Column + 1).DefaultIfEmpty(0).Max();
        var nodeWidth = new double[count];
        var labelWidth = new double[count + 1];
        var trunks = new int[count];
        foreach (var branch in placement.Branches)
        {
            // Nothing stands to the right of a last node in its row, so only parents need room for their label.
            var column = placement.Cells[branch.ParentId].Column;
            nodeWidth[column] = Math.Max(nodeWidth[column], sizes[branch.ParentId].Width);
            labelWidth[column + 1] = Math.Max(labelWidth[column + 1], EdgeLabelWidth(branch.Edge));
            trunks[column] = Math.Max(trunks[column], branch.TrunkIndex);
        }

        var columnX = new double[count];
        var trunkX = new double[count];
        var x = startX;
        for (var i = 0; i < count; i++)
        {
            columnX[i] = x;
            trunkX[i] = x + nodeWidth[i] + MinSegmentLengthMm + 1.0;
            x = trunkX[i] + trunks[i] * TrunkSpacingMm + labelWidth[i + 1] + 4.0;
        }
        return (columnX, trunkX);
    }

    private static Dictionary<string, PlacedSchematicNode> PlaceNodes(
        SchematicPlacement placement,
        Dictionary<string, SchematicGraphNode> nodesById,
        RowPlan rows,
        double[] columnX,
        double startX)
    {
        var bandByLevel = rows.Bands.Select((b, i) => (b.Level.LevelName, i)).ToDictionary(p => p.LevelName, p => p.i, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, PlacedSchematicNode>(StringComparer.Ordinal);
        foreach (var (id, y) in rows.CenterY)
        {
            var node = nodesById[id];
            var (w, h) = GetSymbolDimensionsMm(node.SymbolKind);
            var left = placement.Cells.TryGetValue(id, out var cell) ? columnX[cell.Column] : startX + rows.LooseX[id];
            result[id] = new PlacedSchematicNode(node, new SchematicRectMm(left, y - h * 0.5, left + w, y + h * 0.5), bandByLevel[node.LevelName]);
        }
        return result;
    }

    private static void EmitNodeSymbol(
        PlacedSchematicNode placed,
        bool markBrokenIncomplete,
        List<SchematicLineSegment> lines,
        List<SchematicArcPrimitive> arcs,
        List<SchematicFilledRegionPrimitive> filledRegions,
        List<SchematicTextPrimitive> texts)
    {
        var b = placed.Bounds;
        var src = placed.Node.NodeId;
        var eqStyle = SchematicClassifier.StyleKeyEquipment;

        switch (placed.Node.SymbolKind)
        {
            case SchematicSymbolKind.Equipment:
                EmitRectangle(lines, b, eqStyle, src);
                AddSegment(lines, new(b.LeftMm, b.TopMm - 3.5), new(b.RightMm, b.TopMm - 3.5), eqStyle, src);
                AddSegment(lines, new(b.LeftMm, b.BottomMm), new(b.RightMm, b.TopMm - 3.5), eqStyle, src);
                filledRegions.Add(new SchematicFilledRegionPrimitive(
                    [new(b.LeftMm, b.TopMm - 3.5), new(b.RightMm, b.TopMm - 3.5), new(b.RightMm, b.TopMm), new(b.LeftMm, b.TopMm)],
                    eqStyle,
                    src));
                EmitNodeLabel(placed, "EQPT", texts);
                break;

            case SchematicSymbolKind.Pump:
                var pRadius = b.WidthMm * 0.5;
                var pCenter = new SchematicPointMm(b.CenterXMm, b.CenterYMm);
                arcs.Add(new SchematicArcPrimitive(pCenter, pRadius, 0.0, Math.PI, eqStyle, src));
                arcs.Add(new SchematicArcPrimitive(pCenter, pRadius, Math.PI, 2.0 * Math.PI, eqStyle, src));
                var triL = new SchematicPointMm(pCenter.XMm - pRadius * 0.55, pCenter.YMm - pRadius * 0.55);
                var triT = new SchematicPointMm(pCenter.XMm - pRadius * 0.55, pCenter.YMm + pRadius * 0.55);
                var triTip = new SchematicPointMm(pCenter.XMm + pRadius * 0.75, pCenter.YMm);
                AddSegment(lines, triL, triT, eqStyle, src);
                AddSegment(lines, triT, triTip, eqStyle, src);
                AddSegment(lines, triTip, triL, eqStyle, src);
                EmitNodeLabel(placed, "PUMP", texts);
                break;

            case SchematicSymbolKind.Fan:
                var fRadius = b.WidthMm * 0.5;
                var fCenter = new SchematicPointMm(b.CenterXMm, b.CenterYMm);
                arcs.Add(new SchematicArcPrimitive(fCenter, fRadius, 0.0, Math.PI, eqStyle, src));
                arcs.Add(new SchematicArcPrimitive(fCenter, fRadius, Math.PI, 2.0 * Math.PI, eqStyle, src));
                // Twin tangential blade lines inside fan wheel
                AddSegment(lines, new(fCenter.XMm - fRadius * 0.7, fCenter.YMm - fRadius * 0.45), new(fCenter.XMm + fRadius * 0.7, fCenter.YMm + fRadius * 0.45), eqStyle, src);
                AddSegment(lines, new(fCenter.XMm - fRadius * 0.7, fCenter.YMm + fRadius * 0.45), new(fCenter.XMm + fRadius * 0.7, fCenter.YMm - fRadius * 0.45), eqStyle, src);
                EmitNodeLabel(placed, "FAN", texts);
                break;

            case SchematicSymbolKind.Valve:
                var vbl = new SchematicPointMm(b.LeftMm, b.BottomMm);
                var vtl = new SchematicPointMm(b.LeftMm, b.TopMm);
                var vbr = new SchematicPointMm(b.RightMm, b.BottomMm);
                var vtr = new SchematicPointMm(b.RightMm, b.TopMm);
                AddSegment(lines, vbl, vtl, eqStyle, src);
                AddSegment(lines, vtl, vbr, eqStyle, src);
                AddSegment(lines, vbr, vtr, eqStyle, src);
                AddSegment(lines, vtr, vbl, eqStyle, src);
                AddSegment(lines, new(b.CenterXMm, b.CenterYMm), new(b.CenterXMm, b.TopMm + 3.5), eqStyle, src);
                AddSegment(lines, new(b.CenterXMm - 3.0, b.TopMm + 3.5), new(b.CenterXMm + 3.0, b.TopMm + 3.5), eqStyle, src);
                texts.Add(new SchematicTextPrimitive(new(b.LeftMm, b.BottomMm - 4.5), placed.Node.Mark, 2.0, false, $"LBL_{src}"));
                break;

            case SchematicSymbolKind.Damper:
                EmitRectangle(lines, b, eqStyle, src);
                // Angled damper blade + actuator stem
                AddSegment(lines, new(b.LeftMm + 1.5, b.BottomMm + 1.0), new(b.RightMm - 1.5, b.TopMm - 1.0), eqStyle, src);
                AddSegment(lines, new(b.CenterXMm, b.TopMm), new(b.CenterXMm, b.TopMm + 3.5), eqStyle, src);
                AddSegment(lines, new(b.CenterXMm - 3.0, b.TopMm + 3.5), new(b.CenterXMm + 3.0, b.TopMm + 3.5), eqStyle, src);
                texts.Add(new SchematicTextPrimitive(new(b.LeftMm, b.BottomMm - 4.5), placed.Node.Mark, 2.0, false, $"LBL_{src}"));
                break;

            case SchematicSymbolKind.AirTerminal:
                // Diffuser / grille box with crossed X diagonals
                EmitRectangle(lines, b, eqStyle, src);
                AddSegment(lines, new(b.LeftMm, b.BottomMm), new(b.RightMm, b.TopMm), eqStyle, src);
                AddSegment(lines, new(b.LeftMm, b.TopMm), new(b.RightMm, b.BottomMm), eqStyle, src);
                EmitNodeLabel(placed, "TERM", texts);
                break;

            case SchematicSymbolKind.Sprinkler:
                // Inverted sprinkler head triangle + deflector bar
                var spTop = new SchematicPointMm(b.CenterXMm, b.TopMm);
                var spLeft = new SchematicPointMm(b.LeftMm, b.BottomMm + 3.0);
                var spRight = new SchematicPointMm(b.RightMm, b.BottomMm + 3.0);
                AddSegment(lines, spTop, spLeft, eqStyle, src);
                AddSegment(lines, spLeft, spRight, eqStyle, src);
                AddSegment(lines, spRight, spTop, eqStyle, src);
                AddSegment(lines, new(b.LeftMm, b.BottomMm), new(b.RightMm, b.BottomMm), eqStyle, src);
                EmitNodeLabel(placed, "SPR", texts);
                break;

            case SchematicSymbolKind.PlumbingFixture:
                // Basin outline + interior bowl line
                EmitRectangle(lines, b, eqStyle, src);
                AddSegment(lines, new(b.LeftMm + 3.0, b.BottomMm + 3.0), new(b.RightMm - 3.0, b.BottomMm + 3.0), eqStyle, src);
                AddSegment(lines, new(b.CenterXMm, b.TopMm), new(b.CenterXMm, b.CenterYMm), eqStyle, src);
                EmitNodeLabel(placed, "FIX", texts);
                break;

            case SchematicSymbolKind.Junction:
                filledRegions.Add(new SchematicFilledRegionPrimitive(
                    [new(b.LeftMm, b.BottomMm), new(b.RightMm, b.BottomMm), new(b.RightMm, b.TopMm), new(b.LeftMm, b.TopMm)],
                    placed.Node.SystemKey,
                    src));
                break;

            case SchematicSymbolKind.OpenEnd:
                var openStyle = markBrokenIncomplete ? SchematicClassifier.StyleKeyAlert : SchematicClassifier.StyleKeyUnknown;
                AddSegment(lines, new(b.LeftMm, b.CenterYMm), new(b.RightMm, b.CenterYMm), openStyle, src);
                AddSegment(lines, new(b.CenterXMm, b.BottomMm), new(b.CenterXMm, b.TopMm), openStyle, src);
                if (markBrokenIncomplete)
                {
                    // Prominent diamond alert marker around broken end
                    AddSegment(lines, new(b.CenterXMm, b.TopMm + 3.0), new(b.RightMm + 3.0, b.CenterYMm), SchematicClassifier.StyleKeyAlert, $"INC_{src}");
                    AddSegment(lines, new(b.RightMm + 3.0, b.CenterYMm), new(b.CenterXMm, b.BottomMm - 3.0), SchematicClassifier.StyleKeyAlert, $"INC_{src}");
                    AddSegment(lines, new(b.CenterXMm, b.BottomMm - 3.0), new(b.LeftMm - 3.0, b.CenterYMm), SchematicClassifier.StyleKeyAlert, $"INC_{src}");
                    AddSegment(lines, new(b.LeftMm - 3.0, b.CenterYMm), new(b.CenterXMm, b.TopMm + 3.0), SchematicClassifier.StyleKeyAlert, $"INC_{src}");
                }
                texts.Add(new SchematicTextPrimitive(
                    new(b.LeftMm, b.BottomMm - 4.5),
                    markBrokenIncomplete ? $"{placed.Node.Mark} | {SchematicClassifier.IncompleteBannerText}" : placed.Node.Mark,
                    2.0,
                    true,
                    $"LBL_{src}"));
                break;

            case SchematicSymbolKind.Panel:
                // Switchboard / DB enclosure with bold busbar stripe
                EmitRectangle(lines, b, eqStyle, src);
                AddSegment(lines, new(b.LeftMm, b.TopMm - 3.5), new(b.RightMm, b.TopMm - 3.5), eqStyle, src);
                filledRegions.Add(new SchematicFilledRegionPrimitive(
                    [new(b.LeftMm, b.TopMm - 3.5), new(b.RightMm, b.TopMm - 3.5), new(b.RightMm, b.TopMm), new(b.LeftMm, b.TopMm)],
                    eqStyle,
                    src));
                EmitNodeLabel(placed, "PANEL", texts);
                break;

            case SchematicSymbolKind.ElectricalLoad:
                EmitRectangle(lines, b, eqStyle, src);
                AddSegment(lines, new(b.LeftMm, b.CenterYMm), new(b.LeftMm + 4.0, b.TopMm), eqStyle, src);
                AddSegment(lines, new(b.LeftMm + 4.0, b.TopMm), new(b.LeftMm + 4.0, b.BottomMm), eqStyle, src);
                EmitNodeLabel(placed, "LOAD", texts);
                break;

            case SchematicSymbolKind.Controller:
                // BMS DDC Controller double-bordered box
                EmitRectangle(lines, b, eqStyle, src);
                EmitRectangle(lines, new SchematicRectMm(b.LeftMm + 2.0, b.BottomMm + 2.0, b.RightMm - 2.0, b.TopMm - 2.0), eqStyle, src);
                EmitNodeLabel(placed, "DDC", texts);
                break;

            case SchematicSymbolKind.BmsPoint:
                // BMS I/O point card (AI / AO / DI / DO)
                EmitRectangle(lines, b, eqStyle, src);
                texts.Add(new SchematicTextPrimitive(
                    Position: new(b.LeftMm + 1.5, b.CenterYMm + 1.5),
                    Text: placed.Node.Mark,
                    HeightMm: 2.0,
                    IsBold: true,
                    SourceRef: $"LBL_{src}"));
                if (!string.IsNullOrWhiteSpace(placed.Node.FlowDisplay))
                {
                    texts.Add(new SchematicTextPrimitive(
                        Position: new(b.LeftMm + 1.5, b.BottomMm - 4.0),
                        Text: placed.Node.FlowDisplay,
                        HeightMm: 1.9,
                        IsBold: false,
                        SourceRef: $"PTS_{src}"));
                }
                break;

            case SchematicSymbolKind.GenericBox:
            default:
                // Unknown category / part type: plain labeled box without guessing an equipment symbol
                EmitRectangle(lines, b, eqStyle, src);
                var boxCaption = string.IsNullOrWhiteSpace(placed.Node.CategoryName)
                    ? placed.Node.FamilyAndType
                    : placed.Node.CategoryName;
                if (string.IsNullOrWhiteSpace(boxCaption))
                    boxCaption = "ITEM";
                texts.Add(new SchematicTextPrimitive(
                    Position: new(b.LeftMm + 2.0, b.CenterYMm + 1.5),
                    Text: boxCaption.Length <= 14 ? boxCaption : boxCaption[..14],
                    HeightMm: 2.0,
                    IsBold: false,
                    SourceRef: $"BOX_{src}"));
                EmitNodeLabel(placed, "BOX", texts);
                break;
        }

        // If user chose "Draw anyway" on an errored model, clearly mark non-OpenEnd broken elements too
        if (markBrokenIncomplete && placed.Node.SymbolKind != SchematicSymbolKind.OpenEnd)
        {
            var alertRect = new SchematicRectMm(b.LeftMm - 2.0, b.BottomMm - 2.0, b.RightMm + 2.0, b.TopMm + 2.0);
            EmitRectangle(lines, alertRect, SchematicClassifier.StyleKeyAlert, $"INC_{src}");
            texts.Add(new SchematicTextPrimitive(
                Position: new(b.LeftMm, b.TopMm + 4.5),
                Text: SchematicClassifier.IncompleteBannerText,
                HeightMm: 2.0,
                IsBold: true,
                SourceRef: $"INC_TXT_{src}"));
        }
    }

    private static void EmitNodeLabel(
        PlacedSchematicNode placed,
        string kindCode,
        List<SchematicTextPrimitive> texts)
    {
        var b = placed.Bounds;
        var flowText = SchematicClassifier.FormatNodeFlowDisplay(placed.Node);
        var label = placed.Node.GroupedCount > 1
            ? $"{placed.Node.Mark} | {flowText}"
            : $"{placed.Node.Mark} ({kindCode}) | {flowText}";

        texts.Add(new SchematicTextPrimitive(
            Position: new(b.LeftMm, b.BottomMm - 4.5),
            Text: label,
            HeightMm: 2.2,
            IsBold: true,
            SourceRef: $"LBL_{placed.Node.NodeId}"));
    }

    private static void EmitHeaderAndLegend(
        string title,
        double topBandY,
        double headerHeight,
        double totalWidth,
        List<SchematicResolvedLineStyle> legendStyles,
        SchematicLayoutOptions layoutOpts,
        List<SchematicLineSegment> lines,
        List<SchematicTextPrimitive> texts)
    {
        var bannerTop = topBandY + headerHeight;
        EmitRectangle(lines, new SchematicRectMm(0, topBandY, totalWidth, bannerTop), SchematicClassifier.StyleKeyGrid, "TITLE_FRAME");

        var cursorY = bannerTop - 7.0;
        texts.Add(new SchematicTextPrimitive(
            Position: new(6.0, cursorY),
            Text: title,
            HeightMm: 4.0,
            IsBold: true,
            SourceRef: "TITLE_TEXT"));

        cursorY -= 8.0;
        texts.Add(new SchematicTextPrimitive(
            Position: new(6.0, cursorY),
            Text: "Auto-generated from Revit model parameters (missing parameters marked TBC).",
            HeightMm: 2.2,
            IsBold: false,
            SourceRef: "TITLE_SUBTEXT"));

        if (!string.IsNullOrWhiteSpace(layoutOpts.CoordinationDisclaimer))
        {
            cursorY -= 7.0;
            texts.Add(new SchematicTextPrimitive(
                Position: new(6.0, cursorY),
                Text: layoutOpts.CoordinationDisclaimer.Trim(),
                HeightMm: 2.6,
                IsBold: true,
                SourceRef: "TITLE_DISCLAIMER"));
        }

        if (layoutOpts.MarkIncomplete)
        {
            cursorY -= 7.0;
            texts.Add(new SchematicTextPrimitive(
                Position: new(6.0, cursorY),
                Text: SchematicClassifier.IncompleteBannerText,
                HeightMm: 2.8,
                IsBold: true,
                SourceRef: "TITLE_INCOMPLETE"));
        }

        var legendStartX = Math.Max(140.0, totalWidth - 118.0);
        for (var i = 0; i < legendStyles.Count; i++)
        {
            var st = legendStyles[i];
            var y = bannerTop - 8.0 - i * 6.5;
            if (y < topBandY + 3.0)
                break;

            AddSegment(lines, new(legendStartX, y), new(legendStartX + 16.0, y), st.StyleKey, $"LEGEND_{i}");
            texts.Add(new SchematicTextPrimitive(
                Position: new(legendStartX + 19.0, y + 1.2),
                Text: st.DisplayName,
                HeightMm: 2.2,
                IsBold: true,
                SourceRef: $"LEGEND_TXT_{i}"));
        }
    }

    private static void EmitRectangle(
        List<SchematicLineSegment> lines,
        SchematicRectMm r,
        string styleKey,
        string sourceRef)
    {
        var bl = new SchematicPointMm(r.LeftMm, r.BottomMm);
        var br = new SchematicPointMm(r.RightMm, r.BottomMm);
        var tr = new SchematicPointMm(r.RightMm, r.TopMm);
        var tl = new SchematicPointMm(r.LeftMm, r.TopMm);

        AddSegment(lines, bl, br, styleKey, sourceRef);
        AddSegment(lines, br, tr, styleKey, sourceRef);
        AddSegment(lines, tr, tl, styleKey, sourceRef);
        AddSegment(lines, tl, bl, styleKey, sourceRef);
    }

    private static void EmitPolyline(
        List<SchematicLineSegment> lines,
        IReadOnlyList<SchematicPointMm> pts,
        string styleKey,
        string sourceRef)
    {
        for (var i = 0; i < pts.Count - 1; i++)
        {
            AddSegment(lines, pts[i], pts[i + 1], styleKey, sourceRef);
        }
    }

    private static void AddSegment(
        List<SchematicLineSegment> lines,
        SchematicPointMm a,
        SchematicPointMm b,
        string styleKey,
        string sourceRef)
    {
        var dx = b.XMm - a.XMm;
        var dy = b.YMm - a.YMm;
        if (Math.Sqrt(dx * dx + dy * dy) < MinSegmentLengthMm)
            return;

        lines.Add(new SchematicLineSegment(a, b, styleKey, sourceRef));
    }
}
