using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Schematic;

/// <summary>
/// Unified 2D MEP schematic layout engine (coordinates in mm at 1:1 Drafting View scale).
/// Supports any combination of piping and ductwork systems drawn together:
/// - Horizontal bands per level sorted by elevation
/// - Dedicated non-overlapping vertical riser columns per system
/// - Separated horizontal header lanes per system (upper for supply, lower for return/exhaust/drain)
/// - Pure detail-line, arc, filled-region, and text symbols (no external families):
///   Equipment, Pump, Fan, Valve, Damper, AirTerminal, Sprinkler, PlumbingFixture, GenericBox, Junction, OpenEnd
/// - Guaranteed zero overlapping equipment bounding boxes and all curve segments >= 3.0 mm
/// </summary>
public static class SchematicLayoutEngine
{
    public const double LevelLabelWidthMm = 48.0;
    public const double RiserColumnStartXMm = 62.0;
    public const double RiserColumnSpacingMm = 12.0;
    public const double EquipmentStartGapMm = 24.0;
    public const double BaseBandHeightMm = 64.0;
    public const double ExtraLaneStepMm = 4.5;
    public const double HorizontalNodeGapMm = 22.0;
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

        // 2. Assign distinct vertical riser X column and upper/lower lane slot per system
        var riserXBySystem = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var upperSystems = new List<string>();
        var lowerSystems = new List<string>();

        for (var i = 0; i < activeSystemKeys.Count; i++)
        {
            var sysKey = activeSystemKeys[i];
            riserXBySystem[sysKey] = RiserColumnStartXMm + i * RiserColumnSpacingMm;

            if (lineStyles[sysKey].PreferLowerLane)
                lowerSystems.Add(sysKey);
            else
                upperSystems.Add(sysKey);
        }

        var riserZoneRightX = RiserColumnStartXMm
            + Math.Max(1, activeSystemKeys.Count) * RiserColumnSpacingMm
            + EquipmentStartGapMm;

        // Expand band height gracefully when many systems are drawn together
        var maxSideLanes = Math.Max(Math.Max(1, upperSystems.Count), Math.Max(1, lowerSystems.Count));
        var bandHeight = BaseBandHeightMm + Math.Max(0, maxSideLanes - 1) * ExtraLaneStepMm * 2.0;

        // 3. Build horizontal level bands
        var levelBands = new List<SchematicLevelBand>(graph.Levels.Count);
        for (var i = 0; i < graph.Levels.Count; i++)
        {
            var level = graph.Levels[i];
            var bottomY = i * bandHeight;
            var topY = bottomY + bandHeight;
            levelBands.Add(new SchematicLevelBand(
                Level: level,
                BottomYMm: bottomY,
                TopYMm: topY,
                UpperLaneTopYMm: topY - 8.0,
                EquipmentCenterYMm: bottomY + bandHeight * 0.5,
                LowerLaneBottomYMm: bottomY + 8.0));
        }

        // 4. Place nodes left-to-right within their level band (guaranteed non-overlapping!)
        var placedNodes = new List<PlacedSchematicNode>(graph.Nodes.Count);
        var placedByNodeId = new Dictionary<string, PlacedSchematicNode>(StringComparer.Ordinal);
        var maxRightX = riserZoneRightX + 90.0;

