using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.ClashCheck;
using RevitView = Autodesk.Revit.DB.View;

namespace AcmvDoc.ClashCheck.Services;

public static partial class ClashModelExtractor
{
    private static ClashElementSnapshot BuildSnapshot(
        Document doc,
        Element elem,
        string modelKey,
        string modelDisplayName,
        Transform transform,
        Dictionary<string, IReadOnlyList<Solid>>? solidsMap)
    {
        var bic = elem.Category is not null
            ? (BuiltInCategory)elem.Category.Id.Value
            : BuiltInCategory.INVALID;

        var categoryKey = bic == BuiltInCategory.INVALID ? "Unknown" : bic.ToString();
        var categoryDisplay = elem.Category?.Name ?? categoryKey;
        var elemKey = ClashKeyGenerator.BuildElementKey(modelKey, elem.UniqueId);

        var isGenericModel = bic == BuiltInCategory.OST_GenericModel;
        var isDuctCat = bic is BuiltInCategory.OST_DuctCurves or BuiltInCategory.OST_DuctFitting or BuiltInCategory.OST_DuctAccessory or BuiltInCategory.OST_FlexDuctCurves;
        var isPipeCat = bic is BuiltInCategory.OST_PipeCurves or BuiltInCategory.OST_PipeFitting or BuiltInCategory.OST_PipeAccessory or BuiltInCategory.OST_FlexPipeCurves;
        var expectsInsulation = bic is BuiltInCategory.OST_DuctCurves or BuiltInCategory.OST_DuctFitting or BuiltInCategory.OST_PipeCurves or BuiltInCategory.OST_PipeFitting;

        // Check if this element is itself an insulation element
        bool isInsulationElem = elem is InsulationLiningBase;
        long? insHostId = null;
        string? insHostUid = null;
        if (elem is InsulationLiningBase insBase && insBase.HostElementId != ElementId.InvalidElementId)
        {
            insHostId = insBase.HostElementId.Value;
            insHostUid = insBase.HostElementId.ToElementOrDefault<Element>(doc)?.UniqueId;
        }

        // Extract solids of the element + any modeled insulation solids attached to it (so outer face includes modeled insulation)
        var solids = solidsMap is null ? new List<Solid>() : ExtractElementSolids(elem, transform);
        var outerBox = ComputeElementBoundingBoxMm(elem, transform);
        // Only insulation with real solids counts as modeled; otherwise the evaluator adds the assumed thickness.
        bool hasModeledInsulation = false;
        double modeledInsulationMm = 0.0;

        if (outerBox is not null && !isInsulationElem && (isDuctCat || isPipeCat))
        {
            try
            {
                var insIds = InsulationLiningBase.GetInsulationIds(doc, elem.Id);
                if (insIds is not null && insIds.Count > 0)
                {
                    foreach (var insId in insIds)
                    {
                        var insElem = insId.ToElementOrDefault<InsulationLiningBase>(doc);
                        if (insElem is null)
                            continue;

                        if (solidsMap is null)
                        {
                            if (ComputeElementBoundingBoxMm(insElem, transform) is { } insulationBox)
                                outerBox = outerBox.Union(insulationBox);
                            else
                                outerBox = outerBox.Expand(insElem.Thickness.ToMillimeters());
                            continue;
                        }
                        if (solids.Count == 0) continue;
                        var thickParam = insElem.FindParameter(BuiltInParameter.RBS_INSULATION_THICKNESS);
                        var thickMm = thickParam is not null ? thickParam.AsDouble().ToMillimeters() : 0.0;
                        modeledInsulationMm = Math.Max(modeledInsulationMm, thickMm);

                        var insSolids = ExtractElementSolids(insElem, transform);
                        if (insSolids.Count > 0)
                        {
                            hasModeledInsulation = true;
                            solids.AddRange(insSolids);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Insulation lookup unavailable for this element type
            }
        }

        if (solids.Count > 0)
            solidsMap![elemKey] = solids;

        BoundingBoxMm? worldBox = null;
        foreach (var s in solids)
        {
            var sb = RevitSolidIntersectionEngine.ComputeWorldBoundsMm(s);
            if (sb is not null)
                worldBox = worldBox is null ? sb : worldBox.Union(sb);
        }
        worldBox ??= outerBox;

        var (connectedKeys, joiningKeys) = solidsMap is null ? default : ExtractConnectedElementKeys(elem, modelKey);
        var (sizeDisplay, nominalSizeMm) = ReadSize(elem);

        var systemName = elem.FindParameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString()
            ?? string.Empty;

        var typeElem = elem.GetTypeId().ToElementOrDefault<ElementType>(doc);
        var familyAndType = typeElem is not null
            ? $"{typeElem.FamilyName}: {typeElem.Name}"
            : elem.Name;

        return new ClashElementSnapshot(
            ElementId: elem.Id.Value,
            UniqueId: elem.UniqueId,
            ModelKey: modelKey,
            ModelDisplayName: modelDisplayName,
            CategoryKey: categoryKey,
            CategoryDisplayName: categoryDisplay,
            FamilyAndType: familyAndType,
            SystemName: systemName.Trim(),
            SystemClassification: elem.FindParameter(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM)?.AsString() ?? "",
            SystemAbbreviation: elem.FindParameter(BuiltInParameter.RBS_SYSTEM_ABBREVIATION_PARAM)?.AsString() ?? "",
            ClearedByBounds: solidsMap is null && worldBox is not null,
            LevelName: ResolveLevelName(doc, elem),
            SizeDisplay: sizeDisplay,
            NominalSizeMm: nominalSizeMm,
            BoundingBoxMm: worldBox,
            HasSolid: solids.Count > 0,
            IsCadImport: false,
            IsGenericModel: isGenericModel,
            IsInsulationElement: isInsulationElem,
            InsulationHostElementId: insHostId,
            InsulationHostUniqueId: insHostUid,
            HasModeledInsulation: hasModeledInsulation,
            ModeledInsulationThicknessMm: Math.Round(modeledInsulationMm, 1),
            ExpectsInsulation: expectsInsulation,
            IsPipeCategory: isPipeCat,
            IsDuctCategory: isDuctCat,
            ConnectedElementKeys: connectedKeys,
            JoiningElementKeys: joiningKeys);
    }

    private static List<Solid> ExtractElementSolids(Element elem, Transform linkTransform)
    {
        var list = new List<Solid>();
        var opts = new Options
        {
            DetailLevel = ViewDetailLevel.Fine,
            IncludeNonVisibleObjects = false,
            ComputeReferences = false
        };

        try
        {
            var geom = elem.get_Geometry(opts);
            if (geom is not null)
                CollectSolidsRecursive(geom, linkTransform, list);
        }
        catch (Exception)
        {
            // A partial solid set could hide a clash. ScreenSide reports this as Not Checked.
            list.Clear();
        }
        return list;
    }

    private static void CollectSolidsRecursive(GeometryElement geom, Transform transform, List<Solid> solidsOut)
    {
        foreach (var obj in geom)
        {
            if (obj is Solid solid && solid.Volume > 1e-9 && solid.Faces.Size > 0)
            {
                solidsOut.Add(transform.IsIdentity ? solid : SolidUtils.CreateTransformed(solid, transform));
            }
            else if (obj is GeometryInstance inst)
            {
                var instGeom = inst.GetInstanceGeometry();
                if (instGeom is not null)
                    CollectSolidsRecursive(instGeom, transform, solidsOut);
            }
        }
    }

    /// <summary>All connected elements, and the subset that are runs or fittings (equipment does not "join" two services).</summary>
    private static (HashSet<string> Connected, HashSet<string> Joining) ExtractConnectedElementKeys(Element elem, string modelKey)
    {
        var connected = new HashSet<string>(StringComparer.Ordinal);
        var joining = new HashSet<string>(StringComparer.Ordinal);
        var cm = elem switch
        {
            MEPCurve curve => curve.ConnectorManager,
            FamilyInstance fi => fi.MEPModel?.ConnectorManager,
            _ => null
        };

        if (cm is null)
            return (connected, joining);

        foreach (Connector conn in cm.Connectors)
        {
            if (!conn.IsPhysical() || !conn.IsConnected)
                continue;

            foreach (Connector other in conn.AllRefs)
            {
                if (other.ConnectorType == ConnectorType.Logical)
                    continue;

                var owner = other.Owner;
                if (owner is null || owner.Id == elem.Id || owner is MEPSystem)
                    continue;

                var ownerKey = ClashKeyGenerator.BuildElementIdKey(modelKey, owner.Id.Value);
                connected.Add(ownerKey);
                if (owner is MEPCurve || IsFittingOrAccessory(owner))
                    joining.Add(ownerKey);
            }
        }

        return (connected, joining);
    }

    private static bool IsFittingOrAccessory(Element element) =>
        element.Category is not null
        && (BuiltInCategory)element.Category.Id.Value is BuiltInCategory.OST_DuctFitting or BuiltInCategory.OST_DuctAccessory
            or BuiltInCategory.OST_PipeFitting or BuiltInCategory.OST_PipeAccessory;

    private static (string Display, double? NominalMm) ReadSize(Element elem)
    {
        var sizeParam = elem.FindParameter(BuiltInParameter.RBS_CALCULATED_SIZE);
        var display = sizeParam?.AsString() ?? sizeParam?.AsValueString() ?? string.Empty;

        double? nominal = null;
        var diaParam = elem.FindParameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)
            ?? elem.FindParameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
        if (diaParam is not null && diaParam.StorageType == StorageType.Double)
        {
            var mm = diaParam.AsDouble().ToMillimeters();
            if (mm > 0)
            {
                nominal = Math.Round(mm, 1);
                if (string.IsNullOrWhiteSpace(display))
                    display = string.Create(CultureInfo.InvariantCulture, $"Ø{nominal:0}");
            }
        }
        else
        {
            var wParam = elem.FindParameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
            var hParam = elem.FindParameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
            if (wParam is not null && hParam is not null
                && wParam.StorageType == StorageType.Double
                && hParam.StorageType == StorageType.Double)
            {
                var w = Math.Round(wParam.AsDouble().ToMillimeters(), 0);
                var h = Math.Round(hParam.AsDouble().ToMillimeters(), 0);
                if (w > 0 && h > 0)
                {
                    nominal = Math.Max(w, h);
                    if (string.IsNullOrWhiteSpace(display))
                        display = string.Create(CultureInfo.InvariantCulture, $"{w:0}x{h:0}");
                }
            }
        }

        return (display.Trim(), nominal);
    }
}
