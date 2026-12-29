using System.Text;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Schematic;

public sealed record BmsEquipmentItem(
    long ElementId,
    string Mark,
    string CategoryName,
    string FamilyAndType,
    string LevelName,
    double XMm);

public sealed record BmsControlCircuitSnapshot(
    long ElementId,
    string? CircuitNumber,
    string? SystemTypeName,
    long? ControllerElementId,
    string? ControllerMark,
    IReadOnlyList<BmsEquipmentItem> ConnectedDevices);

public sealed record BmsPointRow(
    int LineNumber,
    string ControllerTag,
    string EquipmentTag,
    string PointType,
    string PointName,
    string Description);

public sealed record BmsCsvParseResult(
    IReadOnlyList<BmsPointRow> Points,
    IReadOnlyList<SchematicCheckFinding> Errors);

public sealed record BmsSchematicBuildResult(
    MepSchematicGraph Graph,
    SchematicPreCheckReport PreCheck);

/// <summary>
/// BMS Control & Points Schematic builder (Controller -> Equipment -> AI/AO/DI/DO Points)
/// plus model control / data / communication circuits.
/// Generates a clean CSV template pre-populated with selected model equipment, parses user-filled
/// BMS points strictly (AI, AO, DI, DO only), and NEVER invents points not present in the CSV.
/// Reuses MepSchematicGraph and SchematicLayoutEngine directly.
/// </summary>
public static class BmsSchematicBuilder
{
    public const string BmsCircuitSystemKey = "BMS_CTRL";
    public const string BmsPointsSystemKey = "BMS_POINTS";

