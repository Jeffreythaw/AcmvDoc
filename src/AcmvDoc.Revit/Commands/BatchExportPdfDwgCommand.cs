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
            message = "Open a Revit project before exporting PDF + DWG pack. No files were created.";
            return Result.Cancelled;
        }

        var doc = uiDoc.Document;
        if (doc.IsFamilyDocument)
        {
            message = "PDF + DWG Export works on Revit project (.rvt) files with sheets, not family files. No files were created.";
            return Result.Cancelled;
        }

        var loadResult = ConfigPathResolver.LoadActiveConfig(out var configPath);
        if (!loadResult.IsValid || loadResult.Config is null)
        {
            CommandLog.Write($"{Title}: invalid config at '{configPath}' ({loadResult.Errors.Count} error(s))");
            TaskDialog.Show(
                "ACMV - Invalid Config",
                $"No files were exported. Fix the configuration errors in {configPath}:\n\n- {string.Join("\n- ", loadResult.Errors)}");
            return Result.Failed;
        }

        var config = loadResult.Config;
        var sheets = SheetTargetResolver.ResolveTargetSheets(uiDoc, out var all);
        CommandLog.Write($"{Title}: resolved printableSheets={sheets.Count}, allSheets={all}");

        if (sheets.Count == 0)
        {
            message = "No printable sheets were found in the selection or project. Create a sheet (not a placeholder sheet) and try again. No files were created.";
            return Result.Cancelled;
        }

        if (all && !SheetTargetResolver.ConfirmAll($"Export PDF and DWG for all {sheets.Count} sheets?"))
            return Result.Cancelled;

        var exportFolder = ExportFolder.Resolve(doc.PathName, config.Output.OutputRootSubfolder);
        var runDir = ExportFolder.RunPath(exportFolder.FolderPath, DateTimeOffset.Now);
        var pdfDir = Path.Combine(runDir, config.Output.PdfSubfolder);
        var dwgDir = Path.Combine(runDir, config.Output.DwgSubfolder);

        Directory.CreateDirectory(pdfDir);
        Directory.CreateDirectory(dwgDir);

        CommandLog.Write($"{Title}: starting export of {sheets.Count} sheet(s), individualPdf={config.PdfExport.ExportIndividualSheets}, combinedPdf={config.PdfExport.ExportCombinedPack}");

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
        var combinedOk = combinedResult is { Succeeded: true };
        var anyDrawingExported = pdfOk > 0 || dwgOk > 0 || combinedOk;

        CommandLog.Write($"{Title}: finished sheets={sheets.Count}, pdfOk={pdfOk}/{pdfResults.Count}, combinedOk={combinedOk}, dwgOk={dwgOk}/{sheets.Count}");

        var summary = new StringBuilder();
        summary.AppendLine("Only files were created; no model geometry was changed.");
        summary.AppendLine($"Where to look (Export Folder): {runDir}");
        if (exportFolder.Note.Length > 0)
            summary.AppendLine(exportFolder.Note);
        summary.AppendLine($"Sheets processed: {sheets.Count}");
        if (config.PdfExport.ExportIndividualSheets)
            summary.AppendLine($"Individual PDFs: {pdfOk}/{sheets.Count} ({(config.PdfExport.AlwaysUseRaster ? "raster" : "vector where possible")}, image quality: {config.PdfExport.RasterQuality})");
        else
            summary.AppendLine("Individual PDFs: disabled in acmv-doc-config.json");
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

        var failed = pdfOk != pdfResults.Count || dwgOk != sheets.Count || combinedResult is { Succeeded: false };
        var mainInstruction = !anyDrawingExported
            ? "No PDF or DWG files were exported."
            : failed
                ? "Some files failed to export."
                : "Batch export complete.";

        using var dialog = new TaskDialog("ACMV - Batch Export")
        {
            MainInstruction = mainInstruction,
            MainContent = summary.ToString(),
            CommonButtons = TaskDialogCommonButtons.Close
        };
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Open export folder");
        if (dialog.Show() == TaskDialogResult.CommandLink1)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(runDir) { UseShellExecute = true });

        return Result.Succeeded;
    }
}
