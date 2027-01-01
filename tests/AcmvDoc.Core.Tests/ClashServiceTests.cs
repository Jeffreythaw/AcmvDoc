using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.Models;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed partial class ClashCheckTests
{
    [Fact]
    public void GroupingBenchmark()
    {
        var f = RunPair(MakeDuct(1,"a",new(0,0,0,200,200,200)), MakeBeam(2,"b",new(100,0,0,300,200,200))).Findings.Single();
        var rows = Enumerable.Range(0,20000).Select(i => f with { ClashKey = i.ToString("D6"), ClashBoxMm = new(i*1000,0,0,i*1000+100,100,100) }).ToArray();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var groups = ClashGroupingEngine.GroupFindings(rows, 500).Groups;
        Console.WriteLine($"20000 groups: {watch.ElapsedMilliseconds} ms");
        Assert.Equal(20000, groups.Count);
        Assert.All(groups, group => Assert.Single(group.Findings));
    }

    [Fact]
    public void MeasuredOverlapAndOpening()
    {
        var a = MakeDuct(1,"a",new(0,0,0,200,200,200),hasModeledInsulation:false);
        var b = MakeBeam(2,"b",new(100,0,0,300,200,200)) with { CategoryKey = "OST_Walls" };
        var f = Assert.Single(RunPair(a,b).Findings);
        Assert.Equal(100, f.PenetrationMm);
        Assert.Contains("Opening / sleeve?", f.Notes);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("{\"Entries\":{\"x\":null}}")]
    public void DamagedStoreCannotBecomeEmpty(string json) =>
        Assert.Throws<InvalidDataException>(() => ClashStatusManager.Deserialize(json));


    [Theory]
    [InlineData("Fire Protection Wet", "FP", "", 1)]
    [InlineData("Domestic Cold Water", "DCW", "", 1)]
    [InlineData("Vent", "ACDC", "", 1)]
    [InlineData("Sanitary", "Drain", "CDP", 0)]
    [InlineData("Sanitary", "L1-CHWS", "", 0)]
    [InlineData("", "Drain", "", 0)]
    public void OnlySideAExcludesOtherPipes(string service, string name, string abbreviation, int excluded)
    {
        var a = MakeDuct(1,"a",new(0,0,0,200,200,200)) with
        {
            CategoryKey = "OST_PipeFitting", IsPipeCategory = true, IsDuctCategory = false,
            SystemClassification = service, SystemName = name, SystemAbbreviation = abbreviation
        };
        var b = MakeBeam(2,"b",new(100,0,0,300,200,200));
        var report = RunPair(a,b);
        Assert.Equal(excluded, report.ExcludedSideACount);
        Assert.Equal(1-excluded, report.Findings.Count);
        Assert.Single(RunPair(b,a).Findings);
        Assert.Contains($"Side A other services,{excluded}", ClashCsvWriter.BuildCsv(report));
    }

    [Theory]
    [InlineData("Exhaust Air","EA",0)]
    [InlineData("Fire Protection Wet","FP",0)]
    [InlineData("Sanitary","CD",1)]
    [InlineData("","",1)]
    public void BareServicesOnSideB(string classification, string system, int expected)
    {
        var a = MakeBeam(2,"b",new(260,0,0,460,200,200));
        var b = MakeDuct(1,"a",new(0,0,0,200,200,200),hasModeledInsulation:false,system:system)
            with { SystemClassification = classification };
        Assert.Equal(expected, RunPair(a,b).Findings.Count);
    }

    [Fact]
    public void OpeningStaysConfirmed()
    {
        var a = MakeDuct(1,"a",new(0,0,0,200,200,200));
        var b = MakeBeam(2,"b",new(100,0,0,300,200,200)) with { CategoryKey = "OST_Floors" };
        var f = Assert.Single(RunPair(a,b).Findings);
        Assert.Equal(ClashResultKind.Confirmed, f.ResultKind);
        Assert.Contains("Opening / sleeve?", f.Notes);
    }

    [Fact]
    public void FarBoxesCountAsScreenedButMissingBoxesAreNotChecked()
    {
        var a = MakeDuct(1,"a",new(0,0,0,200,200,200),hasSolid:false) with { ClearedByBounds = true };
        var b = MakeBeam(2,"b",new(2000,0,0,2200,200,200),hasSolid:false) with { ClearedByBounds = true };
        var report = RunPair(a,b);
        Assert.Equal(2, report.Coverage.CheckedElementsCount);
        Assert.Equal(2, report.BoundsOnlyCount);
        Assert.True(report.Coverage.IsFullCoverage);
        Assert.Equal(1, RunPair(a,b with { BoundingBoxMm = null }).Coverage.NotCheckedElementsCount);
    }

    [Fact]
    public void OldConfigAndInvalidPatterns()
    {
        var config = AcmvDocConfigDefaults.CreateDefault();
        var json = System.Text.Json.Nodes.JsonNode.Parse(AcmvDocConfigLoader.Serialize(config))!;
        json["ClashCheck"]!.AsObject().Remove("NotInsulatedClassifications");
        var loaded = AcmvDocConfigLoader.LoadFromJson(json.ToJsonString());
        Assert.True(loaded.IsValid);
        Assert.Equal(new[] { "Exhaust Air", "Fire Protection*", "Sanitary", "Vent" },
            loaded.Config!.ClashCheck.NotInsulatedClassifications);
        config.ClashCheck.NotInsulatedClassifications = ["Fire*Wet"];
        Assert.Contains(AcmvDocConfigLoader.Validate(config), e => e.Contains("NotInsulatedClassifications"));
    }

    [Fact]
    public void MissingStatusCannotSilentlyResetReview()
    {
        var f = Assert.Single(RunPair(MakeDuct(1,"a",new(0,0,0,200,200,200)),
            MakeBeam(2,"b",new(100,0,0,300,200,200))).Findings);
        var store = new ClashStatusStore();
        ClashStatusManager.UpsertStatus(store, f, ClashReviewStatus.Reviewed, "Reviewer", "", DateTimeOffset.UtcNow);
        var data = System.Text.Json.Nodes.JsonNode.Parse(ClashStatusManager.Serialize(store))!;
        data["Entries"]![f.ClashKey]!.AsObject().Remove("Status");
        Assert.Throws<InvalidDataException>(() => ClashStatusManager.Deserialize(data.ToJsonString()));
    }

    [Fact]
    public void GroupingKeepsBreadthFirstOrderAcrossLongBoxesAndExactBoundaries()
    {
        var f = Assert.Single(RunPair(MakeDuct(1,"a",new(0,0,0,200,200,200)),
            MakeBeam(2,"b",new(100,0,0,300,200,200))).Findings);
        ClashFinding At(string key, double x, double end) =>
            f with { ClashKey = key, ClashBoxMm = new(x,0,0,end,10,10) };
        var result = ClashGroupingEngine.GroupFindings([
            At("d", -60,-50), At("c",10050,10060), At("a",0,10000), At("b",10110,10120),
            At("e",10171,10181), At("f",0,10) with { LevelName = "Other" }], 50);
        Assert.Equal(3, result.Groups.Count);
        Assert.Equal(new[] { "a", "c", "d", "b" }, result.Groups[0].Findings.Select(x => x.ClashKey));
    }
}
