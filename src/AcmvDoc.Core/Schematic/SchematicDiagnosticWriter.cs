using System.Globalization;
using System.Text;
using AcmvDoc.Core.Export;

namespace AcmvDoc.Core.Schematic;

/// <summary>
/// Writes RFC 4180 CSV diagnostic reports listing unconnected MEP connectors and unknown-system elements
/// with their Revit ElementId.
/// </summary>
public static class SchematicDiagnosticWriter
{
    public static string BuildDiagnosticsCsv(IEnumerable<SchematicDiagnosticIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);

        var sb = new StringBuilder();
        sb.AppendLine("ElementId,IssueType,Category,FamilyAndType,Mark,Level,SystemName,Details");

        foreach (var issue in issues)
        {
            sb.Append(issue.ElementId.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(issue.IssueType.ToString())).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(issue.Category)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(issue.FamilyAndType)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(issue.Mark)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(issue.LevelName)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(issue.SystemName)).Append(',');
            sb.Append(DrawingRegisterWriter.EscapeCsv(issue.Details));
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static void WriteDiagnosticsCsv(string filePath, IEnumerable<SchematicDiagnosticIssue> issues)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.Write(BuildDiagnosticsCsv(issues));
    }
}
