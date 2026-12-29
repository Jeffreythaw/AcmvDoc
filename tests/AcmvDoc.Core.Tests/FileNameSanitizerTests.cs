using AcmvDoc.Core.Export;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class FileNameSanitizerTests
{
    [Theory]
    [InlineData("M-AC-101 / Level 01: Plan*", "M-AC-101_Level_01_Plan")]
    [InlineData("CON", "_CON")]
    [InlineData("   ", "Untitled")]
    [InlineData("Level 02   ACMV  Ductwork", "Level_02_ACMV_Ductwork")]
    public void Sanitize_RemovesIllegalCharsAndHandlesReservedNames(string input, string expected)
    {
        Assert.Equal(expected, FileNameSanitizer.Sanitize(input));
    }

    [Fact]
    public void FormatSheetFileName_ExpandsPatternAndSanitizes()
    {
        var name = FileNameSanitizer.FormatSheetFileName(
            "{SheetNumber}_{SheetName}_{Revision}",
            "M-AC-L01",
            "Level 01: ACMV Duct & CHW Layout",
            "Rev 2");

        Assert.Equal("M-AC-L01_Level_01_ACMV_Duct_&_CHW_Layout_Rev_2", name);
    }
}
