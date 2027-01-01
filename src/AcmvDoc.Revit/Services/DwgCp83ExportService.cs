using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Models;
using AcmvDoc.Core.Standards;

namespace AcmvDoc.Revit.Services;

public sealed record SheetDwgResult(
    ElementId SheetId,
    string FileName,
    string FullPath,
    bool Succeeded,
    string? Error);

/// <summary>
/// Configures ExportDWGSettings and ExportLayerTable with Singapore CP 83 ACMV/MEP layer names
/// and AutoCAD Index Colors (ACI 1-255) for CTB parity, then exports 2D DWG sheets.
/// </summary>
public sealed class DwgCp83ExportService
{
    public IReadOnlyDictionary<ElementId, SheetDwgResult> ExportSheets(
        Document document,
        IReadOnlyList<ViewSheet> sheets,
        string dwgFolder,
        AcmvDocConfig config)
    {
        Directory.CreateDirectory(dwgFolder);
        var results = new Dictionary<ElementId, SheetDwgResult>();
        DWGExportOptions dwgOptions;
        try
        {
            dwgOptions = EnsureAndBuildDwgExportOptions(document, config);
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException ex)
        {
            // The PDFs are already on disk: report the DWGs as failed instead of stopping before the register is written.
            return sheets.ToDictionary(
                s => s.Id,
                s => new SheetDwgResult(s.Id, s.SheetNumber, string.Empty, false, $"The DWG export setup could not be made: {ex.Message}"));
        }

        foreach (var sheet in sheets)
        {
            var revision = SheetTargetResolver.ReadSheetRevision(sheet);
            var baseName = FileNameSanitizer.FormatSheetFileName(
                config.Output.FileNamePattern,
                sheet.SheetNumber,
                sheet.Name,
                revision);

            var expectedPath = Path.Combine(dwgFolder, $"{baseName}.dwg");

            try
            {
                ExportOutput.Write(expectedPath, folder => document.Export(folder, baseName, new List<ElementId> { sheet.Id }, dwgOptions));
                results[sheet.Id] = new SheetDwgResult(
                    sheet.Id,
                    $"{baseName}.dwg",
                    expectedPath,
                    true,
                    null);
            }
            catch (Exception ex)
            {
                results[sheet.Id] = new SheetDwgResult(
                    sheet.Id,
                    $"{baseName}.dwg",
                    expectedPath,
                    false,
                    ex.Message);
            }
        }

        return results;
    }

    public static DWGExportOptions EnsureAndBuildDwgExportOptions(Document document, AcmvDocConfig config)
    {
        var setupName = config.DwgExport.ExportSetupName;

        using var tx = new Transaction(document, "ACMV: Configure CP 83 DWG Export Setup");
        tx.Start();

        var settings = document.CollectElements()
            .OfClass<ExportDWGSettings>()
            .ToElements()
            .OfType<ExportDWGSettings>()
            .FirstOrDefault(s => string.Equals(s.Name, setupName, StringComparison.OrdinalIgnoreCase));

        settings ??= ExportDWGSettings.Create(document, setupName);

        var options = settings.GetDWGExportOptions();
        ApplyCoreDwgSettings(options, config);
        ApplyCp83LayerTable(options, config);

        settings.SetDWGExportOptions(options);
        tx.Commit();

        return options;
    }

    private static void ApplyCoreDwgSettings(DWGExportOptions options, AcmvDocConfig config)
    {
        var dwg = config.DwgExport;

        options.Colors = dwg.ColorMode.ToUpperInvariant() switch
        {
            "TRUECOLOR" => ExportColorMode.TrueColor,
            "TRUECOLORPERVIEW" => ExportColorMode.TrueColorPerView,
            "INDEXCOLORS" or _ => ExportColorMode.IndexColors
        };

        options.PropOverrides = dwg.PropOverrides.ToUpperInvariant() switch
        {
            "BYENTITY" => PropOverrideMode.ByEntity,
            "NEWLAYER" => PropOverrideMode.NewLayer,
            "BYLAYER" or _ => PropOverrideMode.ByLayer
        };

        options.FileVersion = dwg.FileVersion.ToUpperInvariant() switch
        {
            "R2007" => ACADVersion.R2007,
            "R2010" => ACADVersion.R2010,
            "R2013" => ACADVersion.R2013,
            "R2018" or _ => ACADVersion.R2018
        };

        options.MergedViews = dwg.MergedViews;
        options.TargetUnit = dwg.TargetUnit.ToUpperInvariant() switch
        {
            "METER" => ExportUnit.Meter,
            "CENTIMETER" => ExportUnit.Centimeter,
            "FOOT" => ExportUnit.Foot,
            "INCH" => ExportUnit.Inch,
            "MILLIMETER" or _ => ExportUnit.Millimeter
        };
        options.ExportOfSolids = SolidGeometry.Polymesh;
    }

    private static void ApplyCp83LayerTable(DWGExportOptions options, AcmvDocConfig config)
    {
        var layerTable = options.GetExportLayerTable();
        var rules = Cp83LayerMapper.BuildDwgExportLayerRules(config);

        foreach (var rule in rules)
        {
            var key = new ExportLayerKey(rule.RevitCategoryName, rule.RevitSubCategoryName, SpecialType.Default);
            var info = layerTable.ContainsKey(key) ? layerTable[key] : new ExportLayerInfo();

            info.LayerName = rule.ResolvedLayerName;
            info.CutLayerName = rule.ResolvedLayerName;
            info.ColorNumber = rule.ProjectionAciColor;
            info.CutColorNumber = rule.CutAciColor;
            info.ClearLayerModifiers();
            info.ClearCutLayerModifiers();

            foreach (var (kind, separator) in rule.LayerModifiers)
            {
                var type = kind == DwgLayerModifierKind.Category ? ModifierType.Category : ModifierType.SystemClassification;
                info.AddLayerModifier(new LayerModifier(type, separator));
                info.AddCutLayerModifier(new LayerModifier(type, separator));
            }

            if (layerTable.ContainsKey(key))
            {
                layerTable[key] = info;
            }
            else
            {
                layerTable.Add(key, info);
            }
        }

        options.SetExportLayerTable(layerTable);
    }
}
