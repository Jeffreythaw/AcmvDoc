using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AcmvDoc.Commands;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Standards;
using AcmvDoc.Revit.Services;

namespace AcmvDoc.Revit.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class BatchExportPdfDwgCommand : SafeCommand
{
    protected override string Title => "ACMV - PDF + DWG Export";

    protected override Result Run(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiDoc = commandData.Application.ActiveUIDocument;
        if (uiDoc is null)
        {
            message = "Open a Revit project before exporting PDF + DWG pack.";
            return Result.Cancelled;
        }

        var doc = uiDoc.Document;
        var loadResult = ConfigPathResolver.LoadActiveConfig(out var configPath);
        if (!loadResult.IsValid || loadResult.Config is null)
        {
            TaskDialog.Show(
                "ACMV - Invalid Config",
                $"Configuration errors in {configPath}:\n\n- {string.Join("\n- ", loadResult.Errors)}");
            return Result.Failed;
        }

        var config = loadResult.Config;
        var sheets = SheetTargetResolver.ResolveTargetSheets(uiDoc, out var all);
        if (sheets.Count == 0)
        {
            TaskDialog.Show("ACMV - No Sheets Found", "No printable sheets were found in the selection or project.");
            return Result.Cancelled;
        }

        if (all && !SheetTargetResolver.ConfirmAll($"Export PDF and DWG for all {sheets.Count} sheets?"))
            return Result.Cancelled;

        var exportFolder = ExportFolder.Resolve(doc.PathName, config.Output.OutputRootSubfolder);
        var stampFolder = DateTimeOffset.Now.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd_HHmmss");
        var runDir = Path.Combine(exportFolder.FolderPath, $"{stampFolder}_{Guid.NewGuid():N}");
        var pdfDir = Path.Combine(runDir, config.Output.PdfSubfolder);
        var dwgDir = Path.Combine(runDir, config.Output.DwgSubfolder);

        Directory.CreateDirectory(pdfDir);
        Directory.CreateDirectory(dwgDir);

        var pdfService = new VectorPdfExportService();
        var dwgService = new DwgCp83ExportService();

        var pdfResults = config.PdfExport.ExportIndividualSheets
            ? pdfService.ExportIndividualSheets(doc, sheets, pdfDir, config)
            : new Dictionary<ElementId, SheetPdfResult>();

        (bool Succeeded, string CombinedPath, double? SizeKb, string? Error)? combinedResult = null;
        if (config.PdfExport.ExportCombinedPack)
        {
            combinedResult = pdfService.ExportCombinedPack(doc, sheets, pdfDir, config);
        }

        var dwgResults = dwgService.ExportSheets(doc, sheets, dwgDir, config);

        var exportTimestamp = DateTimeOffset.Now;
        var registerRows = new List<DrawingRegisterRow>(sheets.Count);

        foreach (var sheet in sheets)
        {
            var revision = SheetTargetResolver.ReadSheetRevision(sheet);
            pdfResults.TryGetValue(sheet.Id, out var pdfRes);
            dwgResults.TryGetValue(sheet.Id, out var dwgRes);

            registerRows.Add(new DrawingRegisterRow(
                SheetNumber: sheet.SheetNumber,
                SheetName: sheet.Name,
                Revision: revision,
                PdfFile: pdfRes is { Succeeded: true } ? pdfRes.FileName : string.Empty,
                PdfSizeKb: pdfRes is { Succeeded: true } ? pdfRes.SizeKb : null,
                DwgFile: dwgRes is { Succeeded: true } ? dwgRes.FileName : string.Empty,
                ExportTimestamp: exportTimestamp));
        }

        var registerPath = Path.Combine(runDir, config.Output.DrawingRegisterFileName);
        DrawingRegisterWriter.WriteDrawingRegister(registerPath, registerRows);

        var ctbGuidePath = Path.Combine(runDir, config.Output.CtbMappingFileName);
        DrawingRegisterWriter.WriteCtbMappingGuide(ctbGuidePath, AciColorTable.BuildCtbMappingEntries(config));

        var pdfOk = pdfResults.Values.Count(r => r.Succeeded);
        var dwgOk = dwgResults.Values.Count(r => r.Succeeded);

        var summary = new StringBuilder();
        summary.AppendLine($"Export Folder: {runDir}");
        if (exportFolder.Note.Length > 0)
            summary.AppendLine(exportFolder.Note);
        summary.AppendLine($"Sheets processed: {sheets.Count}");
        if (config.PdfExport.ExportIndividualSheets)
            summary.AppendLine($"Individual PDFs: {pdfOk}/{sheets.Count} ({(config.PdfExport.AlwaysUseRaster ? "raster" : "vector where possible")}, image quality: {config.PdfExport.RasterQuality})");
        if (combinedResult.HasValue)
        {
            var c = combinedResult.Value;
            summary.AppendLine(c.Succeeded
                ? $"Combined PDF: {Path.GetFileName(c.CombinedPath)} ({c.SizeKb:F1} KB)"
                : $"Combined PDF FAILED: {c.Error}");
        }

        summary.AppendLine($"AutoCAD 2D DWGs ({config.DwgExport.FileVersion}, {config.DwgExport.ColorMode}, CP 83): {dwgOk}/{sheets.Count}");
        summary.AppendLine($"Drawing Register: {registerPath}");
        summary.AppendLine($"CTB Mapping Guide: {ctbGuidePath}");

        var sheetNumbers = sheets.ToDictionary(s => s.Id, s => s.SheetNumber);
        foreach (var failure in pdfResults.Values.Where(r => !r.Succeeded))
            summary.AppendLine($"Sheet {sheetNumbers[failure.SheetId]} - {failure.FileName}: {failure.Error}");
        foreach (var failure in dwgResults.Values.Where(r => !r.Succeeded))
            summary.AppendLine($"Sheet {sheetNumbers[failure.SheetId]} - {failure.FileName}: {failure.Error}");

        File.WriteAllText(Path.Combine(runDir, "Export_Result.txt"), summary.ToString(), Encoding.UTF8);

        if (pdfOk != pdfResults.Count || dwgOk != sheets.Count || combinedResult is { Succeeded: false })
        {
            message = summary.ToString();
            return Result.Failed;
        }

        TaskDialog.Show("ACMV - Batch Export Complete", summary.ToString());
        return Result.Succeeded;
    }
}
