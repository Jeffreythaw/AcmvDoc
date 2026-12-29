using Autodesk.Revit.DB;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Revit.Services;

public sealed record SheetPdfResult(
    ElementId SheetId,
    string FileName,
    string FullPath,
    double? SizeKb,
    bool Succeeded,
    string? Error);

/// <summary>
/// Exports compact, sharp Vector PDFs using PDFExportOptions configured from acmv-doc-config.json.
/// </summary>
public sealed class VectorPdfExportService
{
    public IReadOnlyDictionary<ElementId, SheetPdfResult> ExportIndividualSheets(
        Document document,
        IReadOnlyList<ViewSheet> sheets,
        string pdfFolder,
        AcmvDocConfig config)
    {
        Directory.CreateDirectory(pdfFolder);
        var results = new Dictionary<ElementId, SheetPdfResult>();

        foreach (var sheet in sheets)
        {
            var revision = SheetTargetResolver.ReadSheetRevision(sheet);
            var baseName = FileNameSanitizer.FormatSheetFileName(
                config.Output.FileNamePattern,
                sheet.SheetNumber,
                sheet.Name,
                revision);

            var options = BuildPdfOptions(config.PdfExport, combine: true, fileNameWithoutExt: baseName);
            var expectedPath = Path.Combine(pdfFolder, $"{baseName}.pdf");

            try
            {
                ExportOutput.Write(expectedPath, folder => document.Export(folder, new List<ElementId> { sheet.Id }, options));
                var sizeKb = new FileInfo(expectedPath).Length / 1024.0;

                results[sheet.Id] = new SheetPdfResult(
                    sheet.Id,
                    $"{baseName}.pdf",
                    expectedPath,
                    sizeKb,
                    true,
                    null);
            }
            catch (Exception ex)
            {
                results[sheet.Id] = new SheetPdfResult(
                    sheet.Id,
                    $"{baseName}.pdf",
                    expectedPath,
                    null,
                    false,
                    ex.Message);
            }
        }

        return results;
    }

    public (bool Succeeded, string CombinedPath, double? SizeKb, string? Error) ExportCombinedPack(
        Document document,
        IReadOnlyList<ViewSheet> sheets,
        string pdfFolder,
        AcmvDocConfig config)
    {
        Directory.CreateDirectory(pdfFolder);

        var combinedBase = FileNameSanitizer.Sanitize(config.PdfExport.CombinedFileName, "ACMV_Combined_Pack");
        var options = BuildPdfOptions(config.PdfExport, combine: true, fileNameWithoutExt: combinedBase);
        var expectedPath = Path.Combine(pdfFolder, $"{combinedBase}.pdf");

        try
        {
            var sheetIds = sheets.Select(s => s.Id).ToList();
            ExportOutput.Write(expectedPath, folder => document.Export(folder, sheetIds, options));
            var sizeKb = new FileInfo(expectedPath).Length / 1024.0;

            return (true, expectedPath, sizeKb, null);
        }
        catch (Exception ex)
        {
            return (false, expectedPath, null, ex.Message);
        }
    }

    public static PDFExportOptions BuildPdfOptions(
        PdfExportConfig pdfConfig,
        bool combine,
        string fileNameWithoutExt)
    {
        var options = new PDFExportOptions
        {
            AlwaysUseRaster = pdfConfig.AlwaysUseRaster,
            ColorDepth = ParseColorDepth(pdfConfig.ColorDepth),
            RasterQuality = ParseRasterQuality(pdfConfig.RasterQuality),
            HideReferencePlane = pdfConfig.HideReferencePlane,
            HideCropBoundaries = pdfConfig.HideCropBoundaries,
            HideScopeBoxes = pdfConfig.HideScopeBoxes,
            HideUnreferencedViewTags = pdfConfig.HideUnreferencedViewTags,
            MaskCoincidentLines = pdfConfig.MaskCoincidentLines,
            Combine = combine,
            FileName = fileNameWithoutExt,
            StopOnError = false,
            ZoomType = ZoomType.Zoom,
            ZoomPercentage = 100,
            PaperFormat = ExportPaperFormat.Default
        };

        return options;
    }

    private static ColorDepthType ParseColorDepth(string? depth) => depth?.ToUpperInvariant() switch
    {
        "GRAYSCALE" => ColorDepthType.GrayScale,
        "BLACKLINE" => ColorDepthType.BlackLine,
        "COLOR" or _ => ColorDepthType.Color
    };

    private static RasterQualityType ParseRasterQuality(string? quality) => quality?.ToUpperInvariant() switch
    {
        "LOW" => RasterQualityType.Low,
        "HIGH" => RasterQualityType.High,
        "PRESENTATION" => RasterQualityType.Presentation,
        "MEDIUM" or _ => RasterQualityType.Medium
    };
}
