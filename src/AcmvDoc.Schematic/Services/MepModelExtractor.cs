using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.Models;
using AcmvDoc.Core.Schematic;

namespace AcmvDoc.Schematic.Services;

public sealed record MepSystemOption(
    ElementId SystemId,
    MepSystemDescriptor Descriptor,
    int ElementCount)
{
    public string DisplayLabel
    {
        get
        {
            var mediumTag = Descriptor.Medium == MepMedium.Ductwork ? "Duct" : "Pipe";
            var abbrPart = string.IsNullOrWhiteSpace(Descriptor.SystemAbbreviation)
                ? string.Empty
                : $" [{Descriptor.SystemAbbreviation}]";
            var clsPart = string.IsNullOrWhiteSpace(Descriptor.SystemClassification)
                ? string.Empty
                : $" - {Descriptor.SystemClassification}";
            return $"[{mediumTag}] {Descriptor.SystemName}{abbrPart}{clsPart} ({ElementCount} elements)";
        }
    }
}

/// <summary>
/// Dynamically reads all Revit PipingSystem and MechanicalSystem instances (no hardcoded system names),
/// extracts their MEPSystemType line graphics as fallback styles, and walks physical piping/HVAC
/// connectors into pure AcmvDoc.Core snapshots with project-unit formatted parameter strings.
/// </summary>
public static partial class MepModelExtractor
{
    [GeneratedRegex(@"^\s*[-+]?\d[\d.,'\s]*(.*)$")]
    private static partial Regex NumericAndUnitRegex();

