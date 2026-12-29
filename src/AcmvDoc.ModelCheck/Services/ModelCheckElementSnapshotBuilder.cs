using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.ModelCheck;
using AcmvDoc.Core.Models;

namespace AcmvDoc.ModelCheck.Services;

/// <summary>
/// Builds pure <see cref="ModelCheckElementSnapshot"/> objects from Revit elements.
/// Uses Nice3point.Revit.Extensions accessors, Level.ProjectElevation, and UnitUtils
/// (never parses formatted display text).
/// </summary>
internal static class ModelCheckElementSnapshotBuilder
{
    private static readonly string[] AcmvGenericKeywords =
    [
        "ACMV", "HVAC", "DUCT", "PLENUM", "AHU", "FCU", "PAU", "MAU", "VAV", "CHILLER",
        "DIFFUSER", "GRILLE", "LOUVRE", "LOUVER", "DAMPER", "FAN", "CHWS", "CHWR", "CONDENSATE"
    ];

    public static bool IsGenericModelUsedAsAcmv(Document doc, Element elem)
    {
        if (elem is FamilyInstance fi && fi.MEPModel?.ConnectorManager is { } cm)
        {
            foreach (Connector conn in cm.Connectors)
            {
                if (conn.Domain is Domain.DomainHvac or Domain.DomainPiping)
                    return true;
            }
        }

        var typeElem = elem.GetTypeId().ToElementOrDefault<ElementType>(doc);
        var text = $"{typeElem?.FamilyName} {typeElem?.Name} {elem.Name}".ToUpperInvariant();
        return AcmvGenericKeywords.Any(k => text.Contains(k, StringComparison.Ordinal));
    }

    public static ModelCheckElementSnapshot Build(
        Document doc,
        Element elem,
        string modelKey,
        string modelDisplayName,
        Transform transform,
        ModelCheckConfig config,
        List<ModelCheckNotCheckedItem> notChecked)
    {
        var bic = elem.Category is not null
            ? (BuiltInCategory)elem.Category.Id.Value
            : BuiltInCategory.INVALID;

        var categoryKey = bic == BuiltInCategory.INVALID ? "Unknown" : bic.ToString();
        var categoryDisplay = elem.Category?.Name ?? categoryKey;
        var typeElem = elem.GetTypeId().ToElementOrDefault<ElementType>(doc);

        var familyName = typeElem?.FamilyName ?? string.Empty;
        var typeName = typeElem?.Name ?? elem.Name ?? string.Empty;
        var familyAndType = !string.IsNullOrWhiteSpace(familyName)
            ? $"{familyName}: {typeName}"
            : typeName;

        var isGenericModel = bic == BuiltInCategory.OST_GenericModel;
        var isInPlace = elem is FamilyInstance fiPlace && fiPlace.Symbol?.Family?.IsInPlace == true;
        var (isElbow, isSquareElbow) = DetectElbowFlags(elem, bic, familyAndType);

        var systemClass = elem.FindParameter(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM)?.AsString() ?? string.Empty;
        var systemName = elem.FindParameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString() ?? string.Empty;

        var (shape, widthMm, heightMm, diaMm, nominalMm, sizeDisplay) = ReadSize(elem);
        var flowLps = bic == BuiltInCategory.OST_DuctTerminal ? ReadFlowLps(elem) : null;
        var (hasLevel, levelName, levelElevMm) = ResolveLevel(doc, elem, transform);
        var worldBox = ComputeWorldBoundsMm(elem, transform);
        var (hasIns, insThickMm) = ReadInsulation(doc, elem, bic, modelDisplayName, notChecked);
        var (hasMatParam, matName) = ReadMaterial(doc, elem, typeElem);
        var connectors = ModelCheckConnectorExtractor.ExtractConnectors(elem, modelKey, transform, modelDisplayName, notChecked);
        var reqParams = ExtractRequiredParameters(elem, typeElem, categoryKey, config);

        return new ModelCheckElementSnapshot(
            ElementId: elem.Id.Value,
            UniqueId: elem.UniqueId,
            ModelKey: modelKey,
            ModelDisplayName: modelDisplayName,
            CategoryKey: categoryKey,
            CategoryDisplayName: categoryDisplay,
            FamilyName: familyName,
            TypeName: typeName,
            FamilyAndType: familyAndType,
            IsInPlaceFamily: isInPlace,
            IsGenericModel: isGenericModel,
            IsElbow: isElbow,
            IsSquareElbow: isSquareElbow,
            SystemClassification: systemClass.Trim(),
            SystemName: systemName.Trim(),
            SizeDisplay: sizeDisplay,
            NominalSizeMm: nominalMm,
            WidthMm: widthMm,
            HeightMm: heightMm,
            DiameterMm: diaMm,
            Shape: shape,
            FlowLps: flowLps,
            HasLevel: hasLevel,
            LevelName: levelName,
            LevelProjectElevationMm: levelElevMm,
            BoundingBoxMm: worldBox,
            HasInsulation: hasIns,
            InsulationThicknessMm: insThickMm,
            HasMaterialParameter: hasMatParam,
            MaterialName: matName,
            Connectors: connectors,
            RequiredParameters: reqParams);
    }

