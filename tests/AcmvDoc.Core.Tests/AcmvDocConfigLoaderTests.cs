using AcmvDoc.Core.Config;
using AcmvDoc.Core.Models;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class AcmvDocConfigLoaderTests
{
    [Fact]
    public void CreateDefault_IsValidAndRoundTripsCleanly()
    {
        var defaults = AcmvDocConfigDefaults.CreateDefault();
        var json = AcmvDocConfigLoader.Serialize(defaults);
        var result = AcmvDocConfigLoader.LoadFromJson(json);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.NotNull(result.Config);
        Assert.Equal("ACMV_Documentation", result.Config!.ViewTemplate.TemplateName);
        Assert.False(result.Config.PdfExport.AlwaysUseRaster);
        Assert.Equal("IndexColors", result.Config.DwgExport.ColorMode);
        Assert.Equal("R2018", result.Config.DwgExport.FileVersion);
        Assert.True(result.Config.AcmvSystems.Count >= 9);
    }

    [Fact]
    public void BundledConfigJsonFile_LoadsWithoutErrors()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var configPath = Path.Combine(repoRoot, "config", "acmv-doc-config.json");

        Assert.True(File.Exists(configPath), $"Expected bundled config at {configPath}");

        var result = AcmvDocConfigLoader.LoadFromFile(configPath);
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.NotNull(result.Config);
    }

    [Fact]
    public void Validate_RejectsOutOfRangeAciAndLineWeight()
    {
        var cfg = AcmvDocConfigDefaults.CreateDefault();
        cfg.AcmvSystems[0].AciColor = 300;
        cfg.AcmvSystems[0].ProjectionLineWeight = 20;
        cfg.AcmvSystems[0].CutLineWeight = 0;
        cfg.AcmvSystems[0].LineweightMm = -0.5;

        var errors = AcmvDocConfigLoader.Validate(cfg);

        Assert.Contains(errors, e => e.Contains("AciColor"));
        Assert.Contains(errors, e => e.Contains("ProjectionLineWeight"));
        Assert.Contains(errors, e => e.Contains("CutLineWeight"));
        Assert.Contains(errors, e => e.Contains("LineweightMm"));
    }

    [Fact]
    public void Validate_RejectsDuplicateFilterNamesAndInvalidEnums()
    {
        var cfg = AcmvDocConfigDefaults.CreateDefault();
        cfg.AcmvSystems[1].FilterName = cfg.AcmvSystems[0].FilterName;
        cfg.PdfExport.RasterQuality = "UltraMega";
        cfg.DwgExport.FileVersion = "R1999";

        var errors = AcmvDocConfigLoader.Validate(cfg);

        Assert.Contains(errors, e => e.Contains("Duplicate AcmvSystems FilterName"));
        Assert.Contains(errors, e => e.Contains("PdfExport.RasterQuality"));
        Assert.Contains(errors, e => e.Contains("DwgExport.FileVersion"));
    }

    [Fact]
    public void LoadFromJson_InvalidJsonReturnsError()
    {
        var result = AcmvDocConfigLoader.LoadFromJson("{ invalid json");
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Invalid JSON"));
    }

    [Fact]
    public void LoadFromJson_ExistingConfigWithOldSldAndBmsKeysLoadsWithoutError()
    {
        var defaults = AcmvDocConfigDefaults.CreateDefault();
        defaults.Schematic.SymbolMappings.Add(new SchematicSymbolRule
        {
            Symbol = "Panel",
            Categories = ["OST_ElectricalEquipment"],
            Keywords = ["DB"]
        });
        defaults.Schematic.SymbolMappings.Add(new SchematicSymbolRule
        {
            Symbol = "BmsPoint",
            Categories = ["OST_GenericModel"],
            Keywords = ["DDC"]
        });

        var baseJson = AcmvDocConfigLoader.Serialize(defaults);
        // Inject legacy top-level and nested SLD/BMS keys as an older user config might contain
        var withLegacyKeys = baseJson.Insert(baseJson.LastIndexOf('}'), """
            ,
            "ElectricalSld": { "DefaultViewName": "ACMV_Electrical_SLD" },
            "BmsSchematic": { "DefaultViewName": "ACMV_BMS_Schematic" }
            """);

        var result = AcmvDocConfigLoader.LoadFromJson(withLegacyKeys);
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.NotNull(result.Config);
    }
}