    public static IReadOnlyList<MepSystemOption> ListMepSystems(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var options = new List<MepSystemOption>();

        var pipingSystems = document.CollectElements()
            .OfClass<PipingSystem>()
            .ToElements()
            .OfType<PipingSystem>();

        foreach (var sys in pipingSystems)
        {
            options.Add(BuildSystemOption(document, sys, MepMedium.Piping));
        }

        var ductSystems = document.CollectElements()
            .OfClass<MechanicalSystem>()
            .ToElements()
            .OfType<MechanicalSystem>();

        foreach (var sys in ductSystems)
        {
            options.Add(BuildSystemOption(document, sys, MepMedium.Ductwork));
        }

        return options
            .OrderBy(o => o.Descriptor.Medium)
            .ThenBy(o => o.Descriptor.SystemClassification, StringComparer.OrdinalIgnoreCase)
            .ThenBy(o => o.Descriptor.SystemName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static (IReadOnlyList<MepModelElementSnapshot> Elements, IReadOnlyList<MepSystemDescriptor> Descriptors) ExtractSnapshots(
        Document document,
        IReadOnlyList<MepSystemOption> selectedSystems,
        bool includeUnknownSystemDiagnostics)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(selectedSystems);

        if (selectedSystems.Count == 0)
            return (Array.Empty<MepModelElementSnapshot>(), Array.Empty<MepSystemDescriptor>());

        var descriptors = new Dictionary<string, MepSystemDescriptor>(StringComparer.OrdinalIgnoreCase);
        var allowedDomains = new HashSet<Domain>();
        var selectedSystemIds = selectedSystems.Select(o => o.SystemId.Value).ToHashSet();
        var collectedById = new Dictionary<long, Element>();
        var queue = new Queue<Element>();

        void EnqueueElement(Element? element)
        {
            if (element is null || element is MEPSystem)
                return;

            if (collectedById.TryAdd(element.Id.Value, element))
                queue.Enqueue(element);
        }

        // 1. Seed with all elements inside the selected PipingSystem(s) and/or MechanicalSystem(s)
        foreach (var opt in selectedSystems)
        {
            descriptors.TryAdd(opt.Descriptor.SystemKey, opt.Descriptor);
            if (opt.Descriptor.Medium == MepMedium.Piping)
                allowedDomains.Add(Domain.DomainPiping);
            else if (opt.Descriptor.Medium == MepMedium.Ductwork)
                allowedDomains.Add(Domain.DomainHvac);

            var mepSys = opt.SystemId.ToElementOrDefault<MEPSystem>(document);
            if (mepSys is null)
                continue;

            EnqueueElement(mepSys.BaseEquipment);

            if (mepSys is PipingSystem ps && ps.PipingNetwork is not null)
            {
                foreach (Element member in ps.PipingNetwork)
                    EnqueueElement(member);
            }
            else if (mepSys is MechanicalSystem ms && ms.DuctNetwork is not null)
            {
                foreach (Element member in ms.DuctNetwork)
                    EnqueueElement(member);
            }
        }

        // 2. Walk physical piping/HVAC connectors via BFS + visited map so connected equipment,
        //    valves, dampers, terminals, and risers are included. Connectors that belong to a system
        //    the user did not select are not followed, so a chiller or AHU does not pull in its other systems.
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var connectorManager = GetConnectorManager(current);
            if (connectorManager is null)
                continue;

            foreach (Connector conn in connectorManager.Connectors)
            {
                if (!conn.IsPhysical() || !allowedDomains.Contains(conn.Domain) || !conn.IsConnected || BelongsToUnselectedSystem(conn, selectedSystemIds))
                    continue;

                foreach (Connector other in conn.AllRefs)
                {
                    if (other.ConnectorType == ConnectorType.Logical)
                        continue;

                    var owner = other.Owner;
                    if (owner is null || owner.Id == current.Id || owner is MEPSystem)
                        continue;

                    if (!IsSupportedMepElement(owner))
                        continue;

                    EnqueueElement(owner);
                }
            }
        }

        // 3. Optionally include unassigned-system pipes/ducts/fittings/accessories for Diagnostics CSV
        if (includeUnknownSystemDiagnostics)
        {
            var scanCategories = new List<BuiltInCategory>();
            if (allowedDomains.Contains(Domain.DomainPiping))
            {
                scanCategories.AddRange([
                    BuiltInCategory.OST_PipeCurves,
                    BuiltInCategory.OST_FlexPipeCurves,
                    BuiltInCategory.OST_PlaceHolderPipes,
                    BuiltInCategory.OST_PipeFitting,
                    BuiltInCategory.OST_PipeAccessory
                ]);
            }

            if (allowedDomains.Contains(Domain.DomainHvac))
            {
                scanCategories.AddRange([
                    BuiltInCategory.OST_DuctCurves,
                    BuiltInCategory.OST_FlexDuctCurves,
                    BuiltInCategory.OST_PlaceHolderDucts,
                    BuiltInCategory.OST_DuctFitting,
                    BuiltInCategory.OST_DuctAccessory
                ]);
            }

            if (scanCategories.Count > 0)
            {
                var filter = new ElementMulticategoryFilter(scanCategories);
                var unassignedCandidates = document.CollectElements()
                    .WherePasses(filter)
                    .Instances()
                    .ToElements();

                foreach (var elem in unassignedCandidates)
                {
                    if (collectedById.ContainsKey(elem.Id.Value))
                        continue;

                    var sysName = ReadStringParameter(elem, BuiltInParameter.RBS_SYSTEM_NAME_PARAM);
                    var sysCls = ReadStringParameter(elem, BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM);
                    if (string.IsNullOrWhiteSpace(sysName)
                        || string.Equals(sysCls, "Undefined", StringComparison.OrdinalIgnoreCase))
                    {
                        collectedById.TryAdd(elem.Id.Value, elem);
                    }
                }
            }
        }

        // 4. Convert Revit elements into pure AcmvDoc.Core snapshots
        var snapshots = new List<MepModelElementSnapshot>(collectedById.Count);
        foreach (var elem in collectedById.Values.OrderBy(e => e.Id.Value))
        {
            snapshots.Add(BuildElementSnapshot(document, elem, allowedDomains, selectedSystemIds, descriptors));
        }

        return (snapshots, descriptors.Values.ToList());
    }

