using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.Schematic;

namespace AcmvDoc.Schematic.Services;

/// <summary>
/// Extracts ONLY control / data / communication circuits & devices present in the Revit model,
/// plus selectable mechanical/ACMV equipment (AHU, FCU, pump, fan, chiller) for BMS points CSV mapping.
/// </summary>
public static class BmsModelExtractor
{
    public static IReadOnlyList<BmsControlCircuitSnapshot> ListControlAndDataCircuits(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var systems = document.CollectElements()
            .OfClass<ElectricalSystem>()
            .ToElements()
            .OfType<ElectricalSystem>()
            .Where(s => s.SystemType is ElectricalSystemType.Controls
                or ElectricalSystemType.Data
                or ElectricalSystemType.Communication
                or ElectricalSystemType.Security
                or ElectricalSystemType.FireAlarm
                or ElectricalSystemType.Telephone
                or ElectricalSystemType.NurseCall)
            .ToList();

        var result = new List<BmsControlCircuitSnapshot>(systems.Count);
        foreach (var sys in systems)
        {
            var ctrl = sys.BaseEquipment;
            var ctrlMark = ctrl is not null
                ? ReadStringParam(ctrl, BuiltInParameter.RBS_ELEC_PANEL_NAME)
                    ?? ReadStringParam(ctrl, BuiltInParameter.ALL_MODEL_MARK)
                    ?? ctrl.Name
                : null;

            var devices = new List<BmsEquipmentItem>();
            if (sys.Elements is not null)
            {
                foreach (Element member in sys.Elements)
                {
                    if (ctrl is not null && member.Id == ctrl.Id)
                        continue;

                    devices.Add(BuildEquipmentItem(document, member));
                }
            }

            result.Add(new BmsControlCircuitSnapshot(
                ElementId: sys.Id.Value,
                CircuitNumber: ReadStringParam(sys, BuiltInParameter.RBS_ELEC_CIRCUIT_NUMBER),
                SystemTypeName: sys.SystemType.ToString(),
                ControllerElementId: ctrl?.Id.Value,
                ControllerMark: ctrlMark,
                ConnectedDevices: devices));
        }

        return result.OrderBy(c => c.SystemTypeName).ThenBy(c => c.CircuitNumber).ToList();
    }

    public static IReadOnlyList<BmsEquipmentItem> ListControllableEquipment(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var filter = new ElementMulticategoryFilter(new[]
        {
            BuiltInCategory.OST_MechanicalEquipment,
            BuiltInCategory.OST_PlumbingEquipment
        });

        var elements = document.CollectElements()
            .WherePasses(filter)
            .Instances()
            .ToElements();

        return elements
            .Select(e => BuildEquipmentItem(document, e))
            .OrderBy(e => e.Mark, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.ElementId)
            .ToList();
    }

    private static BmsEquipmentItem BuildEquipmentItem(Document document, Element elem)
    {
        var mark = ReadStringParam(elem, BuiltInParameter.ALL_MODEL_MARK);
        var typeElem = elem.GetTypeId().ToElementOrDefault<ElementType>(document);
        var famAndType = typeElem is not null && !string.IsNullOrWhiteSpace(typeElem.FamilyName)
            ? $"{typeElem.FamilyName}: {typeElem.Name}"
            : typeElem?.Name ?? elem.Name ?? string.Empty;

        Level? level = null;
        if (elem.LevelId is not null && elem.LevelId != ElementId.InvalidElementId)
            level = elem.LevelId.ToElementOrDefault<Level>(document);
        level ??= elem.FindParameter(BuiltInParameter.SCHEDULE_LEVEL_PARAM)?.AsElementOrDefault<Level>();
        level ??= elem.FindParameter(BuiltInParameter.FAMILY_LEVEL_PARAM)?.AsElementOrDefault<Level>();

        var xMm = elem.Location is LocationPoint lp && lp.Point is not null
            ? lp.Point.X.ToMillimeters()
            : 0.0;

        return new BmsEquipmentItem(
            ElementId: elem.Id.Value,
            Mark: SchematicClassifier.NormalizeTagOrTbc(mark),
            CategoryName: elem.Category?.Name ?? string.Empty,
            FamilyAndType: famAndType,
            LevelName: level?.Name ?? SchematicGraphBuilder.UnassignedLevelName,
            XMm: xMm);
    }

    private static string? ReadStringParam(Element element, BuiltInParameter bip)
    {
        var param = element.FindParameter(bip);
        if (param is null || !param.HasValue)
            return null;

        var val = param.StorageType == StorageType.String ? param.AsString() : param.AsValueString();
        return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
    }
}
