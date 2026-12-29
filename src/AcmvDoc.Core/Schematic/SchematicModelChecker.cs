using System.Globalization;
using System.Text;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Schematic;

public enum SchematicCheckSeverity
{
    Error = 0,
    Warning = 1
}

public enum SchematicCheckCode
{
    // Errors (block drawing by default until user clicks "Draw anyway")
    EmptySelection = 100,
    UnconnectedConnector = 101,
    DisconnectedSystem = 102,
    MissingSourceEquipment = 103,
    PanelCycle = 104,
    InvalidBmsCsv = 105,
    UnknownBmsEquipment = 106,

    // Warnings (advisory; do not block drawing)
    MissingMark = 200,
    MissingSize = 201,
    MissingFlow = 202,
    DuplicateMark = 203,
    MissingLevel = 204,
    FlowDirectionMismatch = 205,
    FlowBalanceMismatch = 206,
    UnknownSystem = 207
}

public sealed record SchematicCheckFinding(
    SchematicCheckSeverity Severity,
    SchematicCheckCode Code,
    long ElementId,
    string Category,
    string FamilyAndType,
    string Mark,
    string LevelName,
    string SystemName,
    string Details);

public sealed record SchematicPreCheckReport(
    IReadOnlyList<SchematicCheckFinding> Findings)
{
    public int ErrorCount => Findings.Count(f => f.Severity == SchematicCheckSeverity.Error);
    public int WarningCount => Findings.Count(f => f.Severity == SchematicCheckSeverity.Warning);
    public bool HasErrors => ErrorCount > 0;

    public HashSet<long> GetErrorElementIds() =>
        Findings
            .Where(f => f.Severity == SchematicCheckSeverity.Error && f.ElementId > 0)
            .Select(f => f.ElementId)
            .ToHashSet();
}

public sealed record SchematicPostDrawCheckResult(
    bool IsMatch,
    int GraphEquipmentAndTerminalCount,
    int DrawnEquipmentAndTerminalCount,
    int GraphNodeCount,
    int DrawnNodeCount,
    IReadOnlyList<string> MissingNodeIds,
    string Summary);

/// <summary>
/// Reusable pre-check and post-draw verification engine in AcmvDoc.Core (zero Revit API dependency).
/// Designed to be reused directly by future Model Check tools as well as Schematic generation.
/// </summary>
public static class SchematicModelChecker
{
    public static bool RequiresReplacementConfirmation(string? previousType, string requestedType) =>
        string.IsNullOrWhiteSpace(previousType) || previousType != requestedType;