    private static MepSystemOption BuildSystemOption(Document document, MEPSystem sys, MepMedium medium)
    {
        var sysName = sys.Name ?? string.Empty;
        var abbr = ReadStringParameter(sys, BuiltInParameter.RBS_DUCT_PIPE_SYSTEM_ABBREVIATION_PARAM);
        var cls = ReadStringParameter(sys, BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM);

        var (rgb, lineWeight) = ReadSystemTypeGraphics(document, sys);

        var count = 0;
        try
        {
            count = sys switch
            {
                PipingSystem ps when ps.PipingNetwork is not null => ps.PipingNetwork.Size,
                MechanicalSystem ms when ms.DuctNetwork is not null => ms.DuctNetwork.Size,
                _ => 0
            };
        }
        catch (Exception)
        {
            count = 0;
        }

        if (sys.BaseEquipment is not null)
            count++;

        var desc = new MepSystemDescriptor(
            SystemKey: SchematicClassifier.NormalizeSystemKey(sysName, cls),
            SystemName: sysName,
            SystemAbbreviation: abbr,
            SystemClassification: cls,
            Medium: medium,
            RevitLineColorRgb: rgb,
            RevitLineWeight: lineWeight);

        return new MepSystemOption(sys.Id, desc, count);
    }

    private static (RgbColor? Rgb, int? LineWeight) ReadSystemTypeGraphics(Document document, MEPSystem sys)
    {
        var sysType = sys.GetTypeId().ToElementOrDefault<MEPSystemType>(document);
        if (sysType is null)
            return (null, null);

        RgbColor? rgb = null;
        try
        {
            var c = sysType.LineColor;
            if (c is not null && c.IsValid)
                rgb = new RgbColor(c.Red, c.Green, c.Blue);
        }
        catch (Exception)
        {
            rgb = null;
        }

        int? lw = null;
        try
        {
            if (sysType.LineWeight is >= 1 and <= 16)
                lw = sysType.LineWeight;
        }
        catch (Exception)
        {
            lw = null;
        }

        return (rgb, lw);
    }

