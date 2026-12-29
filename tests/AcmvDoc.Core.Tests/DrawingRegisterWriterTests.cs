using AcmvDoc.Core.Config;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Standards;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class DrawingRegisterWriterTests
{
    [Fact]
    public void BuildDrawingRegisterCsv_FormatsColumnsSgtTimestampAndQuotesCommas()
    {
        var utcTime = new DateTimeOffset(2026, 12, 29, 12, 30, 0, TimeSpan.Zero); // 20:30:00 SGT
        var rows = new[]
        {
            new DrawingRegisterRow(
                SheetNumber: "M-AC-101",
                SheetName: "Level 01, North Wing ACMV Layout",
                Revision: "R2",
                PdfFile: "M-AC-101_Level_01_North_Wing_ACMV_Layout_R2.pdf",
                PdfSizeKb: 428.74,
                DwgFile: "M-AC-101_Level_01_North_Wing_ACMV_Layout_R2.dwg",
                ExportTimestamp: utcTime)
        };

        var csv = DrawingRegisterWriter.BuildDrawingRegisterCsv(rows);
        var lines = csv.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.Equal("Sheet Number,Sheet Name,Revision,PDF File,PDF Size (KB),DWG File,Export Timestamp (SGT)", lines[0]);
        Assert.Contains("\"Level 01, North Wing ACMV Layout\"", lines[1]);
        Assert.Contains("428.7", lines[1]);
        Assert.Contains("29 Dec 2026 20:30:00 SGT", lines[1]);
    }

    [Fact]
    public void BuildCtbMappingCsv_MatchesBundledGuideHeaderAndRows()
    {
        var cfg = AcmvDocConfigDefaults.CreateDefault();
        var entries = AciColorTable.BuildCtbMappingEntries(cfg);
        var csv = DrawingRegisterWriter.BuildCtbMappingCsv(entries);

        Assert.StartsWith("ACI Color ID,RGB,Revit Proj LW (1-16),Revit Cut LW (1-16),CTB Lineweight (mm),Screening (%),Halftone,CP 83 Layer Name,System / Discipline,Notes", csv);
        Assert.Contains("M-ACON-DUCT-SUPP", csv);
        Assert.Contains("M-MEVS-SMOK-SMOK", csv);
        Assert.Contains("M-CWAT-CHWS", csv);
    }
}
