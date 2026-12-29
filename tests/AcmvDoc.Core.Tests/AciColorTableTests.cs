using AcmvDoc.Core.Config;
using AcmvDoc.Core.Standards;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class AciColorTableTests
{
    [Theory]
    [InlineData(1, 255, 0, 0)]
    [InlineData(5, 0, 0, 255)]
    [InlineData(7, 0, 0, 0)]
    [InlineData(8, 128, 128, 128)]
    [InlineData(150, 0, 127, 255)]
    public void TryGetRgb_ReturnsExpectedStandardAciRgb(int aci, byte r, byte g, byte b)
    {
        Assert.True(AciColorTable.TryGetRgb(aci, out var rgb));
        Assert.Equal(r, rgb.R);
        Assert.Equal(g, rgb.G);
        Assert.Equal(b, rgb.B);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(255, true)]
    [InlineData(256, false)]
    public void IsValidAci_ValidatesRange1To255(int aci, bool expected)
    {
        Assert.Equal(expected, AciColorTable.IsValidAci(aci));
    }

    [Fact]
    public void BuildCtbMappingEntries_CoversLinksOtherMepAndAllAcmvSystems()
    {
        var cfg = AcmvDocConfigDefaults.CreateDefault();
        var entries = AciColorTable.BuildCtbMappingEntries(cfg);

        Assert.Equal(3 + cfg.NonAcmvMepServices.Count + cfg.AcmvSystems.Count, entries.Count);
        Assert.Contains(entries, e => e.AciColorId == 8 && e.Halftone && e.CtbLineweightMm == 0.09);
        Assert.Contains(entries, e => e.AciColorId == 1 && !e.Halftone && e.Cp83LayerName == "M-MEVS-SMOK-SMOK");
        Assert.Contains(entries, e => e.AciColorId == 150 && !e.Halftone && e.Cp83LayerName == "M-ACON-DUCT-SUPP");
    }
}
