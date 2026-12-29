using System.Globalization;
using System.Text;
using AcmvDoc.Core.Standards;

namespace AcmvDoc.Core.Export;

public sealed record DrawingRegisterRow(
    string SheetNumber,
    string SheetName,
    string Revision,
    string PdfFile,
    double? PdfSizeKb,
    string DwgFile,
    DateTimeOffset ExportTimestamp);

/// <summary>
/// Writes RFC 4180 CSV outputs for Drawing_Register.csv and CTB_Mapping_Guide.csv.
/// Timestamps are formatted in Singapore Time (SGT, UTC+8).
/// </summary>
public static class DrawingRegisterWriter
{
    private static readonly TimeSpan SingaporeOffset = TimeSpan.FromHours(8);

    public static string BuildDrawingRegisterCsv(IEnumerable<DrawingRegisterRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var sb = new StringBuilder();
        sb.AppendLine("Sheet Number,Sheet Name,Revision,PDF File,PDF Size (KB),DWG File,Export Timestamp (SGT)");

        foreach (var row in rows)
        {
            var sgtTime = row.ExportTimestamp.ToOffset(SingaporeOffset);
            var sizeText = row.PdfSizeKb.HasValue
                ? row.PdfSizeKb.Value.ToString("F1", CultureInfo.InvariantCulture)
                : string.Empty;

            sb.Append(EscapeCsv(row.SheetNumber)).Append(',');
            sb.Append(EscapeCsv(row.SheetName)).Append(',');
            sb.Append(EscapeCsv(row.Revision)).Append(',');
            sb.Append(EscapeCsv(row.PdfFile)).Append(',');
            sb.Append(EscapeCsv(sizeText)).Append(',');
            sb.Append(EscapeCsv(row.DwgFile)).Append(',');
            sb.Append(EscapeCsv(sgtTime.ToString("dd MMM yyyy HH:mm:ss 'SGT'", CultureInfo.InvariantCulture)));
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static void WriteDrawingRegister(string filePath, IEnumerable<DrawingRegisterRow> rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        writer.Write(BuildDrawingRegisterCsv(rows));
    }

    public static string BuildCtbMappingCsv(IEnumerable<CtbMappingEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var sb = new StringBuilder();
        sb.AppendLine("ACI Color ID,RGB,Revit Proj LW (1-16),Revit Cut LW (1-16),CTB Lineweight (mm),Screening (%),Halftone,CP 83 Layer Name,System / Discipline,Notes");

        foreach (var e in entries)
        {
            sb.Append(e.AciColorId.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(EscapeCsv(e.Rgb)).Append(',');
            sb.Append(e.RevitProjectionLineWeight.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(e.RevitCutLineWeight.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(e.CtbLineweightMm.ToString("0.00", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(e.ScreeningPercent.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(e.Halftone ? "Yes" : "No").Append(',');
            sb.Append(EscapeCsv(e.Cp83LayerName)).Append(',');
            sb.Append(EscapeCsv(e.SystemOrDiscipline)).Append(',');
            sb.Append(EscapeCsv(e.Notes));
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static void WriteCtbMappingGuide(string filePath, IEnumerable<CtbMappingEntry> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        writer.Write(BuildCtbMappingCsv(entries));
    }

    public static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        if (!needsQuotes)
            return value;

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
