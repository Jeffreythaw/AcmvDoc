using AcmvDoc.Core.Export;
using AcmvDoc.Core.Models;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class LinkDisciplineClassifierTests
{
    private readonly LinkOverrideConfig _config = new();

    [Theory]
    [InlineData("PRJ-ARC-B1-Model.rvt", LinkDiscipline.Architectural)]
    [InlineData("PRJ_STR_Superstructure.rvt", LinkDiscipline.Structural)]
    [InlineData("PRJ-C&S-Core.rvt", LinkDiscipline.Structural)]
    [InlineData("PRJ-ELEC-Lighting.rvt", LinkDiscipline.MepCoordination)]
    [InlineData("PRJ-FP-Sprinkler.rvt", LinkDiscipline.MepCoordination)]
    [InlineData("PRJ-ACMV-Main.rvt", LinkDiscipline.Unknown)]
    public void Classify_DetectsLinkDisciplineFromFileName(string linkName, LinkDiscipline expected)
    {
        Assert.Equal(expected, LinkDisciplineClassifier.Classify(linkName, _config));
    }
}