    private static readonly HashSet<string> ValidPointTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "AI", "AO", "DI", "DO"
    };

    public static string BuildPointsTemplateCsv(IEnumerable<BmsEquipmentItem> selectedEquipment)
    {
        ArgumentNullException.ThrowIfNull(selectedEquipment);

        var sb = new StringBuilder();
        sb.AppendLine("ControllerTag,EquipmentTag,PointType,PointName,Description");

        foreach (var eq in selectedEquipment.OrderBy(e => e.Mark, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.ElementId))
        {
            var tag = SchematicClassifier.NormalizeTagOrTbc(eq.Mark);
            sb.Append(DrawingRegisterWriter.EscapeCsv("DDC-01")).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(tag)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(string.Empty)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(string.Empty)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv($"{eq.FamilyAndType} ({eq.LevelName}) - fill PointType (AI/AO/DI/DO) and PointName"));
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static void WritePointsTemplateCsv(string filePath, IEnumerable<BmsEquipmentItem> selectedEquipment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.Write(BuildPointsTemplateCsv(selectedEquipment));
    }

    public static BmsCsvParseResult ParsePointsCsv(string csvContent)
    {
        var points = new List<BmsPointRow>();
        var errors = new List<SchematicCheckFinding>();

        if (string.IsNullOrWhiteSpace(csvContent))
        {
            errors.Add(new SchematicCheckFinding(
                SchematicCheckSeverity.Error,
                SchematicCheckCode.InvalidBmsCsv,
                0,
                "BMS CSV",
                string.Empty,
                SchematicClassifier.TbcText,
                string.Empty,
                BmsPointsSystemKey,
                "BMS points CSV is empty."));
            return new BmsCsvParseResult(points, errors);
        }

        var lines = csvContent.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        var headerLineIndex = -1;
        List<string>? headers = null;

        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i].TrimStart('\uFEFF').Trim();
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith('#'))
                continue;

            headerLineIndex = i;
            headers = ParseCsvLine(raw);
            break;
        }

        if (headers is null)
        {
            errors.Add(new SchematicCheckFinding(
                SchematicCheckSeverity.Error,
                SchematicCheckCode.InvalidBmsCsv,
                0,
                "BMS CSV",
                string.Empty,
                SchematicClassifier.TbcText,
                string.Empty,
                BmsPointsSystemKey,
                "BMS points CSV has no header row."));
            return new BmsCsvParseResult(points, errors);
        }

        int FindCol(string name) => headers.FindIndex(h => string.Equals(h.Trim(), name, StringComparison.OrdinalIgnoreCase));

        var colCtrl = FindCol("ControllerTag");
        var colEq = FindCol("EquipmentTag");
        var colType = FindCol("PointType");
        var colName = FindCol("PointName");
        var colDesc = FindCol("Description");

        if (colCtrl < 0 || colEq < 0 || colType < 0 || colName < 0)
        {
            errors.Add(new SchematicCheckFinding(
                SchematicCheckSeverity.Error,
                SchematicCheckCode.InvalidBmsCsv,
                0,
                "BMS CSV",
                string.Empty,
                SchematicClassifier.TbcText,
                string.Empty,
                BmsPointsSystemKey,
                "BMS CSV is missing required header columns: ControllerTag, EquipmentTag, PointType, PointName."));
            return new BmsCsvParseResult(points, errors);
        }

        for (var i = headerLineIndex + 1; i < lines.Length; i++)
        {
            var raw = lines[i].Trim();
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith('#'))
                continue;

            var cols = ParseCsvLine(raw);
            string Get(int idx) => idx >= 0 && idx < cols.Count ? cols[idx].Trim() : string.Empty;

            var ctrl = Get(colCtrl);
            var eq = Get(colEq);
            var ptType = Get(colType).ToUpperInvariant();
            var ptName = Get(colName);
            var desc = Get(colDesc);
            var lineNo = i + 1;

            // Skip completely unfilled template rows where both PointType and PointName are blank
            if (string.IsNullOrWhiteSpace(ptType) && string.IsNullOrWhiteSpace(ptName))
                continue;

            if (string.IsNullOrWhiteSpace(eq))
            {
                errors.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Error,
                    SchematicCheckCode.InvalidBmsCsv,
                    0,
                    "BMS CSV",
                    string.Empty,
                    SchematicClassifier.TbcText,
                    string.Empty,
                    BmsPointsSystemKey,
                    $"CSV line {lineNo}: EquipmentTag is empty."));
                continue;
            }

            if (!ValidPointTypes.Contains(ptType))
            {
                errors.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Error,
                    SchematicCheckCode.InvalidBmsCsv,
                    0,
                    "BMS CSV",
                    string.Empty,
                    eq,
                    string.Empty,
                    BmsPointsSystemKey,
                    $"CSV line {lineNo}: Invalid PointType '{ptType}' for '{eq}'. Expected AI, AO, DI, or DO."));
                continue;
            }

            if (string.IsNullOrWhiteSpace(ptName))
            {
                errors.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Error,
                    SchematicCheckCode.InvalidBmsCsv,
                    0,
                    "BMS CSV",
                    string.Empty,
                    eq,
                    string.Empty,
                    BmsPointsSystemKey,
                    $"CSV line {lineNo}: PointName is empty for '{eq}' ({ptType})."));
                continue;
            }

            points.Add(new BmsPointRow(
                LineNumber: lineNo,
                ControllerTag: string.IsNullOrWhiteSpace(ctrl) ? SchematicClassifier.TbcText : ctrl,
                EquipmentTag: eq,
                PointType: ptType,
                PointName: ptName,
                Description: desc));
        }

        return new BmsCsvParseResult(points, errors);
    }

    public static BmsSchematicBuildResult Build(
        IReadOnlyList<BmsControlCircuitSnapshot> modelCircuits,
        IReadOnlyList<BmsEquipmentItem> selectedEquipment,
        BmsCsvParseResult? parsedPointsCsv = null,
        AcmvDocConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(modelCircuits);
        ArgumentNullException.ThrowIfNull(selectedEquipment);

        var findings = new List<SchematicCheckFinding>();
        if (parsedPointsCsv is not null)
            findings.AddRange(parsedPointsCsv.Errors);

        var points = parsedPointsCsv?.Points ?? Array.Empty<BmsPointRow>();

        if (modelCircuits.Count == 0 && points.Count == 0)
        {
            findings.Add(new SchematicCheckFinding(
                SchematicCheckSeverity.Error,
                SchematicCheckCode.EmptySelection,
                0,
                "BMS",
                string.Empty,
                SchematicClassifier.TbcText,
                string.Empty,
                BmsCircuitSystemKey,
                "No control/data/communication model circuits or BMS CSV points were provided."));

            return new BmsSchematicBuildResult(
                new MepSchematicGraph(
                    Array.Empty<SchematicGraphNode>(),
                    Array.Empty<SchematicGraphEdge>(),
                    Array.Empty<SchematicLevelInfo>(),
                    Array.Empty<SchematicDiagnosticIssue>(),
                    new Dictionary<string, MepSystemDescriptor>(StringComparer.OrdinalIgnoreCase)),
                SchematicModelChecker.BuildSortedReport(findings));
        }

        var nodesById = new Dictionary<string, SchematicGraphNode>(StringComparer.Ordinal);
        var edges = new List<SchematicGraphEdge>();
        var edgeCounter = 0;

        // Tier elevations: Top (8000) = Controllers, Middle (4000) = Equipment & Field Devices, Bottom (0) = BMS Points (AI/AO/DI/DO)
        const string tierController = "BMS Controllers / Head-End";
        const string tierEquipment = "Controlled Equipment & Field Devices";
        const string tierPoints = "BMS Points (AI / AO / DI / DO)";

        var equipmentByMark = new Dictionary<string, BmsEquipmentItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var eq in selectedEquipment)
        {
            if (!string.IsNullOrWhiteSpace(eq.Mark))
                equipmentByMark.TryAdd(eq.Mark.Trim(), eq);
        }

        // 1. Add model control / data / communication circuits & devices
        foreach (var ckt in modelCircuits.OrderBy(c => c.ElementId))
        {
            var ctrlTag = SchematicClassifier.NormalizeTagOrTbc(ckt.ControllerMark);
            var ctrlNodeId = ckt.ControllerElementId.HasValue
                ? $"CTRL_EL_{ckt.ControllerElementId.Value}"
                : $"CTRL_TAG_{ctrlTag}";

            if (!nodesById.ContainsKey(ctrlNodeId))
            {
                nodesById[ctrlNodeId] = new SchematicGraphNode(
                    NodeId: ctrlNodeId,
                    SourceElementId: ckt.ControllerElementId ?? 0,
                    SymbolKind: SchematicSymbolKind.Controller,
                    Medium: MepMedium.Bms,
                    SystemKey: BmsCircuitSystemKey,
                    SystemDisplayName: ckt.SystemTypeName ?? "Control / Data",
                    Mark: ctrlTag,
                    CategoryName: "BMS Controller",
                    FamilyAndType: "DDC / Control Panel",
                    LevelName: tierController,
                    LevelElevationMm: 8000.0,
                    FlowDisplay: ckt.SystemTypeName ?? "Control",
                    FlowNumeric: null,
                    FlowUnitLabel: null,
                    SortXMm: nodesById.Count * 1000.0,
                    SortYMm: 0,
                    SortZMm: 8000.0,
                    GroupedCount: 1,
                    GroupedElementIds: ckt.ControllerElementId.HasValue ? [ckt.ControllerElementId.Value] : Array.Empty<long>());
            }

            if (ckt.ConnectedDevices.Count == 0)
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Error,
                    SchematicCheckCode.UnconnectedConnector,
                    ckt.ElementId,
                    "Electrical Circuits",
                    ckt.SystemTypeName ?? "Control Circuit",
                    SchematicClassifier.NormalizeTagOrTbc(ckt.CircuitNumber),
                    string.Empty,
                    BmsCircuitSystemKey,
                    $"Control/data circuit '{SchematicClassifier.NormalizeTagOrTbc(ckt.CircuitNumber)}' has no connected field devices."));
                continue;
            }

            foreach (var dev in ckt.ConnectedDevices)
            {
                var devNodeId = $"DEV_EL_{dev.ElementId}";
                if (!nodesById.ContainsKey(devNodeId))
                {
                    var sym = SchematicClassifier.ResolveSymbolKind(dev.CategoryName, dev.CategoryName, null, dev.FamilyAndType, dev.Mark, config);
                    nodesById[devNodeId] = new SchematicGraphNode(
                        NodeId: devNodeId,
                        SourceElementId: dev.ElementId,
                        SymbolKind: sym,
                        Medium: MepMedium.Bms,
                        SystemKey: BmsCircuitSystemKey,
                        SystemDisplayName: ckt.SystemTypeName ?? "Control / Data",
                        Mark: SchematicClassifier.NormalizeTagOrTbc(dev.Mark),
                        CategoryName: dev.CategoryName,
                        FamilyAndType: dev.FamilyAndType,
                        LevelName: tierEquipment,
                        LevelElevationMm: 4000.0,
                        FlowDisplay: dev.LevelName,
                        FlowNumeric: null,
                        FlowUnitLabel: null,
                        SortXMm: dev.XMm,
                        SortYMm: 0,
                        SortZMm: 4000.0,
                        GroupedCount: 1,
                        GroupedElementIds: [dev.ElementId]);
                }

                edgeCounter++;
                var cktLabel = $"{(string.IsNullOrWhiteSpace(ckt.SystemTypeName) ? "CTRL" : ckt.SystemTypeName.Trim())} Ckt {SchematicClassifier.NormalizeTagOrTbc(ckt.CircuitNumber)}";
                edges.Add(new SchematicGraphEdge(
                    EdgeId: $"BMS_E{edgeCounter}",
                    FromNodeId: ctrlNodeId,
                    ToNodeId: devNodeId,
                    Medium: MepMedium.Bms,
                    SystemKey: BmsCircuitSystemKey,
                    SystemDisplayName: ckt.SystemTypeName ?? "Control / Data",
                    SizeDisplay: null,
                    FlowDisplay: null,
                    SlopeDisplay: null,
                    IsDrainSystem: false,
                    IsRiser: true,
                    SourceElementIds: [ckt.ElementId])
                {
                    CustomCallout = cktLabel
                });
            }
        }

        // 2. Add CSV-driven Controller -> Equipment -> BMS Points (AI / AO / DI / DO) strictly from CSV (never fabricate points!)
        var groupedByCtrlEq = points
            .GroupBy(p => (Ctrl: p.ControllerTag.Trim(), Eq: p.EquipmentTag.Trim()))
            .OrderBy(g => g.Key.Ctrl, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key.Eq, StringComparer.OrdinalIgnoreCase);

        foreach (var grp in groupedByCtrlEq)
        {
            if (!equipmentByMark.TryGetValue(grp.Key.Eq, out var eqModel))
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Error,
                    SchematicCheckCode.UnknownBmsEquipment,
                    0,
                    "BMS CSV",
                    string.Empty,
                    grp.Key.Eq,
                    string.Empty,
                    BmsPointsSystemKey,
                    $"EquipmentTag '{grp.Key.Eq}' in BMS CSV was not found in the selected Revit equipment list."));
                continue;
            }

            var ctrlNodeId = $"CTRL_TAG_{grp.Key.Ctrl}";
            if (!nodesById.ContainsKey(ctrlNodeId))
            {
                nodesById[ctrlNodeId] = new SchematicGraphNode(
                    NodeId: ctrlNodeId,
                    SourceElementId: 0,
                    SymbolKind: SchematicSymbolKind.Controller,
                    Medium: MepMedium.Bms,
                    SystemKey: BmsPointsSystemKey,
                    SystemDisplayName: "BMS Points",
                    Mark: grp.Key.Ctrl,
                    CategoryName: "BMS Controller",
                    FamilyAndType: "DDC Controller",
                    LevelName: tierController,
                    LevelElevationMm: 8000.0,
                    FlowDisplay: "DDC",
                    FlowNumeric: null,
                    FlowUnitLabel: null,
                    SortXMm: nodesById.Count * 1000.0,
                    SortYMm: 0,
                    SortZMm: 8000.0,
                    GroupedCount: 1,
                    GroupedElementIds: Array.Empty<long>(),
                    IsSynthetic: true);
            }

            var eqNodeId = $"EQ_EL_{eqModel.ElementId}";
            if (!nodesById.ContainsKey(eqNodeId))
            {
                var sym = SchematicClassifier.ResolveSymbolKind("OST_MechanicalEquipment", eqModel.CategoryName, null, eqModel.FamilyAndType, eqModel.Mark, config);
                nodesById[eqNodeId] = new SchematicGraphNode(
                    NodeId: eqNodeId,
                    SourceElementId: eqModel.ElementId,
                    SymbolKind: sym,
                    Medium: MepMedium.Bms,
                    SystemKey: BmsPointsSystemKey,
                    SystemDisplayName: "BMS Points",
                    Mark: eqModel.Mark,
                    CategoryName: eqModel.CategoryName,
                    FamilyAndType: eqModel.FamilyAndType,
                    LevelName: tierEquipment,
                    LevelElevationMm: 4000.0,
                    FlowDisplay: eqModel.LevelName,
                    FlowNumeric: null,
                    FlowUnitLabel: null,
                    SortXMm: eqModel.XMm,
                    SortYMm: 0,
                    SortZMm: 4000.0,
                    GroupedCount: 1,
                    GroupedElementIds: [eqModel.ElementId]);
            }

            // Link Controller -> Equipment
            var ctrlEqExists = edges.Any(e => e.FromNodeId == ctrlNodeId && e.ToNodeId == eqNodeId);
            if (!ctrlEqExists)
            {
                var ai = grp.Count(p => p.PointType == "AI");
                var ao = grp.Count(p => p.PointType == "AO");
                var di = grp.Count(p => p.PointType == "DI");
                var @do = grp.Count(p => p.PointType == "DO");

                edgeCounter++;
                edges.Add(new SchematicGraphEdge(
                    EdgeId: $"BMS_E{edgeCounter}",
                    FromNodeId: ctrlNodeId,
                    ToNodeId: eqNodeId,
                    Medium: MepMedium.Bms,
                    SystemKey: BmsPointsSystemKey,
                    SystemDisplayName: "BMS Points",
                    SizeDisplay: null,
                    FlowDisplay: null,
                    SlopeDisplay: null,
                    IsDrainSystem: false,
                    IsRiser: true,
                    SourceElementIds: [eqModel.ElementId])
                {
                    CustomCallout = $"BMS I/O: AI:{ai} AO:{ao} DI:{di} DO:{@do}"
                });
            }

            // Create point card nodes grouped by PointType (AI, AO, DI, DO) strictly from CSV entries
            foreach (var ptGroup in grp.GroupBy(p => p.PointType).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var ptList = ptGroup.ToList();
                var ptNodeId = $"BMS_PT_{eqModel.ElementId}_{ptGroup.Key}";
                var namesSummary = string.Join(", ", ptList.Select(p => p.PointName));
                if (namesSummary.Length > 42)
                    namesSummary = namesSummary[..39] + "...";

                nodesById[ptNodeId] = new SchematicGraphNode(
                    NodeId: ptNodeId,
                    SourceElementId: eqModel.ElementId,
                    SymbolKind: SchematicSymbolKind.BmsPoint,
                    Medium: MepMedium.Bms,
                    SystemKey: BmsPointsSystemKey,
                    SystemDisplayName: "BMS Points",
                    Mark: $"{eqModel.Mark} {ptGroup.Key} x {ptList.Count}",
                    CategoryName: "BMS Point",
                    FamilyAndType: ptGroup.Key,
                    LevelName: tierPoints,
                    LevelElevationMm: 0.0,
                    FlowDisplay: namesSummary,
                    FlowNumeric: null,
                    FlowUnitLabel: null,
                    SortXMm: eqModel.XMm + ptGroup.Key[0],
                    SortYMm: 0,
                    SortZMm: 0.0,
                    GroupedCount: ptList.Count,
                    GroupedElementIds: [eqModel.ElementId],
                    IsSynthetic: true);

                edgeCounter++;
                edges.Add(new SchematicGraphEdge(
                    EdgeId: $"BMS_E{edgeCounter}",
                    FromNodeId: eqNodeId,
                    ToNodeId: ptNodeId,
                    Medium: MepMedium.Bms,
                    SystemKey: BmsPointsSystemKey,
                    SystemDisplayName: "BMS Points",
                    SizeDisplay: null,
                    FlowDisplay: null,
                    SlopeDisplay: null,
                    IsDrainSystem: false,
                    IsRiser: true,
                    SourceElementIds: [eqModel.ElementId])
                {
                    CustomCallout = $"{ptGroup.Key} ({ptList.Count})"
                });
            }
        }

        var nodes = nodesById.Values
            .OrderBy(n => n.LevelElevationMm ?? 0.0)
            .ThenBy(n => n.SortXMm)
            .ThenBy(n => n.Mark, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var levels = nodes
            .GroupBy(n => n.LevelName, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Name = g.First().LevelName, Elev = g.First().LevelElevationMm ?? 0.0 })
            .OrderBy(x => x.Elev)
            .Select((x, idx) => new SchematicLevelInfo(x.Name, x.Elev, idx))
            .ToList();

        var systems = new Dictionary<string, MepSystemDescriptor>(StringComparer.OrdinalIgnoreCase)
        {
            [BmsCircuitSystemKey] = new MepSystemDescriptor(
                BmsCircuitSystemKey,
                "BMS Control / Data Circuit",
                "CTRL",
                "Controls",
                MepMedium.Bms,
                new RgbColor(110, 60, 175),
                4),
            [BmsPointsSystemKey] = new MepSystemDescriptor(
                BmsPointsSystemKey,
                "BMS Points (CSV)",
                "BMS",
                "Controls",
                MepMedium.Bms,
                new RgbColor(0, 128, 128),
                4)
        };

        var graph = new MepSchematicGraph(
            nodes,
            edges,
            levels,
            Array.Empty<SchematicDiagnosticIssue>(),
            systems);

        return new BmsSchematicBuildResult(graph, SchematicModelChecker.BuildSortedReport(findings));
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                }
                else if (ch == ',')
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(ch);
                }
            }
        }

        result.Add(current.ToString());
        return result;
    }
}
