using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.Schematic;

namespace AcmvDoc.Schematic.Services;

public sealed record ElectricalPanelOption(
    ElementId PanelId,
    string PanelName,
    string LevelName,
    int OutgoingCircuitCount)
{
    public string DisplayLabel => $"{PanelName} ({LevelName}, {OutgoingCircuitCount} power circuit(s))";
}

/// <summary>
/// Extracts Electrical panels (BaseEquipment) and power ElectricalSystem circuits strictly
/// from model parameters (panel name, circuit number, rating, wire size, voltage, poles/phase,
/// apparent load) without ever calculating or guessing missing values.
/// </summary>
public static class ElectricalModelExtractor
{
    public static IReadOnlyList<ElectricalPanelOption> ListPowerPanels(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var powerCircuits = CollectPowerCircuits(document);
        var outgoingCountByPanel = new Dictionary<long, int>();

        var panelElements = document.CollectElements()
            .OfCategory(BuiltInCategory.OST_ElectricalEquipment)
            .Instances()
            .ToElements()
            .ToDictionary(e => e.Id.Value, e => e);

        foreach (var ckt in powerCircuits)
        {
            var baseEq = ckt.BaseEquipment;
            if (baseEq is null)
                continue;

            panelElements.TryAdd(baseEq.Id.Value, baseEq);
            outgoingCountByPanel.TryGetValue(baseEq.Id.Value, out var count);
            outgoingCountByPanel[baseEq.Id.Value] = count + 1;
        }

        var options = new List<ElectricalPanelOption>();
        foreach (var (idVal, elem) in panelElements)
        {
            var name = ReadPanelName(elem);
            var (lvlName, _) = ResolveLevel(document, elem);
            outgoingCountByPanel.TryGetValue(idVal, out var count);
            options.Add(new ElectricalPanelOption(
                elem.Id,
                string.IsNullOrWhiteSpace(name) ? $"Panel #{idVal}" : name,
                lvlName ?? SchematicGraphBuilder.UnassignedLevelName,
                count));
        }

        return options
            .OrderByDescending(o => o.OutgoingCircuitCount)
            .ThenBy(o => o.PanelName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static (IReadOnlyList<ElectricalPanelSnapshot> Panels, IReadOnlyList<ElectricalCircuitSnapshot> Circuits) Extract(
        Document document,
        IReadOnlyCollection<ElementId> selectedPanelIds)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(selectedPanelIds);

        if (selectedPanelIds.Count == 0)
            return (Array.Empty<ElectricalPanelSnapshot>(), Array.Empty<ElectricalCircuitSnapshot>());

        var selectedSet = selectedPanelIds.Select(id => id.Value).ToHashSet();
        var allPowerCircuits = CollectPowerCircuits(document);

        var panelMap = new Dictionary<long, Element>();
        foreach (var id in selectedPanelIds)
        {
            var elem = id.ToElementOrDefault<Element>(document);
            if (elem is not null)
                panelMap.TryAdd(elem.Id.Value, elem);
        }

        // Include circuits fed from any selected panel (and pull in downstream sub-panels automatically)
        var includedCircuits = new List<ElectricalSystem>();
        var queue = new Queue<long>(selectedSet);
        var visitedPanels = new HashSet<long>(selectedSet);
        var seenCircuitIds = new HashSet<long>();

        while (queue.Count > 0)
        {
            var panelId = queue.Dequeue();
            foreach (var ckt in allPowerCircuits)
            {
                if (ckt.BaseEquipment is null || ckt.BaseEquipment.Id.Value != panelId)
                    continue;

                if (!seenCircuitIds.Add(ckt.Id.Value))
                    continue;

                includedCircuits.Add(ckt);

                if (ckt.Elements is not null)
                {
                    foreach (Element member in ckt.Elements)
                    {
                        if (IsPanelElement(member))
                        {
                            panelMap.TryAdd(member.Id.Value, member);
                            if (visitedPanels.Add(member.Id.Value))
                                queue.Enqueue(member.Id.Value);
                        }
                    }
                }
            }
        }

        var panelSnapshots = new List<ElectricalPanelSnapshot>(panelMap.Count);
        foreach (var elem in panelMap.Values.OrderBy(e => e.Id.Value))
        {
            var (lvlName, lvlElev) = ResolveLevel(document, elem);
            panelSnapshots.Add(new ElectricalPanelSnapshot(
                ElementId: elem.Id.Value,
                PanelName: ReadPanelName(elem),
                CategoryName: elem.Category?.Name ?? "Electrical Equipment",
                FamilyAndType: ResolveFamilyAndType(document, elem),
                LevelName: lvlName,
                LevelElevationMm: lvlElev,
                VoltageDisplay: ReadParamDisplay(elem, BuiltInParameter.RBS_ELEC_VOLTAGE),
                ApparentLoadDisplay: ReadParamDisplay(elem, BuiltInParameter.RBS_ELEC_APPARENT_LOAD),
                XMm: ReadXMm(elem)));
        }

        var circuitSnapshots = new List<ElectricalCircuitSnapshot>(includedCircuits.Count);
        foreach (var ckt in includedCircuits)
        {
            var downstreamPanels = new List<long>();
            var endLoads = new List<ElectricalLoadSnapshot>();

            if (ckt.Elements is not null)
            {
                foreach (Element member in ckt.Elements)
                {
                    if (member.Id == ckt.BaseEquipment?.Id)
                        continue;

                    if (IsPanelElement(member) && panelMap.ContainsKey(member.Id.Value))
                    {
                        if (!downstreamPanels.Contains(member.Id.Value))
                            downstreamPanels.Add(member.Id.Value);
                    }
                    else
                    {
                        var (lvlName, lvlElev) = ResolveLevel(document, member);
                        var mark = ReadStringParam(member, BuiltInParameter.ALL_MODEL_MARK);
                        endLoads.Add(new ElectricalLoadSnapshot(
                            ElementId: member.Id.Value,
                            Mark: string.IsNullOrWhiteSpace(mark) ? null : mark,
                            CategoryName: member.Category?.Name ?? "Electrical Load",
                            FamilyAndType: ResolveFamilyAndType(document, member),
                            LevelName: lvlName,
                            LevelElevationMm: lvlElev,
                            ApparentLoadDisplay: ReadParamDisplay(member, BuiltInParameter.RBS_ELEC_APPARENT_LOAD),
                            XMm: ReadXMm(member)));
                    }
                }
            }

            var polesRaw = ckt.FindParameter(BuiltInParameter.RBS_ELEC_NUMBER_OF_POLES);
            string? polesDisplay = null;
            if (polesRaw is not null && polesRaw.HasValue)
            {
                var pInt = polesRaw.StorageType == StorageType.Integer ? polesRaw.AsInteger() : 0;
                polesDisplay = pInt > 0 ? $"{pInt}P" : polesRaw.AsValueString();
            }

            circuitSnapshots.Add(new ElectricalCircuitSnapshot(
                ElementId: ckt.Id.Value,
                CircuitNumber: ReadStringParam(ckt, BuiltInParameter.RBS_ELEC_CIRCUIT_NUMBER),
                UpstreamPanelId: ckt.BaseEquipment?.Id.Value,
                RatingDisplay: ReadParamDisplay(ckt, BuiltInParameter.RBS_ELEC_CIRCUIT_RATING_PARAM),
                WireSizeDisplay: ReadStringParam(ckt, BuiltInParameter.RBS_ELEC_CIRCUIT_WIRE_SIZE_PARAM),
                VoltageDisplay: ReadParamDisplay(ckt, BuiltInParameter.RBS_ELEC_VOLTAGE),
                PolesOrPhaseDisplay: polesDisplay,
                ApparentLoadDisplay: ReadParamDisplay(ckt, BuiltInParameter.RBS_ELEC_APPARENT_LOAD),
                DownstreamPanelIds: downstreamPanels,
                EndLoads: endLoads));
        }

        return (panelSnapshots, circuitSnapshots);
    }

    private static List<ElectricalSystem> CollectPowerCircuits(Document document)
    {
        return document.CollectElements()
            .OfClass<ElectricalSystem>()
            .ToElements()
            .OfType<ElectricalSystem>()
            .Where(s => s.SystemType is ElectricalSystemType.PowerCircuit
                or ElectricalSystemType.PowerBalanced
                or ElectricalSystemType.PowerUnBalanced)
            .ToList();
    }

    private static bool IsPanelElement(Element element) =>
        element.Category?.BuiltInCategory == BuiltInCategory.OST_ElectricalEquipment;

    private static string? ReadPanelName(Element element)
    {
        var panelName = ReadStringParam(element, BuiltInParameter.RBS_ELEC_PANEL_NAME);
        if (!string.IsNullOrWhiteSpace(panelName))
            return panelName;

        var mark = ReadStringParam(element, BuiltInParameter.ALL_MODEL_MARK);
        return string.IsNullOrWhiteSpace(mark) ? null : mark;
    }

    private static string? ReadStringParam(Element element, BuiltInParameter bip)
    {
        var param = element.FindParameter(bip);
        if (param is null || !param.HasValue)
            return null;

        var val = param.StorageType == StorageType.String ? param.AsString() : param.AsValueString();
        return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
    }

    private static string? ReadParamDisplay(Element element, BuiltInParameter bip)
    {
        var param = element.FindParameter(bip);
        if (param is null || !param.HasValue)
            return null;

        if (param.StorageType == StorageType.Double && Math.Abs(param.AsDouble()) < 1e-9)
            return null;

        var val = param.AsValueString();
        return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
    }

    private static string ResolveFamilyAndType(Document document, Element element)
    {
        var typeElem = element.GetTypeId().ToElementOrDefault<ElementType>(document);
        if (typeElem is not null)
        {
            var fam = typeElem.FamilyName;
            var name = typeElem.Name;
            if (!string.IsNullOrWhiteSpace(fam) && !string.IsNullOrWhiteSpace(name))
                return $"{fam}: {name}";
            return !string.IsNullOrWhiteSpace(name) ? name : fam ?? element.Name;
        }
        return element.Name ?? string.Empty;
    }

    private static (string? LevelName, double? ElevationMm) ResolveLevel(Document document, Element element)
    {
        Level? level = null;
        if (element.LevelId is not null && element.LevelId != ElementId.InvalidElementId)
            level = element.LevelId.ToElementOrDefault<Level>(document);
        level ??= element.FindParameter(BuiltInParameter.SCHEDULE_LEVEL_PARAM)?.AsElementOrDefault<Level>();
        level ??= element.FindParameter(BuiltInParameter.FAMILY_LEVEL_PARAM)?.AsElementOrDefault<Level>();
        return level is not null ? (level.Name, level.Elevation.ToMillimeters()) : (null, null);
    }

    private static double ReadXMm(Element element)
    {
        if (element.Location is LocationPoint lp && lp.Point is not null)
            return lp.Point.X.ToMillimeters();
        var bb = element.get_BoundingBox(null);
        return bb is not null ? ((bb.Min.X + bb.Max.X) * 0.5).ToMillimeters() : 0.0;
    }
}