    private static (bool IsElbow, bool IsSquare) DetectElbowFlags(Element elem, BuiltInCategory bic, string familyAndType)
    {
        if (bic is not (BuiltInCategory.OST_DuctFitting or BuiltInCategory.OST_PipeFitting))
            return (false, false);

        // The family's part type decides; names are only used when Revit gives no part type.
        var partType = elem is FamilyInstance fi && fi.MEPModel is MechanicalFitting mf ? mf.PartType : PartType.Undefined;
        var isElbow = partType == PartType.Elbow;
        if (partType == PartType.Undefined)
        {
            var upper = familyAndType.ToUpperInvariant();
            isElbow = upper.Contains("ELBOW", StringComparison.Ordinal) || upper.Contains("BEND", StringComparison.Ordinal);
        }

        if (!isElbow)
            return (false, false);

        var nameUpper = familyAndType.ToUpperInvariant();
        var isSquare = nameUpper.Contains("MITER", StringComparison.Ordinal)
            || nameUpper.Contains("MITRE", StringComparison.Ordinal)
            || nameUpper.Contains("SQUARE", StringComparison.Ordinal);

        return (true, isSquare);
    }

    private static (ConnectorShapeKind Shape, double? WidthMm, double? HeightMm, double? DiaMm, double? NominalMm, string Display) ReadSize(Element elem)
    {
        var sizeParam = elem.FindParameter(BuiltInParameter.RBS_CALCULATED_SIZE);
        var display = sizeParam?.AsString() ?? sizeParam?.AsValueString() ?? string.Empty;

        var diaParam = elem.FindParameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)
            ?? elem.FindParameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
        if (diaParam is not null && diaParam.StorageType == StorageType.Double && diaParam.HasValue)
        {
            var mm = diaParam.AsDouble().ToMillimeters();
            if (mm > 0)
            {
                var rounded = Math.Round(mm, 1);
                if (string.IsNullOrWhiteSpace(display))
                    display = string.Create(CultureInfo.InvariantCulture, $"D{rounded:0.0}");
                return (ConnectorShapeKind.Round, null, null, rounded, rounded, display.Trim());
            }
        }

        var wParam = elem.FindParameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
        var hParam = elem.FindParameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
        if (wParam is not null && hParam is not null
            && wParam.StorageType == StorageType.Double && hParam.StorageType == StorageType.Double
            && wParam.HasValue && hParam.HasValue)
        {
            var w = Math.Round(wParam.AsDouble().ToMillimeters(), 1);
            var h = Math.Round(hParam.AsDouble().ToMillimeters(), 1);
            if (w > 0 && h > 0)
            {
                if (string.IsNullOrWhiteSpace(display))
                    display = string.Create(CultureInfo.InvariantCulture, $"{w:0.0}x{h:0.0}");
                var shape = elem is Duct duct && duct.DuctType?.Shape == ConnectorProfileType.Oval
                    ? ConnectorShapeKind.Oval
                    : ConnectorShapeKind.Rectangular;
                return (shape, w, h, null, Math.Max(w, h), display.Trim());
            }
        }

