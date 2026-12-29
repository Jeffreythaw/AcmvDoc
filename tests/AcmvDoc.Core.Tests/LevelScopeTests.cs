using AcmvDoc.Core.ClashCheck;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class LevelScopeTests
{
    [Fact]
    public void IncludesCrossingRisersAndUnknownBoundsWithoutFillingGaps()
    {
        var bands = LevelScope.Bands([new("L3", 6000), new("L2", 3000), new("L1", 0), new("Roof", 9000)],
            new HashSet<string> { "L2", "Roof" });
        Assert.True(LevelScope.Intersects(bands, new(0, 0, 100, 1, 1, 8500)));
        Assert.True(LevelScope.Intersects(bands, new(0, 0, 9500, 1, 1, 9600)));
        Assert.True(LevelScope.Intersects(bands, null));
        Assert.False(LevelScope.Intersects(bands, new(0, 0, 6100, 1, 1, 8800)));
        Assert.False(LevelScope.Intersects(bands, new(0, 0, 100, 1, 1, 200)));
    }
}