        foreach (var band in levelBands)
        {
            var bandNodes = graph.Nodes
                .Where(n => string.Equals(n.LevelName, band.Level.LevelName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var cursorX = riserZoneRightX;
            foreach (var node in bandNodes)
            {
                var (w, h) = GetSymbolDimensionsMm(node.SymbolKind);
                var left = cursorX;
                var right = left + w;
                var bottom = band.EquipmentCenterYMm - h * 0.5;
                var top = band.EquipmentCenterYMm + h * 0.5;

                var rect = new SchematicRectMm(left, bottom, right, top);
                var placed = new PlacedSchematicNode(node, rect, band.Level.BandIndex);

                placedNodes.Add(placed);
                placedByNodeId[node.NodeId] = placed;

                cursorX = right + HorizontalNodeGapMm;
                if (right + RightMarginMm > maxRightX)
                    maxRightX = right + RightMarginMm;
            }
        }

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

            texts.Add(new SchematicTextPrimitive(
                Position: new(4.0, band.EquipmentCenterYMm + 3.0),
                Text: band.Level.LevelName,
                HeightMm: 3.2,
                IsBold: true,
                SourceRef: $"LEVEL_{band.Level.BandIndex}"));

            texts.Add(new SchematicTextPrimitive(
                Position: new(4.0, band.EquipmentCenterYMm - 4.0),
                Text: elevText,
                HeightMm: 2.2,
                IsBold: false,
                SourceRef: $"LEVEL_EL_{band.Level.BandIndex}"));
        }

        var topBandY = levelBands.Count * bandHeight;
        AddSegment(lines, new(0, topBandY), new(maxRightX, topBandY), SchematicClassifier.StyleKeyGrid, "BAND_TOP");
        AddSegment(lines, new(LevelLabelWidthMm, 0), new(LevelLabelWidthMm, topBandY), SchematicClassifier.StyleKeyGrid, "LEVEL_DIVIDER");

        // 6. Draw all node symbols
        var brokenIds = layoutOpts.BrokenElementIds;
        foreach (var placed in placedNodes)
        {
            var isBrokenNode = layoutOpts.MarkIncomplete && (
                placed.Node.SymbolKind == SchematicSymbolKind.OpenEnd
                || (brokenIds is not null && brokenIds.Contains(placed.Node.SourceElementId)));

            EmitNodeSymbol(placed, isBrokenNode, lines, arcs, filledRegions, texts);
        }

        // 7. Route edges orthogonally (horizontal level headers + vertical risers)
        var riserCounterBySys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var edgeCounterByBandSys = new Dictionary<(int Band, string SysKey), int>();

        foreach (var edge in graph.Edges)
        {
            if (!placedByNodeId.TryGetValue(edge.FromNodeId, out var fromPlaced)
                || !placedByNodeId.TryGetValue(edge.ToNodeId, out var toPlaced))
            {
                continue;
            }

            var styleKey = lineStyles.ContainsKey(edge.SystemKey) ? edge.SystemKey : SchematicClassifier.StyleKeyUnknown;
            var style = lineStyles[styleKey];
            var fromBand = levelBands[fromPlaced.LevelBandIndex];
            var toBand = levelBands[toPlaced.LevelBandIndex];
            var srcRef = edge.EdgeId;

            var fromPort = GetNodePortPoint(fromPlaced, style.PreferLowerLane);
            var toPort = GetNodePortPoint(toPlaced, style.PreferLowerLane);

            if (edge.IsRiser || fromPlaced.LevelBandIndex != toPlaced.LevelBandIndex)
            {
                riserCounterBySys.TryGetValue(edge.SystemKey, out var rIdx);
                riserCounterBySys[edge.SystemKey] = rIdx + 1;

                var riserX = riserXBySystem.TryGetValue(edge.SystemKey, out var baseX)
                    ? baseX + (rIdx % 2) * 3.5
                    : RiserColumnStartXMm;

                var fromLaneY = GetSystemLaneY(fromBand, edge.SystemKey, style.PreferLowerLane, upperSystems, lowerSystems, 0);
                var toLaneY = GetSystemLaneY(toBand, edge.SystemKey, style.PreferLowerLane, upperSystems, lowerSystems, 0);

                EmitPolyline(
                    lines,
                    [
                        fromPort,
                        new SchematicPointMm(fromPort.XMm, fromLaneY),
                        new SchematicPointMm(riserX, fromLaneY),
                        new SchematicPointMm(riserX, toLaneY),
                        new SchematicPointMm(toPort.XMm, toLaneY),
                        toPort
                    ],
                    styleKey,
                    srcRef);

                var midY = Math.Abs(toLaneY - fromLaneY) >= 1.0 ? (fromLaneY + toLaneY) * 0.5 : fromLaneY + 3.5;
                texts.Add(new SchematicTextPrimitive(
                    Position: new(riserX + 2.0, midY),
                    Text: SchematicClassifier.FormatEdgeCallout(edge),
                    HeightMm: 2.0,
                    IsBold: false,
                    SourceRef: $"LBL_{srcRef}"));
            }
            else
            {
                var laneKey = (fromPlaced.LevelBandIndex, edge.SystemKey);
                edgeCounterByBandSys.TryGetValue(laneKey, out var eIdx);
                edgeCounterByBandSys[laneKey] = eIdx + 1;

                var laneY = GetSystemLaneY(fromBand, edge.SystemKey, style.PreferLowerLane, upperSystems, lowerSystems, eIdx % 2);

                EmitPolyline(
                    lines,
                    [
                        fromPort,
                        new SchematicPointMm(fromPort.XMm, laneY),
                        new SchematicPointMm(toPort.XMm, laneY),
                        toPort
                    ],
                    styleKey,
                    srcRef);

                var midX = (fromPort.XMm + toPort.XMm) * 0.5;
                var labelY = style.PreferLowerLane ? laneY - 3.5 : laneY + 1.8;

                texts.Add(new SchematicTextPrimitive(
                    Position: new(Math.Max(LevelLabelWidthMm + 2.0, midX - 16.0), labelY),
                    Text: SchematicClassifier.FormatEdgeCallout(edge),
                    HeightMm: 2.0,
                    IsBold: false,
                    SourceRef: $"LBL_{srcRef}"));
            }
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

    private static SchematicPointMm GetNodePortPoint(PlacedSchematicNode placed, bool preferLower)
    {
        var b = placed.Bounds;
        var dx = Math.Min(3.0, b.WidthMm * 0.2);
        return preferLower
            ? new SchematicPointMm(b.CenterXMm + dx, b.BottomMm)
            : new SchematicPointMm(b.CenterXMm - dx, b.TopMm);
    }

    private static double GetSystemLaneY(
        SchematicLevelBand band,
        string sysKey,
        bool preferLower,
        List<string> upperSystems,
        List<string> lowerSystems,
        int subStagger)
    {
        if (preferLower)
        {
            var idx = Math.Max(0, lowerSystems.FindIndex(k => string.Equals(k, sysKey, StringComparison.OrdinalIgnoreCase)));
            return band.LowerLaneBottomYMm + idx * ExtraLaneStepMm + subStagger * 2.5;
        }
        else
        {
            var idx = Math.Max(0, upperSystems.FindIndex(k => string.Equals(k, sysKey, StringComparison.OrdinalIgnoreCase)));
            return band.UpperLaneTopYMm - idx * ExtraLaneStepMm - subStagger * 2.5;
        }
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