    private static MepModelElementSnapshot BuildElementSnapshot(
        Document document,
        Element element,
        HashSet<Domain> allowedDomains,
        HashSet<long> selectedSystemIds,
        Dictionary<string, MepSystemDescriptor> descriptors)
    {
        var categoryName = element.Category?.Name ?? string.Empty;
        var builtInCat = element.Category?.BuiltInCategory ?? BuiltInCategory.INVALID;
        var builtInCatName = builtInCat != BuiltInCategory.INVALID ? builtInCat.ToString() : categoryName;
        var familyAndType = ResolveFamilyAndType(document, element);
        var partTypeName = ReadPartTypeName(element);
        var mark = ReadStringParameter(element, BuiltInParameter.ALL_MODEL_MARK);

        var elemRole = ClassifyElementRole(builtInCat, element);
        var medium = ResolveMedium(builtInCat, element);

        var sysName = ReadStringParameter(element, BuiltInParameter.RBS_SYSTEM_NAME_PARAM);
        var sysAbbr = ReadStringParameter(element, BuiltInParameter.RBS_DUCT_PIPE_SYSTEM_ABBREVIATION_PARAM);
        var sysCls = ReadStringParameter(element, BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM);

        var (levelName, levelElevMm) = ResolveLevel(document, element);
        var sizeDisplay = ReadSizeDisplay(element, medium);
        var (flowDisplay, flowNumeric, flowUnit) = ReadFlowProjectUnits(element, medium);
        var slopeDisplay = medium == MepMedium.Piping ? ReadSlopeDisplay(element) : null;
        var (xMm, yMm, zMm, startZMm, endZMm, horizLenMm) = ReadGeometryMm(element);

        var connectors = ExtractConnectors(document, element, allowedDomains, selectedSystemIds, descriptors);

        // If element-level system or medium is absent (common on multi-system equipment), infer from connectors
        if (string.IsNullOrWhiteSpace(sysName))
        {
            var firstSysConn = connectors.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.SystemName));
            if (firstSysConn is not null)
            {
                sysName = firstSysConn.SystemName!;
                if (string.IsNullOrWhiteSpace(sysAbbr) && !string.IsNullOrWhiteSpace(firstSysConn.SystemAbbreviation))
                    sysAbbr = firstSysConn.SystemAbbreviation!;
                if (string.IsNullOrWhiteSpace(sysCls) && !string.IsNullOrWhiteSpace(firstSysConn.SystemClassification))
                    sysCls = firstSysConn.SystemClassification!;
            }
        }

        if (medium == MepMedium.Unknown)
        {
            var firstMedium = connectors.Select(c => c.Medium).FirstOrDefault(m => m != MepMedium.Unknown);
            if (firstMedium != MepMedium.Unknown)
                medium = firstMedium;
        }

        if (string.IsNullOrWhiteSpace(flowDisplay))
        {
            var bestConn = connectors
                .Where(c => !string.IsNullOrWhiteSpace(c.FlowDisplay))
                .OrderByDescending(c => c.FlowNumeric ?? 0)
                .FirstOrDefault();

            if (bestConn is not null)
            {
                flowDisplay = bestConn.FlowDisplay;
                flowNumeric = bestConn.FlowNumeric;
                flowUnit = ExtractUnitSuffix(bestConn.FlowDisplay);
            }
        }

        return new MepModelElementSnapshot(
            ElementId: element.Id.Value,
            CategoryName: categoryName,
            BuiltInCategoryName: builtInCatName,
            FamilyAndType: familyAndType,
            PartTypeName: partTypeName,
            Mark: string.IsNullOrWhiteSpace(mark) ? null : mark.Trim(),
            Medium: medium,
            ElementRole: elemRole,
            SystemName: string.IsNullOrWhiteSpace(sysName) ? null : sysName.Trim(),
            SystemAbbreviation: string.IsNullOrWhiteSpace(sysAbbr) ? null : sysAbbr.Trim(),
            SystemClassification: string.IsNullOrWhiteSpace(sysCls) ? null : sysCls.Trim(),
            LevelName: levelName,
            LevelElevationMm: levelElevMm,
            SizeDisplay: sizeDisplay,
            FlowDisplay: flowDisplay,
            FlowNumeric: flowNumeric,
            FlowUnitLabel: flowUnit,
            SlopeDisplay: slopeDisplay,
            XMm: xMm,
            YMm: yMm,
            ZMm: zMm,
            StartZMm: startZMm,
            EndZMm: endZMm,
            Connectors: connectors)
        {
            HorizontalLengthMm = horizLenMm
        };
    }

    private static List<MepConnectorSnapshot> ExtractConnectors(
        Document document,
        Element element,
        HashSet<Domain> allowedDomains,
        HashSet<long> selectedSystemIds,
        Dictionary<string, MepSystemDescriptor> descriptors)
    {
        var result = new List<MepConnectorSnapshot>();
        var manager = GetConnectorManager(element);
        if (manager is null)
            return result;

        foreach (Connector conn in manager.Connectors)
        {
            if (!conn.IsPhysical() || !allowedDomains.Contains(conn.Domain) || BelongsToUnselectedSystem(conn, selectedSystemIds))
                continue;

            var medium = conn.Domain == Domain.DomainHvac ? MepMedium.Ductwork : MepMedium.Piping;
            var connectedIds = new List<long>();
            string? connSysName = null;
            string? connSysAbbr = null;
            string? connSysCls = null;

            try
            {
                var mepSys = conn.MEPSystem;
                if (mepSys is not null)
                {
                    connSysName = mepSys.Name;
                    connSysAbbr = ReadStringParameter(mepSys, BuiltInParameter.RBS_DUCT_PIPE_SYSTEM_ABBREVIATION_PARAM);
                    connSysCls = ReadStringParameter(mepSys, BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM);

                    var key = SchematicClassifier.NormalizeSystemKey(connSysName, connSysCls);
                    if (!descriptors.ContainsKey(key) && !string.Equals(key, SchematicClassifier.UnknownSystemKey, StringComparison.Ordinal))
                    {
                        var (rgb, lw) = ReadSystemTypeGraphics(document, mepSys);
                        descriptors[key] = new MepSystemDescriptor(key, connSysName ?? key, connSysAbbr, connSysCls, medium, rgb, lw);
                    }
                }
            }
            catch (Exception)
            {
                // MEPSystem unavailable on disconnected connectors
            }

            if (conn.IsConnected)
            {
                foreach (Connector other in conn.AllRefs)
                {
                    if (other.ConnectorType == ConnectorType.Logical)
                        continue;

                    var owner = other.Owner;
                    if (owner is null || owner.Id == element.Id || owner is MEPSystem)
                        continue;

                    if (!connectedIds.Contains(owner.Id.Value))
                        connectedIds.Add(owner.Id.Value);
                }
            }

            var sizeDisplay = FormatConnectorSize(document, conn, medium);
            var (flowDisplay, flowNumeric) = FormatConnectorFlow(document, conn, medium);
            var direction = ReadConnectorDirection(conn);

            var origin = conn.Origin;
            result.Add(new MepConnectorSnapshot(
                ConnectorId: conn.Id,
                OwnerElementId: element.Id.Value,
                Medium: medium,
                IsConnected: connectedIds.Count > 0,
                ConnectedElementIds: connectedIds,
                XMm: origin.X.ToMillimeters(),
                YMm: origin.Y.ToMillimeters(),
                ZMm: origin.Z.ToMillimeters(),
                SizeDisplay: sizeDisplay,
                FlowDisplay: flowDisplay,
                FlowNumeric: flowNumeric,
                SystemName: connSysName,
                SystemAbbreviation: connSysAbbr,
                SystemClassification: connSysCls)
            {
                Direction = direction
            });
        }

        return result;
    }

    private static bool BelongsToUnselectedSystem(Connector conn, HashSet<long> selectedSystemIds)
    {
        try
        {
            return conn.MEPSystem is { } system && !selectedSystemIds.Contains(system.Id.Value);
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException)
        {
            return false; // No system assigned: keep it so the pre-check can report it.
        }
    }

    private static MepConnectorDirection ReadConnectorDirection(Connector conn)
    {
        try
        {
            return conn.Direction switch
            {
                FlowDirectionType.In => MepConnectorDirection.In,
                FlowDirectionType.Out => MepConnectorDirection.Out,
                FlowDirectionType.Bidirectional => MepConnectorDirection.Bidirectional,
                _ => MepConnectorDirection.Unknown
            };
        }
        catch (Exception)
        {
            return MepConnectorDirection.Unknown;
        }
    }

    private static string? FormatConnectorSize(Document document, Connector conn, MepMedium medium)
    {
        try
        {
            var units = document.GetUnits();
            var spec = medium == MepMedium.Ductwork ? SpecTypeId.DuctSize : SpecTypeId.PipeSize;

            if (conn.Shape == ConnectorProfileType.Round && conn.Radius > 0)
            {
                var diamStr = UnitFormatUtils.Format(units, spec, conn.Radius * 2.0, false);
                return medium == MepMedium.Ductwork ? $"Ø{diamStr}" : diamStr;
            }

            if (conn.Shape is ConnectorProfileType.Rectangular or ConnectorProfileType.Oval && conn.Width > 0 && conn.Height > 0)
            {
                var wStr = UnitFormatUtils.Format(units, spec, conn.Width, false);
                var hStr = UnitFormatUtils.Format(units, spec, conn.Height, false);
                return $"{wStr}x{hStr}";
            }
        }
        catch (Exception)
        {
            // Ignore connectors without size geometry
        }

        return null;
    }

    private static (string? Display, double? Numeric) FormatConnectorFlow(Document document, Connector conn, MepMedium medium)
    {
        try
        {
            if (conn.Flow <= 0)
                return (null, null);

            var spec = medium == MepMedium.Ductwork ? SpecTypeId.AirFlow : SpecTypeId.Flow;
            var units = document.GetUnits();
            var formatted = UnitFormatUtils.Format(units, spec, conn.Flow, false);
            var num = UnitUtils.ConvertFromInternalUnits(conn.Flow, units.GetFormatOptions(spec).GetUnitTypeId());
            return (formatted, num);
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    private static string? ReadSizeDisplay(Element element, MepMedium medium)
    {
        // RBS_CALCULATED_SIZE automatically formats in project units ("150 mm", "600x400 mm", "250 mm ø")
        var calcSize = ReadStringParameter(element, BuiltInParameter.RBS_CALCULATED_SIZE);
        if (!string.IsNullOrWhiteSpace(calcSize))
            return calcSize.Trim();

        if (medium == MepMedium.Ductwork)
        {
            var diam = ReadFormattedDoubleParam(element, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
            if (!string.IsNullOrWhiteSpace(diam))
                return $"Ø{diam}";

            var w = ReadFormattedDoubleParam(element, BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
            var h = ReadFormattedDoubleParam(element, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
            if (!string.IsNullOrWhiteSpace(w) && !string.IsNullOrWhiteSpace(h))
                return $"{w}x{h}";
        }
        else
        {
            var pipeDiam = ReadFormattedDoubleParam(element, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
            if (!string.IsNullOrWhiteSpace(pipeDiam))
                return pipeDiam;
        }

        return null;
    }

    private static (string? Display, double? Numeric, string? UnitLabel) ReadFlowProjectUnits(Element element, MepMedium medium)
    {
        var param = medium == MepMedium.Ductwork
            ? element.FindParameter(BuiltInParameter.RBS_DUCT_FLOW_PARAM)
                ?? element.FindParameter("Flow")
                ?? element.FindParameter("Airflow")
            : element.FindParameter(BuiltInParameter.RBS_PIPE_FLOW_PARAM)
                ?? element.FindParameter("Flow")
                ?? element.FindParameter("CHW Flow");

        if (param is null || !param.HasValue || param.StorageType != StorageType.Double)
            return (null, null, null);

        var raw = param.AsDouble();
        if (raw <= 0)
            return (null, null, null);

        var formatted = param.AsValueString();
        if (!string.IsNullOrWhiteSpace(formatted))
        {
            try
            {
                return (formatted.Trim(), UnitUtils.ConvertFromInternalUnits(raw, param.GetUnitTypeId()), ExtractUnitSuffix(formatted));
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                // A family parameter named "Flow" can be a plain number without a unit: show it, but do not calculate with it.
                return (formatted.Trim(), null, null);
            }
        }

        return (null, null, null);
    }

    private static string? ReadSlopeDisplay(Element element)
    {
        var param = element.FindParameter(BuiltInParameter.RBS_PIPE_SLOPE);
        if (param is null || !param.HasValue || param.StorageType != StorageType.Double)
            return null;

        if (Math.Abs(param.AsDouble()) < 1e-6)
            return null;

        var formatted = param.AsValueString();
        return string.IsNullOrWhiteSpace(formatted) ? null : formatted.Trim();
    }

    private static string? ReadFormattedDoubleParam(Element element, BuiltInParameter bip)
    {
        var param = element.FindParameter(bip);
        if (param is null || !param.HasValue || param.StorageType != StorageType.Double || param.AsDouble() <= 0)
            return null;

        var str = param.AsValueString();
        return string.IsNullOrWhiteSpace(str) ? null : str.Trim();
    }

    private static string? ReadPartTypeName(Element element)
    {
        if (element is FamilyInstance fi && fi.Symbol?.Family is not null)
        {
            var ptParam = fi.Symbol.Family.FindParameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
            if (ptParam is not null && ptParam.HasValue)
            {
                var ptStr = ptParam.AsValueString();
                if (!string.IsNullOrWhiteSpace(ptStr))
                    return ptStr.Trim();
            }
        }

        return null;
    }

    private static SchematicElementRole ClassifyElementRole(BuiltInCategory bic, Element element)
    {
        if (element is MEPCurve
            || bic is BuiltInCategory.OST_PipeCurves
                or BuiltInCategory.OST_FlexPipeCurves
                or BuiltInCategory.OST_PlaceHolderPipes
                or BuiltInCategory.OST_DuctCurves
                or BuiltInCategory.OST_FlexDuctCurves
                or BuiltInCategory.OST_PlaceHolderDucts)
        {
            return SchematicElementRole.Conduit;
        }

        if (bic is BuiltInCategory.OST_PipeFitting or BuiltInCategory.OST_DuctFitting)
        {
            return SchematicElementRole.Fitting;
        }

        return SchematicElementRole.DeviceOrEquipment;
    }

    private static MepMedium ResolveMedium(BuiltInCategory bic, Element element)
    {
        if (element is Duct or FlexDuct
            || bic is BuiltInCategory.OST_DuctCurves
                or BuiltInCategory.OST_FlexDuctCurves
                or BuiltInCategory.OST_PlaceHolderDucts
                or BuiltInCategory.OST_DuctFitting
                or BuiltInCategory.OST_DuctAccessory
                or BuiltInCategory.OST_DuctTerminal)
        {
            return MepMedium.Ductwork;
        }

        if (element is Pipe or FlexPipe
            || bic is BuiltInCategory.OST_PipeCurves
                or BuiltInCategory.OST_FlexPipeCurves
                or BuiltInCategory.OST_PlaceHolderPipes
                or BuiltInCategory.OST_PipeFitting
                or BuiltInCategory.OST_PipeAccessory
                or BuiltInCategory.OST_Sprinklers
                or BuiltInCategory.OST_PlumbingFixtures
                or BuiltInCategory.OST_PlumbingEquipment)
        {
            return MepMedium.Piping;
        }

        return MepMedium.Unknown;
    }

    private static ConnectorManager? GetConnectorManager(Element element) => element switch
    {
        MEPCurve curve => curve.ConnectorManager,
        FamilyInstance fi => fi.MEPModel?.ConnectorManager,
        _ => null
    };

    private static bool IsSupportedMepElement(Element element)
    {
        if (element is MEPCurve)
            return true;

        return element is FamilyInstance fi && fi.MEPModel?.ConnectorManager is not null;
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

        level ??= element.FindParameter(BuiltInParameter.RBS_START_LEVEL_PARAM)?.AsElementOrDefault<Level>();
        level ??= element.FindParameter(BuiltInParameter.SCHEDULE_LEVEL_PARAM)?.AsElementOrDefault<Level>();
        level ??= element.FindParameter(BuiltInParameter.FAMILY_LEVEL_PARAM)?.AsElementOrDefault<Level>();
        level ??= element.FindParameter(BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM)?.AsElementOrDefault<Level>();

        return level is not null ? (level.Name, level.Elevation.ToMillimeters()) : (null, null);
    }

    private static (double XMm, double YMm, double ZMm, double StartZMm, double EndZMm, double HorizontalLengthMm) ReadGeometryMm(Element element)
    {
        if (element.Location is LocationCurve locCurve && locCurve.Curve is not null)
        {
            var p0 = locCurve.Curve.GetEndPoint(0);
            var p1 = locCurve.Curve.GetEndPoint(1);
            var mid = (p0 + p1) * 0.5;
            var dx = (p1.X - p0.X).ToMillimeters();
            var dy = (p1.Y - p0.Y).ToMillimeters();
            return (
                mid.X.ToMillimeters(),
                mid.Y.ToMillimeters(),
                mid.Z.ToMillimeters(),
                p0.Z.ToMillimeters(),
                p1.Z.ToMillimeters(),
                Math.Sqrt(dx * dx + dy * dy));
        }

        if (element.Location is LocationPoint locPt && locPt.Point is not null)
        {
            var pt = locPt.Point;
            var z = pt.Z.ToMillimeters();
            return (pt.X.ToMillimeters(), pt.Y.ToMillimeters(), z, z, z, 0);
        }

        var bbox = element.get_BoundingBox(null);
        if (bbox is not null)
        {
            var mid = (bbox.Min + bbox.Max) * 0.5;
            return (
                mid.X.ToMillimeters(),
                mid.Y.ToMillimeters(),
                mid.Z.ToMillimeters(),
                bbox.Min.Z.ToMillimeters(),
                bbox.Max.Z.ToMillimeters(),
                0);
        }

        return (0, 0, 0, 0, 0, 0);
    }

    private static string ReadStringParameter(Element element, BuiltInParameter bip)
    {
        var param = element.FindParameter(bip);
        if (param is null || !param.HasValue)
            return string.Empty;

        return param.StorageType == StorageType.String
            ? param.AsString() ?? string.Empty
            : param.AsValueString() ?? string.Empty;
    }

    private static string? ExtractUnitSuffix(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var m = NumericAndUnitRegex().Match(text);
        if (m.Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value))
            return m.Groups[1].Value.Trim();

        return null;
    }
}
