using System.Text;
using AcmvDoc.Core.Config;
using Xunit;

namespace AcmvDoc.Core.Tests;

public class TabNameResolverTests
{
    [Fact]
    public void Resolve_NullOrMissingFile_ReturnsDefaultAcmv()
    {
        Assert.Equal("ACMV", TabNameResolver.Resolve(null));
        Assert.Equal("ACMV", TabNameResolver.ReadFromFile(null));
        Assert.Equal("ACMV", TabNameResolver.ReadFromFile(""));
        Assert.Equal("ACMV", TabNameResolver.ReadFromFile(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.txt")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n  ")]
    [InlineData("\uFEFF   \r\n")]
    public void Resolve_EmptyOrWhitespaceOnly_ReturnsDefaultAcmv(string input)
    {
        Assert.False(TabNameResolver.TryNormalize(input, out var normalized));
        Assert.Equal("ACMV", normalized);
        Assert.Equal("ACMV", TabNameResolver.Resolve(input));
    }

    [Fact]
    public void Resolve_TrimsOuterSpacesTabsAndNewlines()
    {
        Assert.Equal("My Team", TabNameResolver.Resolve("   My Team  \r\n"));
        Assert.Equal("MEP Tools", TabNameResolver.Resolve("\t MEP Tools \n"));
    }

    [Fact]
    public void Resolve_LengthBoundary_Accepts30Rejects31()
    {
        var exactly30 = new string('A', 30);
        var length31 = new string('A', 31);

        Assert.True(TabNameResolver.TryNormalize(exactly30, out var ok));
        Assert.Equal(exactly30, ok);

        Assert.False(TabNameResolver.TryNormalize(length31, out var fallback));
        Assert.Equal("ACMV", fallback);

        // Leading/trailing whitespace trimmed before length check -> 30 chars still valid
        Assert.Equal(exactly30, TabNameResolver.Resolve($"  {exactly30}  \r\n"));
    }

    [Theory]
    [InlineData("AC\0MV")]
    [InlineData("AC\u0007MV")]
    [InlineData("AC\tMV")]
    [InlineData("AC\nMV")]
    [InlineData("AC\rMV")]
    [InlineData("AC\u001BMV")]
    [InlineData("AC\u007FMV")]
    public void Resolve_InteriorControlCharacter_ReturnsDefaultAcmv(string input)
    {
        Assert.False(TabNameResolver.TryNormalize(input, out var normalized));
        Assert.Equal("ACMV", normalized);
    }

    [Fact]
    public void Resolve_MyanmarUnicodeText_AcceptedAndLengthChecked()
    {
        const string myanmarTab = "မြန်မာ ACMV";
        Assert.True(TabNameResolver.TryNormalize($"  {myanmarTab}\r\n", out var normalized));
        Assert.Equal(myanmarTab, normalized);

        var myanmar30 = new string('က', 30);
        var myanmar31 = new string('က', 31);
        Assert.Equal(myanmar30, TabNameResolver.Resolve(myanmar30));
        Assert.Equal("ACMV", TabNameResolver.Resolve(myanmar31));
    }

    [Fact]
    public void Resolve_LeadingUtf16BomChar_IsStripped()
    {
        Assert.Equal("Custom Tab", TabNameResolver.Resolve("\uFEFFCustom Tab"));
        Assert.Equal("အဲကွန်း", TabNameResolver.Resolve("\uFEFF  အဲကွန်း  "));
    }

    [Fact]
    public void ReadFromBytes_Utf16LeBom_PreservesEnglishAndMyanmar()
    {
        var utf16LeWithBom = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        var preamble = utf16LeWithBom.GetPreamble();
        Assert.Equal(new byte[] { 0xFF, 0xFE }, preamble);

        var payload = preamble.Concat(utf16LeWithBom.GetBytes("  မြန်မာ ACMV  \r\n")).ToArray();
        Assert.Equal("မြန်မာ ACMV", TabNameResolver.ReadFromBytes(payload));
    }

    [Fact]
    public void ReadFromBytes_Utf16BeBomAndUtf8BomAndPlainUtf8_AllSupported()
    {
        var utf16BeWithBom = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        var beBytes = utf16BeWithBom.GetPreamble().Concat(utf16BeWithBom.GetBytes("BE Tab")).ToArray();
        Assert.Equal("BE Tab", TabNameResolver.ReadFromBytes(beBytes));

        var utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var u8BomBytes = utf8WithBom.GetPreamble().Concat(utf8WithBom.GetBytes("အဲကွန်း")).ToArray();
        Assert.Equal("အဲကွန်း", TabNameResolver.ReadFromBytes(u8BomBytes));

        var plainUtf8 = Encoding.UTF8.GetBytes("Plain UTF8");
        Assert.Equal("Plain UTF8", TabNameResolver.ReadFromBytes(plainUtf8));
    }

    [Fact]
    public void ReadFromBytes_InvalidOrCorruptBytes_ReturnsDefaultAcmv()
    {
        Assert.Equal("ACMV", TabNameResolver.ReadFromBytes(null));
        Assert.Equal("ACMV", TabNameResolver.ReadFromBytes(Array.Empty<byte>()));
        // Invalid UTF-8 byte sequence
        Assert.Equal("ACMV", TabNameResolver.ReadFromBytes(new byte[] { 0x80, 0xFE, 0xFF }));
    }

    [Fact]
    public void ReadFromFile_Utf16LeBomFile_ReadsMyanmarTabNameEndToEnd()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"acmv-tab-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(tempFile, "အဲကွန်း Tools", new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
            Assert.Equal("အဲကွန်း Tools", TabNameResolver.ReadFromFile(tempFile));

            File.WriteAllText(tempFile, "   \r\n", new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
            Assert.Equal("ACMV", TabNameResolver.ReadFromFile(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
