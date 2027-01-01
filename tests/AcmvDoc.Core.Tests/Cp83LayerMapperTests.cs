using AcmvDoc.Core.Config;
using AcmvDoc.Core.Standards;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class Cp83LayerMapperTests
{
    [Theory]
    [InlineData("M-ACON-DUCT-", "SUPP", "M-ACON-DUCT-SUPP")]
    [InlineData("M-ACON-EQPT-", "EQPT", "M-ACON-EQPT-EQPT")]
    [InlineData("M-ACON-SUDF-", "DIFF", "M-ACON-SUDF-DIFF")]
    [InlineData("M-ACON-REDF-", "GRIL", "M-ACON-REDF-GRIL")]
    [InlineData("M-CWAT-", "CHWS", "M-CWAT-CHWS")]
    [InlineData("M-MEVS-SMOK-", "SMOK", "M-MEVS-SMOK-SMOK")]
    [InlineData("M-MEVS-STRC-", "STRC", "M-MEVS-STRC-STRC")]
    [InlineData("m-acon-duct-", "supply air", "M-ACON-DUCT-SUPPLY-AIR")]
    public void BuildLayerName_ProducesValidCp83UppercaseNames(string basePrefix, string modifier, string expected)
    {
        var layer = Cp83LayerMapper.BuildLayerName(basePrefix, modifier);
        Assert.Equal(expected, layer);
        Assert.True(Cp83LayerMapper.IsValidDwgLayerName(layer));
    }

    [Theory]
    [InlineData("M-ACON-DUCT-SUPP", true)]
    [InlineData("M-CWAT-CHWS", true)]
    [InlineData("INVALID/LAYER", false)]
    [InlineData("BAD:NAME", false)]
    [InlineData("-LEADING-HYPHEN", false)]
    [InlineData("", false)]
    public void IsValidDwgLayerName_ChecksIllegalDwgCharacters(string candidate, bool expected)
    {
        Assert.Equal(expected, Cp83LayerMapper.IsValidDwgLayerName(candidate));
    }

    [Fact]
    public void BuildDwgExportLayerRules_IncludesAllRequiredCp83Prefixes()
    {
        var cfg = AcmvDocConfigDefaults.CreateDefault();
        var rules = Cp83LayerMapper.BuildDwgExportLayerRules(cfg);

        var bases = rules.Select(r => r.Cp83LayerBase).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("M-ACON-DUCT-", bases);
        Assert.Contains("M-ACON-EQPT-", bases);
        Assert.Contains("M-ACON-SUDF-", bases);
        Assert.Contains("M-ACON-REDF-", bases);
        Assert.Contains("M-CWAT-", bases);
        Assert.Contains("M-MEVS-SMOK-", bases);
        Assert.Contains("M-MEVS-STRC-", bases);

        var ductRule = rules.First(r => r.RevitCategoryName == "Ducts");
        Assert.True(ductRule.AppendSystemClassificationModifier);
        Assert.Equal(150, ductRule.ProjectionAciColor);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LayerModifiers_AlwaysStartWithCategory_BecauseRevitRefusesTheLayerWithoutIt(bool useSystemClassification)
    {
        var cfg = AcmvDocConfigDefaults.CreateDefault();
        cfg.DwgExport.UseSystemClassificationModifier = useSystemClassification;

        foreach (var rule in Cp83LayerMapper.BuildDwgExportLayerRules(cfg))
        {
            DwgLayerModifier[] expected = rule.AppendSystemClassificationModifier
                ? [new(DwgLayerModifierKind.Category, "-"), new(DwgLayerModifierKind.SystemClassification, "")]
                : [new(DwgLayerModifierKind.Category, "")];
            Assert.Equal(expected, rule.LayerModifiers);
        }

        Assert.Equal(useSystemClassification,
            Cp83LayerMapper.BuildDwgExportLayerRules(cfg).Any(r => r.LayerModifiers.Count == 2));
    }
}
