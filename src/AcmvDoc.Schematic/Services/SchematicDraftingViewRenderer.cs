using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.Models;
using AcmvDoc.Core.Schematic;
using RevitColor = Autodesk.Revit.DB.Color;

namespace AcmvDoc.Schematic.Services;

public sealed record SchematicRenderReport(
    ElementId ViewId,
    string ViewName,
    bool ViewCreated,
    int DeletedManagedElements,
    int CreatedDetailLines,
    int CreatedDetailArcs,
    int CreatedFilledRegions,
    int CreatedTextNotes,
    IReadOnlySet<string> RenderedNodeIds,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Renders a computed MepSchematicLayout into a Revit ViewDrafting using native DetailLine,
/// DetailArc, FilledRegion, and TextNote elements (no external family files required),
/// applying config-first / Revit-SystemType-fallback colors and lineweights and tagging every
/// created element with Extensible Storage so re-runs only replace add-in-managed geometry.
/// </summary>
public static class SchematicDraftingViewRenderer
{
    public static SchematicRenderReport? Render(
        Document document,
        string draftingViewName,
        MepSchematicLayout layout,
        string schematicType)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(draftingViewName);
        ArgumentNullException.ThrowIfNull(layout);

        var warnings = new List<string>();
        var viewCreated = false;
        var deletedCount = 0;
        var createdLines = 0;
        var createdArcs = 0;
        var createdRegions = 0;
        var createdTexts = 0;
        var renderedNodeIds = new HashSet<string>(StringComparer.Ordinal);
        var placedNodeIdSet = layout.PlacedNodes.Select(p => p.Node.NodeId).ToHashSet(StringComparer.Ordinal);

        void TrackNodeRendered(string sourceRef)
        {
            if (placedNodeIdSet.Contains(sourceRef))
                renderedNodeIds.Add(sourceRef);
        }

        using var tx = new Transaction(document, "ACMV: Generate Schematic");
        tx.Start();
        tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetFailuresPreprocessor(new WarningCollector(warnings)));

        var schema = SchematicStorageHelper.GetOrCreateSchema();
        var view = FindOrCreateDraftingView(document, draftingViewName.Trim(), out viewCreated, warnings);
        if (view is null)
        {
            tx.RollBack();
            return new SchematicRenderReport(
                ElementId.InvalidElementId,
                draftingViewName,
                false,
                0,
                0,
                0,
                0,
                0,
                renderedNodeIds,
                warnings);
        }

        // Delete ONLY previously generated elements tagged with our Extensible Storage schema.
        // Any user-added detail lines, text notes, dimensions, or clouds remain untouched.
        var existingManagedIds = viewCreated ? Array.Empty<ElementId>() : SchematicStorageHelper.FindManagedElementIdsInView(document, view);
        if (!viewCreated)
        {
            if (existingManagedIds.Count == 0)
                throw new InvalidOperationException("This view has no verified generated content. Choose another view name.");

            var previous = SchematicStorageHelper.ReadKey(view, schema);
            if (SchematicModelChecker.RequiresReplacementConfirmation(previous, schematicType))
            {
                var prompt = new Autodesk.Revit.UI.TaskDialog("ACMV - Replace schematic")
                {
                    MainInstruction = $"Replace the generated content in '{view.Name}' with {schematicType}?",
                    MainContent = $"Previous schematic type: {previous ?? "unknown (older drawing)"}.",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };
                if (prompt.Show() != TaskDialogResult.Yes)
                {
                    tx.RollBack();
                    return null;
                }
            }

            var deletedIds = document.Delete(existingManagedIds);
            deletedCount = deletedIds.Count;
            ConfigureDraftingViewForVectorExport(view, warnings);
        }

        var lineStyles = EnsureLineStyles(document, layout.LineStyles, warnings);
        var filledRegionTypes = EnsureFilledRegionTypes(document, layout.LineStyles, warnings);
        var textNoteTypes = new Dictionary<string, ElementId>(StringComparer.Ordinal);
        var baseTextNoteType = FindBaseTextNoteType(document);

        SchematicStorageHelper.StampElement(view, schema, schematicType, view.UniqueId);
        var schematicKey = view.UniqueId;

        // 1. Detail Lines
        foreach (var seg in layout.Lines)
        {
            var p0 = ToRevitXyz(seg.Start);
            var p1 = ToRevitXyz(seg.End);
            if (p0.DistanceTo(p1) < document.Application.ShortCurveTolerance * 1.5)
                continue;

            try
            {
                var geomLine = Line.CreateBound(p0, p1);
                var detailCurve = document.Create.NewDetailCurve(view, geomLine);
                if (lineStyles.TryGetValue(seg.StyleKey, out var gs) && gs is not null)
                    detailCurve.LineStyle = gs;

                SchematicStorageHelper.StampElement(detailCurve, schema, schematicKey, seg.SourceRef);
                TrackNodeRendered(seg.SourceRef);
                createdLines++;
            }
            catch (Exception ex)
            {
                warnings.Add($"DetailLine '{seg.SourceRef}' skipped: {ex.Message}");
            }
        }

        // 2. Detail Arcs (Pump / Fan circles)
        foreach (var arcPrim in layout.Arcs)
        {
            var radiusFt = arcPrim.RadiusMm.FromMillimeters();
            if (radiusFt <= document.Application.ShortCurveTolerance)
                continue;

            try
            {
                var center = ToRevitXyz(arcPrim.Center);
                var geomArc = Arc.Create(center, radiusFt, arcPrim.StartAngleRad, arcPrim.EndAngleRad, XYZ.BasisX, XYZ.BasisY);
                var detailCurve = document.Create.NewDetailCurve(view, geomArc);
                if (lineStyles.TryGetValue(arcPrim.StyleKey, out var gs) && gs is not null)
                    detailCurve.LineStyle = gs;

                SchematicStorageHelper.StampElement(detailCurve, schema, schematicKey, arcPrim.SourceRef);
                TrackNodeRendered(arcPrim.SourceRef);
                createdArcs++;
            }
            catch (Exception ex)
            {
                warnings.Add($"DetailArc '{arcPrim.SourceRef}' skipped: {ex.Message}");
            }
        }

        // 3. Filled Regions (Equipment accent bars, Junction dots)
        foreach (var regionPrim in layout.FilledRegions)
        {
            if (regionPrim.BoundaryLoop.Count < 3)
                continue;

            if (!filledRegionTypes.TryGetValue(regionPrim.StyleKey, out var regionTypeId)
                && !filledRegionTypes.TryGetValue(SchematicClassifier.StyleKeyEquipment, out regionTypeId))
            {
                continue;
            }

            try
            {
                var loop = new CurveLoop();
                var pts = regionPrim.BoundaryLoop;
                var valid = true;
                for (var i = 0; i < pts.Count; i++)
                {
                    var a = ToRevitXyz(pts[i]);
                    var b = ToRevitXyz(pts[(i + 1) % pts.Count]);
                    if (a.DistanceTo(b) < document.Application.ShortCurveTolerance * 1.5)
                    {
                        valid = false;
                        break;
                    }
                    loop.Append(Line.CreateBound(a, b));
                }

                if (!valid)
                    continue;

                var filledRegion = FilledRegion.Create(document, regionTypeId, view.Id, [loop]);
                SchematicStorageHelper.StampElement(filledRegion, schema, schematicKey, regionPrim.SourceRef);
                TrackNodeRendered(regionPrim.SourceRef);
                createdRegions++;
            }
            catch (Exception ex)
            {
                warnings.Add($"FilledRegion '{regionPrim.SourceRef}' skipped: {ex.Message}");
            }
        }

        // 4. Text Notes (Equipment tags, grouped terminal counts, project-unit pipe/duct callouts, TBC markers, level labels, title & legend)
        if (baseTextNoteType is not null)
        {
            foreach (var txt in layout.Texts)
            {
                if (string.IsNullOrWhiteSpace(txt.Text))
                    continue;

                try
                {
                    var typeId = GetOrCreateTextNoteTypeId(document, baseTextNoteType, textNoteTypes, txt.HeightMm, txt.IsBold);
                    var options = new TextNoteOptions(typeId)
                    {
                        HorizontalAlignment = HorizontalTextAlignment.Left
                    };

                    var note = TextNote.Create(document, view.Id, ToRevitXyz(txt.Position), txt.Text, options);
                    SchematicStorageHelper.StampElement(note, schema, schematicKey, txt.SourceRef);
                    createdTexts++;
                }
                catch (Exception ex)
                {
                    warnings.Add($"TextNote '{txt.SourceRef}' skipped: {ex.Message}");
                }
            }
        }
        else
        {
            warnings.Add("No TextNoteType found in document; text annotations were skipped.");
        }

        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit did not save the schematic.");

        return new SchematicRenderReport(
            ViewId: view.Id,
            ViewName: view.Name,
            ViewCreated: viewCreated,
            DeletedManagedElements: deletedCount,
            CreatedDetailLines: createdLines,
            CreatedDetailArcs: createdArcs,
            CreatedFilledRegions: createdRegions,
            CreatedTextNotes: createdTexts,
            RenderedNodeIds: renderedNodeIds,
            Warnings: warnings);
    }

    /// <summary>Moves Revit's own warnings (such as overlapping lines) into the summary instead of a pop-up.</summary>
    private sealed class WarningCollector(List<string> warnings) : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
        {
            var found = failuresAccessor.GetFailureMessages()
                .Where(f => f.GetSeverity() == FailureSeverity.Warning)
                .ToList();
            foreach (var text in found.Select(f => f.GetDescriptionText()).Distinct())
                warnings.Add($"Revit: {text}");
            foreach (var failure in found)
                failuresAccessor.DeleteWarning(failure);
            return FailureProcessingResult.Continue;
        }
    }

    private static ViewDrafting? FindOrCreateDraftingView(
        Document document,
        string viewName,
        out bool created,
        List<string> warnings)
    {
        created = false;

        var existing = document.CollectElements()
            .OfClass<ViewDrafting>()
            .WhereParameter(BuiltInParameter.VIEW_NAME).Equals(viewName)
            .FirstOrDefault() as ViewDrafting;

        if (existing is not null && !existing.IsTemplate)
        {
            return existing;
        }

        var vft = document.CollectElements()
            .OfClass<ViewFamilyType>()
            .ToElements()
            .OfType<ViewFamilyType>()
            .FirstOrDefault(t => t.ViewFamily == ViewFamily.Drafting);

        if (vft is null)
        {
            warnings.Add("No Drafting ViewFamilyType found in document.");
            return null;
        }

        var view = ViewDrafting.Create(document, vft.Id);
        view.Name = viewName;
        ConfigureDraftingViewForVectorExport(view, warnings);
        created = true;
        return view;
    }

    private static void ConfigureDraftingViewForVectorExport(ViewDrafting view, List<string> warnings)
    {
        try
        {
            view.Scale = 1;
            view.DisplayStyle = DisplayStyle.HLR;
            view.DetailLevel = ViewDetailLevel.Fine;
        }
        catch (Exception ex)
        {
            warnings.Add($"Drafting View display settings partially skipped: {ex.Message}");
        }
    }

    private static Dictionary<string, GraphicsStyle?> EnsureLineStyles(
        Document document,
        IReadOnlyDictionary<string, SchematicResolvedLineStyle> styles,
        List<string> warnings)
    {
        var result = new Dictionary<string, GraphicsStyle?>(StringComparer.OrdinalIgnoreCase);
        var linesCategory = document.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        if (linesCategory is null)
        {
            warnings.Add("BuiltInCategory.OST_Lines not found; using default detail line styles.");
            return result;
        }

        var bySubCat = new Dictionary<string, GraphicsStyle?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, style) in styles)
        {
            if (!bySubCat.TryGetValue(style.LineSubCategoryName, out var gs))
            {
                gs = EnsureLineStyle(document, linesCategory, style.LineSubCategoryName, style.Rgb, style.LineWeight, warnings);
                bySubCat[style.LineSubCategoryName] = gs;
            }
            result[key] = gs;
        }

        return result;
    }

    private static GraphicsStyle? EnsureLineStyle(
        Document document,
        Category linesCategory,
        string subCategoryName,
        RgbColor rgb,
        int lineWeight,
        List<string> warnings)
    {
        try
        {
            Category subCat;
            if (linesCategory.SubCategories.Contains(subCategoryName))
            {
                subCat = linesCategory.SubCategories.get_Item(subCategoryName);
            }
            else
            {
                subCat = document.Settings.Categories.NewSubcategory(linesCategory, subCategoryName);
            }

            subCat.LineColor = new RevitColor(rgb.R, rgb.G, rgb.B);
            subCat.SetLineWeight(Math.Clamp(lineWeight, 1, 16), GraphicsStyleType.Projection);

            return subCat.GetGraphicsStyle(GraphicsStyleType.Projection);
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not configure line style '{subCategoryName}': {ex.Message}");
            return null;
        }
    }

    private static Dictionary<string, ElementId> EnsureFilledRegionTypes(
        Document document,
        IReadOnlyDictionary<string, SchematicResolvedLineStyle> styles,
        List<string> warnings)
    {
        var result = new Dictionary<string, ElementId>(StringComparer.OrdinalIgnoreCase);

        var existingTypes = document.CollectElements()
            .OfClass<FilledRegionType>()
            .ToElements()
            .OfType<FilledRegionType>()
            .ToList();

        var baseType = existingTypes.FirstOrDefault();
        if (baseType is null)
        {
            warnings.Add("No FilledRegionType found in document; solid filled symbols skipped.");
            return result;
        }

        var solidPattern = document.CollectElements()
            .OfClass<FillPatternElement>()
            .ToElements()
            .OfType<FillPatternElement>()
            .FirstOrDefault(p => p.GetFillPattern().IsSolidFill);

        foreach (var (key, style) in styles)
        {
            if (string.Equals(key, SchematicClassifier.StyleKeyGrid, StringComparison.OrdinalIgnoreCase))
                continue;

            var typeName = $"ACMV_Fill_{style.LineSubCategoryName}";
            result[key] = EnsureSolidFilledRegionType(existingTypes, baseType, solidPattern, typeName, style.Rgb, warnings);
        }

        return result;
    }

    private static ElementId EnsureSolidFilledRegionType(
        List<FilledRegionType> existingTypes,
        FilledRegionType baseType,
        FillPatternElement? solidPattern,
        string typeName,
        RgbColor rgb,
        List<string> warnings)
    {
        try
        {
            var regionType = existingTypes.FirstOrDefault(t => string.Equals(t.Name, typeName, StringComparison.OrdinalIgnoreCase));
            if (regionType is null)
            {
                regionType = baseType.Duplicate(typeName) as FilledRegionType;
                if (regionType is not null)
                    existingTypes.Add(regionType);
            }

            if (regionType is null)
                return baseType.Id;

            if (solidPattern is not null)
                regionType.ForegroundPatternId = solidPattern.Id;

            regionType.ForegroundPatternColor = new RevitColor(rgb.R, rgb.G, rgb.B);
            regionType.IsMasking = true;
            return regionType.Id;
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not configure FilledRegionType '{typeName}': {ex.Message}");
            return baseType.Id;
        }
    }

    private static TextNoteType? FindBaseTextNoteType(Document document) =>
        document.CollectElements()
            .OfClass<TextNoteType>()
            .FirstOrDefault() as TextNoteType;

    private static ElementId GetOrCreateTextNoteTypeId(
        Document document,
        TextNoteType baseType,
        Dictionary<string, ElementId> cache,
        double heightMm,
        bool isBold)
    {
        var key = $"ACMV_Schematic_{heightMm:0.0}mm{(isBold ? "_Bold" : string.Empty)}";
        if (cache.TryGetValue(key, out var cachedId))
            return cachedId;

        var existing = document.CollectElements()
            .OfClass<TextNoteType>()
            .WhereParameter(BuiltInParameter.ALL_MODEL_TYPE_NAME).Equals(key)
            .FirstOrDefault() as TextNoteType;

        TextNoteType? target = existing;
        if (target is null)
        {
            try
            {
                target = baseType.Duplicate(key) as TextNoteType;
            }
            catch (Exception)
            {
                target = baseType;
            }
        }

        if (target is not null && target.Id != baseType.Id)
        {
            var sizeParam = target.FindParameter(BuiltInParameter.TEXT_SIZE);
            if (sizeParam is not null && !sizeParam.IsReadOnly)
                sizeParam.Set(heightMm.FromMillimeters());

            var boldParam = target.FindParameter(BuiltInParameter.TEXT_STYLE_BOLD);
            if (boldParam is not null && !boldParam.IsReadOnly)
                boldParam.Set(isBold ? 1 : 0);

            var bgParam = target.FindParameter(BuiltInParameter.TEXT_BACKGROUND);
            if (bgParam is not null && !bgParam.IsReadOnly)
                bgParam.Set(1); // Transparent
        }

        var id = target?.Id ?? baseType.Id;
        cache[key] = id;
        return id;
    }

    private static XYZ ToRevitXyz(SchematicPointMm pt) =>
        new(pt.XMm.FromMillimeters(), pt.YMm.FromMillimeters(), 0.0);
}
