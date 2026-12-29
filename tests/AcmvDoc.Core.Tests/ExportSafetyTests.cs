using AcmvDoc.Core.Export;
using Xunit;

public class ExportSafetyTests
{
    [Theory]
    [InlineData("FA", "FAN-1", false)]
    [InlineData("MV", "ACMV", false)]
    [InlineData("RA", "Drain", false)]
    [InlineData("CD", "ACDC", false)]
    [InlineData("SA", "SA-01", true)]
    [InlineData("EA", "L1_EA", true)]
    [InlineData("CHWS", "L1-CHWS-01", true)]
    [InlineData("Return Air", "Main Return Air", true)]
    public void TokenBoundaries(string token, string name, bool expected)
        => Assert.Equal(expected, FilterToken.Patterns(token).Any(p => p.Match switch
        {
            StringMatch.EqualsText => name == p.Text,
            StringMatch.Begins => name.StartsWith(p.Text),
            StringMatch.Ends => name.EndsWith(p.Text),
            _ => name.Contains(p.Text)
        }));

    [Theory]
    [InlineData(true, "old")]
    [InlineData(true, null)]
    [InlineData(false, null)]
    public void RejectsCollisionOrMissingOutput(bool result, string? existing)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "sheet.pdf");
            if (existing != null) File.WriteAllText(path, existing);
            Assert.ThrowsAny<IOException>(() => ExportOutput.Write(path, folder =>
            {
                if (existing != null) File.WriteAllText(Path.Combine(folder, "sheet.pdf"), "new");
                return result;
            }));
            if (existing != null) Assert.Equal(existing, File.ReadAllText(path));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void PublishesDwgWithReferenceAndProtectsRegister()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "sheet.dwg");
            ExportOutput.Write(path, folder =>
            {
                File.WriteAllText(Path.Combine(folder, "sheet.dwg"), "sheet");
                File.WriteAllText(Path.Combine(folder, "ref.dwg"), "reference");
                return true;
            });
            Assert.Equal("sheet", File.ReadAllText(path));
            Assert.Equal("reference", File.ReadAllText(Path.Combine(dir.FullName, "ref.dwg")));
            var csv = Path.Combine(dir.FullName, "register.csv");
            DrawingRegisterWriter.WriteDrawingRegister(csv, []);
            Assert.Throws<IOException>(() => DrawingRegisterWriter.WriteCtbMappingGuide(csv, []));
            Assert.StartsWith("Sheet Number", File.ReadAllText(csv));
        }
        finally { dir.Delete(true); }
    }
}