    public static SchematicPreCheckReport CheckMepNetwork(
        IReadOnlyList<MepModelElementSnapshot> elements,
        MepSchematicGraph graph,
        AcmvDocConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(elements);
        ArgumentNullException.ThrowIfNull(graph);

        var findings = new List<SchematicCheckFinding>();
        var tolerancePct = config?.Schematic?.FlowBalanceTolerancePercent ?? 5.0;

        // 1. Error: Empty selection
        if (elements.Count == 0 || graph.IsEmpty)
        {
            findings.Add(new SchematicCheckFinding(
                SchematicCheckSeverity.Error,
                SchematicCheckCode.EmptySelection,
                0,
                string.Empty,
                string.Empty,
                SchematicClassifier.TbcText,
                string.Empty,
                string.Empty,
                "Selected system(s) contain no elements."));
            return BuildSortedReport(findings);
        }

        var byId = new Dictionary<long, MepModelElementSnapshot>(elements.Count);
        foreach (var e in elements)
            byId.TryAdd(e.ElementId, e);

        // 2. Error: Unconnected connectors & Warning: Unknown system
        foreach (var elem in byId.Values.OrderBy(e => e.ElementId))
        {
            var mark = SchematicClassifier.NormalizeTagOrTbc(elem.Mark);
            var level = string.IsNullOrWhiteSpace(elem.LevelName) ? SchematicGraphBuilder.UnassignedLevelName : elem.LevelName.Trim();
            var sys = string.IsNullOrWhiteSpace(elem.SystemName) ? SchematicClassifier.TbcText : elem.SystemName.Trim();

            var unconnected = elem.Connectors.Count(c => !c.IsConnected || !c.ConnectedElementIds.Any(id => id != elem.ElementId));
            if (unconnected > 0)
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Error,
                    SchematicCheckCode.UnconnectedConnector,
                    elem.ElementId,
                    elem.CategoryName,
                    elem.FamilyAndType,
                    mark,
                    level,
                    sys,
                    unconnected == 1 ? "1 unconnected MEP connector." : $"{unconnected} unconnected MEP connectors."));
            }

            var hasSystem = !string.IsNullOrWhiteSpace(elem.SystemName)
                || elem.Connectors.Any(c => !string.IsNullOrWhiteSpace(c.SystemName));
            if (!hasSystem)
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Warning,
                    SchematicCheckCode.UnknownSystem,
                    elem.ElementId,
                    elem.CategoryName,
                    elem.FamilyAndType,
                    mark,
                    level,
                    SchematicClassifier.TbcText,
                    "Element has no assigned MEP system."));
            }
        }

        // 3. Error: Disconnected system (multiple disconnected components within the same named system)
        CheckDisconnectedSystems(byId, findings);

        // 4. Error: Missing source / equipment (no Equipment, Pump, Fan, Panel, or Controller in graph)
        var hasSourceEquipment = graph.Nodes.Any(n => n.SymbolKind is
            SchematicSymbolKind.Equipment or
            SchematicSymbolKind.Pump or
            SchematicSymbolKind.Fan or
            SchematicSymbolKind.Panel or
            SchematicSymbolKind.Controller);
        if (!hasSourceEquipment)
        {
            var rep = byId.Values.OrderBy(e => e.ElementId).First();
            findings.Add(new SchematicCheckFinding(
                SchematicCheckSeverity.Error,
                SchematicCheckCode.MissingSourceEquipment,
                rep.ElementId,
                rep.CategoryName,
                rep.FamilyAndType,
                SchematicClassifier.NormalizeTagOrTbc(rep.Mark),
                string.IsNullOrWhiteSpace(rep.LevelName) ? SchematicGraphBuilder.UnassignedLevelName : rep.LevelName.Trim(),
                string.IsNullOrWhiteSpace(rep.SystemName) ? SchematicClassifier.TbcText : rep.SystemName.Trim(),
                "No source equipment (chiller, AHU, pump, fan, panel, or controller) found in selected network."));
        }

        // 5. Warnings: Missing Mark, Missing Level, Missing Size, Missing Flow
        var marksSeen = new Dictionary<string, List<MepModelElementSnapshot>>(StringComparer.OrdinalIgnoreCase);

        foreach (var elem in byId.Values.OrderBy(e => e.ElementId))
        {
            var mark = SchematicClassifier.NormalizeTagOrTbc(elem.Mark);
            var level = string.IsNullOrWhiteSpace(elem.LevelName) ? SchematicGraphBuilder.UnassignedLevelName : elem.LevelName.Trim();
            var sys = string.IsNullOrWhiteSpace(elem.SystemName) ? SchematicClassifier.TbcText : elem.SystemName.Trim();

            if (string.IsNullOrWhiteSpace(elem.LevelName))
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Warning,
                    SchematicCheckCode.MissingLevel,
                    elem.ElementId,
                    elem.CategoryName,
                    elem.FamilyAndType,
                    mark,
                    SchematicGraphBuilder.UnassignedLevelName,
                    sys,
                    "Element has no assigned Level."));
            }

            if (elem.ElementRole == SchematicElementRole.DeviceOrEquipment)
            {
                if (string.IsNullOrWhiteSpace(elem.Mark))
                {
                    findings.Add(new SchematicCheckFinding(
                        SchematicCheckSeverity.Warning,
                        SchematicCheckCode.MissingMark,
                        elem.ElementId,
                        elem.CategoryName,
                        elem.FamilyAndType,
                        SchematicClassifier.TbcText,
                        level,
                        sys,
                        "Equipment/device is missing Mark parameter."));
                }
                else
                {
                    var trimmedMark = elem.Mark.Trim();
                    if (!marksSeen.TryGetValue(trimmedMark, out var list))
                    {
                        list = new List<MepModelElementSnapshot>();
                        marksSeen[trimmedMark] = list;
                    }
                    list.Add(elem);
                }

                if (string.IsNullOrWhiteSpace(elem.FlowDisplay) && elem.FlowNumeric is not > 0)
                {
                    findings.Add(new SchematicCheckFinding(
                        SchematicCheckSeverity.Warning,
                        SchematicCheckCode.MissingFlow,
                        elem.ElementId,
                        elem.CategoryName,
                        elem.FamilyAndType,
                        mark,
                        level,
                        sys,
                        "Equipment/device is missing Flow parameter."));
                }
            }
            else if (elem.ElementRole == SchematicElementRole.Conduit)
            {
                if (string.IsNullOrWhiteSpace(elem.SizeDisplay))
                {
                    findings.Add(new SchematicCheckFinding(
                        SchematicCheckSeverity.Warning,
                        SchematicCheckCode.MissingSize,
                        elem.ElementId,
                        elem.CategoryName,
                        elem.FamilyAndType,
                        mark,
                        level,
                        sys,
                        "Pipe/duct is missing Size parameter."));
                }

                if (string.IsNullOrWhiteSpace(elem.FlowDisplay) && elem.FlowNumeric is not > 0)
                {
                    findings.Add(new SchematicCheckFinding(
                        SchematicCheckSeverity.Warning,
                        SchematicCheckCode.MissingFlow,
                        elem.ElementId,
                        elem.CategoryName,
                        elem.FamilyAndType,
                        mark,
                        level,
                        sys,
                        "Pipe/duct is missing Flow parameter."));
                }
            }
        }

        // 6. Warning: Duplicate Marks
        foreach (var (dupMark, list) in marksSeen)
        {
            if (list.Count < 2)
                continue;

            var allIds = string.Join(", ", list.Select(e => e.ElementId));
            foreach (var elem in list)
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Warning,
                    SchematicCheckCode.DuplicateMark,
                    elem.ElementId,
                    elem.CategoryName,
                    elem.FamilyAndType,
                    dupMark,
                    string.IsNullOrWhiteSpace(elem.LevelName) ? SchematicGraphBuilder.UnassignedLevelName : elem.LevelName.Trim(),
                    string.IsNullOrWhiteSpace(elem.SystemName) ? SchematicClassifier.TbcText : elem.SystemName.Trim(),
                    $"Duplicate Mark '{dupMark}' shared by ElementIds: {allIds}."));
            }
        }

        // 7. Warning: Flow direction mismatch (In connected to In, or Out connected to Out)
        CheckFlowDirections(byId, findings);

        // 8. Warning: Flow balance mismatch at junctions / tees (|In - Out| / max > tolerancePct)
        CheckFlowBalance(byId, tolerancePct, findings);

        return BuildSortedReport(findings);
    }

    public static SchematicPostDrawCheckResult VerifyPostDrawCounts(
        MepSchematicGraph graph,
        MepSchematicLayout layout,
        IReadOnlyCollection<string>? renderedNodeIds = null,
        int? createdTextNotes = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(layout);

        static bool IsCountedEquipmentOrTerminal(SchematicGraphNode n) =>
            n.SymbolKind != SchematicSymbolKind.Junction
            && n.SymbolKind != SchematicSymbolKind.OpenEnd;

        var expectedNodes = graph.Nodes.Where(IsCountedEquipmentOrTerminal).ToList();
        var expectedItemCount = expectedNodes.Sum(n => Math.Max(1, n.GroupedCount));

        var drawnPlaced = layout.PlacedNodes.Where(p => IsCountedEquipmentOrTerminal(p.Node)).ToList();
        if (renderedNodeIds is not null)
        {
            drawnPlaced = drawnPlaced.Where(p => renderedNodeIds.Contains(p.Node.NodeId)).ToList();
        }

        var drawnNodeIdSet = drawnPlaced.Select(p => p.Node.NodeId).ToHashSet(StringComparer.Ordinal);
        var missing = expectedNodes
            .Where(n => !drawnNodeIdSet.Contains(n.NodeId))
            .Select(n => $"{n.NodeId} ({n.Mark})")
            .ToList();

        var drawnItemCount = drawnPlaced.Sum(p => Math.Max(1, p.Node.GroupedCount));
        var isMatch = missing.Count == 0 && expectedItemCount == drawnItemCount && expectedNodes.Count == drawnPlaced.Count;

        var summary = isMatch
            ? $"Verified: {drawnItemCount} equipment/terminal items across {drawnPlaced.Count} schematic nodes match the model graph."
            : $"COUNT MISMATCH: Graph has {expectedItemCount} items ({expectedNodes.Count} nodes), but only {drawnItemCount} items ({drawnPlaced.Count} nodes) were drawn. Missing: {string.Join(", ", missing.Take(10))}";

        var expectedTexts = layout.Texts.Count(t => !string.IsNullOrWhiteSpace(t.Text));
        if (createdTextNotes is int actual && actual != expectedTexts)
        {
            summary = (isMatch ? "" : summary + " ") +
                $"INCOMPLETE: {actual}/{expectedTexts} text notes or tags drawn. Review annotations before issuing.";
            isMatch = false;
        }

        return new SchematicPostDrawCheckResult(
            IsMatch: isMatch,
            GraphEquipmentAndTerminalCount: expectedItemCount,
            DrawnEquipmentAndTerminalCount: drawnItemCount,
            GraphNodeCount: expectedNodes.Count,
            DrawnNodeCount: drawnPlaced.Count,
            MissingNodeIds: missing,
            Summary: summary);
    }

    public static string BuildCheckCsv(SchematicPreCheckReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        sb.AppendLine("Severity,Code,ElementId,Category,FamilyAndType,Mark,Level,SystemName,Details");

        foreach (var f in report.Findings)
        {
            sb.Append(DrawingRegisterWriter.EscapeCsv(f.Severity.ToString())).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(f.Code.ToString())).Append(',');
            sb.Append(f.ElementId.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(f.Category)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(f.FamilyAndType)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(f.Mark)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(f.LevelName)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(f.SystemName)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(f.Details));
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static void WriteCheckCsv(string filePath, SchematicPreCheckReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(report);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.Write(BuildCheckCsv(report));
    }

    private static void CheckDisconnectedSystems(
        Dictionary<long, MepModelElementSnapshot> byId,
        List<SchematicCheckFinding> findings)
    {
        // Build global physical adjacency (allowing bridges through shared equipment between systems)
        var adj = new Dictionary<long, HashSet<long>>(byId.Count);
        foreach (var id in byId.Keys)
            adj[id] = new HashSet<long>();

        foreach (var elem in byId.Values)
        {
            foreach (var c in elem.Connectors)
            {
                if (!c.IsConnected)
                    continue;
                foreach (var target in c.ConnectedElementIds)
                {
                    if (target != elem.ElementId && byId.ContainsKey(target))
                    {
                        adj[elem.ElementId].Add(target);
                        adj[target].Add(elem.ElementId);
                    }
                }
            }
        }

        // For each named system, verify its elements belong to a single connected subgraph
        var bySystem = byId.Values
            .Where(e => !string.IsNullOrWhiteSpace(e.SystemName))
            .GroupBy(e => e.SystemName!.Trim(), StringComparer.OrdinalIgnoreCase);

        foreach (var grp in bySystem)
        {
            var sysIds = grp.Select(e => e.ElementId).ToHashSet();
            if (sysIds.Count <= 1)
                continue;

            var visited = new HashSet<long>();
            var components = new List<List<long>>();

            foreach (var start in sysIds.OrderBy(x => x))
            {
                if (!visited.Add(start))
                    continue;

                var comp = new List<long>();
                var q = new Queue<long>();
                q.Enqueue(start);
                while (q.Count > 0)
                {
                    var curr = q.Dequeue();
                    if (sysIds.Contains(curr))
                        comp.Add(curr);

                    foreach (var next in adj[curr])
                    {
                        // Walk through same-system elements or bridging equipment
                        if ((sysIds.Contains(next) || byId[next].ElementRole == SchematicElementRole.DeviceOrEquipment)
                            && visited.Add(next))
                        {
                            q.Enqueue(next);
                        }
                    }
                }

                if (comp.Count > 0)
                    components.Add(comp);
            }

            if (components.Count > 1)
            {
                // Flag secondary disconnected fragments
                foreach (var fragment in components.Skip(1))
                {
                    var rep = byId[fragment.Min()];
                    findings.Add(new SchematicCheckFinding(
                        SchematicCheckSeverity.Error,
                        SchematicCheckCode.DisconnectedSystem,
                        rep.ElementId,
                        rep.CategoryName,
                        rep.FamilyAndType,
                        SchematicClassifier.NormalizeTagOrTbc(rep.Mark),
                        string.IsNullOrWhiteSpace(rep.LevelName) ? SchematicGraphBuilder.UnassignedLevelName : rep.LevelName.Trim(),
                        grp.Key,
                        $"System '{grp.Key}' is broken into {components.Count} disconnected segments (isolated segment of {fragment.Count} element(s))."));
                }
            }
        }
    }

    private static void CheckFlowDirections(
        Dictionary<long, MepModelElementSnapshot> byId,
        List<SchematicCheckFinding> findings)
    {
        var checkedPairs = new HashSet<(long, long)>();

        foreach (var elem in byId.Values.OrderBy(e => e.ElementId))
        {
            foreach (var c in elem.Connectors)
            {
                if (!c.IsConnected || c.Direction is MepConnectorDirection.Unknown or MepConnectorDirection.Bidirectional)
                    continue;

                foreach (var targetId in c.ConnectedElementIds)
                {
                    if (!byId.TryGetValue(targetId, out var target))
                        continue;

                    var pair = elem.ElementId <= targetId ? (elem.ElementId, targetId) : (targetId, elem.ElementId);
                    if (!checkedPairs.Add(pair))
                        continue;

                    var matchingTargetConn = target.Connectors.FirstOrDefault(tc =>
                        tc.IsConnected && tc.ConnectedElementIds.Contains(elem.ElementId));

                    if (matchingTargetConn is null || matchingTargetConn.Direction is MepConnectorDirection.Unknown or MepConnectorDirection.Bidirectional)
                        continue;

                    // Valid connection is In <-> Out; conflict is In <-> In or Out <-> Out
                    if (c.Direction == matchingTargetConn.Direction)
                    {
                        findings.Add(new SchematicCheckFinding(
                            SchematicCheckSeverity.Warning,
                            SchematicCheckCode.FlowDirectionMismatch,
                            elem.ElementId,
                            elem.CategoryName,
                            elem.FamilyAndType,
                            SchematicClassifier.NormalizeTagOrTbc(elem.Mark),
                            string.IsNullOrWhiteSpace(elem.LevelName) ? SchematicGraphBuilder.UnassignedLevelName : elem.LevelName.Trim(),
                            string.IsNullOrWhiteSpace(elem.SystemName) ? SchematicClassifier.TbcText : elem.SystemName.Trim(),
                            $"Flow direction conflict ({c.Direction} connected to {matchingTargetConn.Direction}) between ElementId {elem.ElementId} and ElementId {targetId}."));
                    }
                }
            }
        }
    }

    private static void CheckFlowBalance(
        Dictionary<long, MepModelElementSnapshot> byId,
        double tolerancePct,
        List<SchematicCheckFinding> findings)
    {
        foreach (var elem in byId.Values.OrderBy(e => e.ElementId))
        {
            // Check flow conservation on multi-connector fittings/junctions/devices where In and Out connectors both have numeric flows
            var inFlows = elem.Connectors
                .Where(c => c.Direction == MepConnectorDirection.In && c.FlowNumeric is > 0)
                .Select(c => c.FlowNumeric!.Value)
                .ToList();

            var outFlows = elem.Connectors
                .Where(c => c.Direction == MepConnectorDirection.Out && c.FlowNumeric is > 0)
                .Select(c => c.FlowNumeric!.Value)
                .ToList();

            if (inFlows.Count == 0 || outFlows.Count == 0)
                continue;

            var sumIn = inFlows.Sum();
            var sumOut = outFlows.Sum();
            var reference = Math.Max(sumIn, sumOut);
            if (reference <= 0)
                continue;

            var diffPct = Math.Abs(sumIn - sumOut) / reference * 100.0;
            if (diffPct > tolerancePct + 1e-6)
            {
                findings.Add(new SchematicCheckFinding(
                    SchematicCheckSeverity.Warning,
                    SchematicCheckCode.FlowBalanceMismatch,
                    elem.ElementId,
                    elem.CategoryName,
                    elem.FamilyAndType,
                    SchematicClassifier.NormalizeTagOrTbc(elem.Mark),
                    string.IsNullOrWhiteSpace(elem.LevelName) ? SchematicGraphBuilder.UnassignedLevelName : elem.LevelName.Trim(),
                    string.IsNullOrWhiteSpace(elem.SystemName) ? SchematicClassifier.TbcText : elem.SystemName.Trim(),
                    $"Flow balance mismatch: In={sumIn:0.##}, Out={sumOut:0.##} ({diffPct:0.1}% diff > {tolerancePct:0.1}% tolerance)."));
            }
        }
    }

    internal static SchematicPreCheckReport BuildSortedReport(List<SchematicCheckFinding> findings)
    {
        var sorted = findings
            .OrderBy(f => f.Severity)
            .ThenBy(f => f.Code)
            .ThenBy(f => f.ElementId)
            .ToList();

        return new SchematicPreCheckReport(sorted);
    }
}