        return (ConnectorShapeKind.Unknown, null, null, null, null, display.Trim());
    }

    /// <summary>Reads terminal airflow strictly using UnitUtils (never parses formatted display text).</summary>
    private static double? ReadFlowLps(Element elem)
    {
        var flowParam = elem.FindParameter(BuiltInParameter.RBS_DUCT_FLOW_PARAM);
        if (flowParam is not null && flowParam.StorageType == StorageType.Double && flowParam.HasValue)
        {
            var lps = UnitUtils.ConvertFromInternalUnits(flowParam.AsDouble(), UnitTypeId.LitersPerSecond);
            return Math.Round(lps, 2);
        }

        if (elem is FamilyInstance fi && fi.MEPModel?.ConnectorManager is { } cm)
        {
            foreach (Connector conn in cm.Connectors)
            {
                if (conn.Domain == Domain.DomainHvac && conn.ConnectorType != ConnectorType.Logical)
                {
                    var lps = UnitUtils.ConvertFromInternalUnits(conn.Flow, UnitTypeId.LitersPerSecond);
                    return Math.Round(lps, 2);
                }
            }
        }

        return null;
    }

    internal static (bool HasLevel, string LevelName, double? ProjectElevationMm) ResolveLevel(
        Document doc,
        Element elem,
        Transform transform)
    {
        Level? lvl = null;
        if (elem.LevelId != ElementId.InvalidElementId)
            lvl = elem.LevelId.ToElementOrDefault<Level>(doc);

        lvl ??= elem.FindParameter(BuiltInParameter.RBS_START_LEVEL_PARAM)?.AsElementOrDefault<Level>()
            ?? elem.FindParameter(BuiltInParameter.FAMILY_LEVEL_PARAM)?.AsElementOrDefault<Level>()
            ?? elem.FindParameter(BuiltInParameter.SCHEDULE_LEVEL_PARAM)?.AsElementOrDefault<Level>();

        if (lvl is null)
            return (false, "Unassigned", null);

        var worldElev = transform.OfPoint(new XYZ(0, 0, lvl.ProjectElevation)).Z.ToMillimeters();
        return (true, string.IsNullOrWhiteSpace(lvl.Name) ? "Unassigned" : lvl.Name, Math.Round(worldElev, 1));
    }

    private static (bool HasInsulation, double ThicknessMm) ReadInsulation(
        Document doc,
        Element elem,
        BuiltInCategory bic,
        string modelDisplayName,
        List<ModelCheckNotCheckedItem> notChecked)
    {
        if (bic is not (BuiltInCategory.OST_DuctCurves or BuiltInCategory.OST_DuctFitting
            or BuiltInCategory.OST_PipeCurves or BuiltInCategory.OST_PipeFitting))
        {
            return (false, 0.0);
        }

        try
        {
            double maxMm = 0.0;
            var hasIns = false;
            // Internally lined ducts are thermally covered too, so lining counts.
            var insIds = InsulationLiningBase.GetInsulationIds(doc, elem.Id)
                .Concat(InsulationLiningBase.GetLiningIds(doc, elem.Id))
                .ToList();
            if (insIds.Count > 0)
            {
                foreach (var insId in insIds)
                {
                    var insElem = insId.ToElementOrDefault<InsulationLiningBase>(doc);
                    if (insElem is null)
                        continue;

                    hasIns = true;
                    var thickParam = insElem.FindParameter(BuiltInParameter.RBS_INSULATION_THICKNESS)
                        ?? insElem.FindParameter(BuiltInParameter.RBS_LINING_THICKNESS);
                    if (thickParam is not null && thickParam.StorageType == StorageType.Double && thickParam.HasValue)
                        maxMm = Math.Max(maxMm, thickParam.AsDouble().ToMillimeters());
                }
            }

            if (!hasIns)
            {
                var refThick = elem.FindParameter(BuiltInParameter.RBS_REFERENCE_INSULATION_THICKNESS);
                if (refThick is not null && refThick.StorageType == StorageType.Double && refThick.HasValue)
                {
                    var mm = refThick.AsDouble().ToMillimeters();
                    if (mm > 0)
                    {
                        hasIns = true;
                        maxMm = mm;
                    }
                }
            }

            return (hasIns, Math.Round(maxMm, 1));
        }
        catch (Exception ex)
        {
            notChecked.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.ExtractionError,
                ModelCheckRuleId.INSULATION,
                modelDisplayName,
                elem.Id.Value,
                elem.UniqueId,
                elem.Category?.Name ?? "Unknown",
                $"Failed to read insulation for Element {elem.Id.Value}: {ex.Message}"));
            return (false, 0.0);
        }
    }

    private static (bool HasParameter, string MaterialName) ReadMaterial(Document doc, Element elem, ElementType? typeElem)
    {
        var param = elem.FindParameter(BuiltInParameter.MATERIAL_ID_PARAM)
            ?? elem.FindParameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)
            ?? elem.LookupParameter("Material")
            ?? typeElem?.LookupParameter("Material");

        if (param is null)
        {
            if (elem is Pipe pipe && pipe.PipeSegment is { } seg)
            {
                var segMat = seg.MaterialId.ToElementOrDefault<Material>(doc);
                return (true, segMat?.Name ?? string.Empty);
            }
            return (false, string.Empty);
        }

        if (param.StorageType == StorageType.ElementId)
        {
            var matId = param.AsElementId();
            if (matId == ElementId.InvalidElementId)
                return (true, string.Empty);
            var mat = matId.ToElementOrDefault<Material>(doc);
            return (true, mat?.Name ?? string.Empty);
        }

        return param.StorageType == StorageType.String
            ? (true, param.AsString() ?? string.Empty)
            : (true, param.AsValueString() ?? string.Empty);
    }

    private static IReadOnlyList<ParameterCheckSnapshot> ExtractRequiredParameters(
        Element elem,
        ElementType? typeElem,
        string categoryKey,
        ModelCheckConfig config)
    {
        if (!config.RequiredParametersByCategory.TryGetValue(categoryKey, out var names) || names.Count == 0)
            return Array.Empty<ParameterCheckSnapshot>();

        var result = new List<ParameterCheckSnapshot>(names.Count);
        foreach (var rawName in names)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                continue;

            var name = rawName.Trim();
            var instParam = elem.LookupParameter(name);
            var typeParam = typeElem?.LookupParameter(name);

            if (instParam is null && typeParam is null)
            {
                result.Add(new ParameterCheckSnapshot(name, ParameterPresenceKind.DoesNotExist, "None", string.Empty));
                continue;
            }

            var scope = instParam is not null && typeParam is not null ? "Instance+Type" : instParam is not null ? "Instance" : "Type";
            if (TryGetPopulatedValue(instParam, out var instVal))
                result.Add(new ParameterCheckSnapshot(name, ParameterPresenceKind.Populated, "Instance", instVal));
            else if (TryGetPopulatedValue(typeParam, out var typeVal))
                result.Add(new ParameterCheckSnapshot(name, ParameterPresenceKind.Populated, "Type", typeVal));
            else
                result.Add(new ParameterCheckSnapshot(name, ParameterPresenceKind.Empty, scope, string.Empty));
        }

        return result;
    }

    private static bool TryGetPopulatedValue(Parameter? param, out string value)
    {
        value = string.Empty;
        if (param is null || !param.HasValue)
            return false;

        switch (param.StorageType)
        {
            case StorageType.String:
                var str = param.AsString();
                if (string.IsNullOrWhiteSpace(str))
                    return false;
                value = str.Trim();
                return true;

            case StorageType.ElementId:
                var id = param.AsElementId();
                if (id == ElementId.InvalidElementId)
                    return false;
                value = param.AsValueString() ?? id.Value.ToString(CultureInfo.InvariantCulture);
                return true;

            case StorageType.Double:
            case StorageType.Integer:
                value = param.AsValueString() ?? param.AsInteger().ToString(CultureInfo.InvariantCulture);
                return true;

            default:
                return false;
        }
    }

    internal static BoundingBoxMm? ComputeWorldBoundsMm(Element elem, Transform transform)
    {
        var bb = elem.get_BoundingBox(null);
        return bb is null ? null : TransformBoxToWorldMm(bb, transform);
    }

    internal static BoundingBoxMm TransformBoxToWorldMm(BoundingBoxXYZ bb, Transform transform)
    {
        var corners = new[]
        {
            new XYZ(bb.Min.X, bb.Min.Y, bb.Min.Z), new XYZ(bb.Max.X, bb.Min.Y, bb.Min.Z),
            new XYZ(bb.Min.X, bb.Max.Y, bb.Min.Z), new XYZ(bb.Max.X, bb.Max.Y, bb.Min.Z),
            new XYZ(bb.Min.X, bb.Min.Y, bb.Max.Z), new XYZ(bb.Max.X, bb.Min.Y, bb.Max.Z),
            new XYZ(bb.Min.X, bb.Max.Y, bb.Max.Z), new XYZ(bb.Max.X, bb.Max.Y, bb.Max.Z)
        };

        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

        foreach (var c in corners)
        {
            var w = transform.OfPoint(c);
            minX = Math.Min(minX, w.X);
            minY = Math.Min(minY, w.Y);
            minZ = Math.Min(minZ, w.Z);
            maxX = Math.Max(maxX, w.X);
            maxY = Math.Max(maxY, w.Y);
            maxZ = Math.Max(maxZ, w.Z);
        }

        return new BoundingBoxMm(
            minX.ToMillimeters(), minY.ToMillimeters(), minZ.ToMillimeters(),
            maxX.ToMillimeters(), maxY.ToMillimeters(), maxZ.ToMillimeters());
    }
}
