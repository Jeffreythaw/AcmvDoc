using AcmvDoc.Core.ClashCheck;
using Xunit;

namespace AcmvDoc.Core.Tests;

public class MeshDistanceTests
{
    [Theory]
    [InlineData(30)]
    [InlineData(49)]
    public void LongDuctsCrossingFarFromTheirEnds_ReturnsTheRealGap(double gap)
    {
        var lower = Box(0, 0, 0, 30_000, 600, 400);
        var upper = Box(7_000, -9_000, 400 + gap, 7_500, 4_000, 800 + gap);

        var result = MeshDistance.Measure(lower, upper, 100);

        Assert.Equal(MeshDistanceOutcome.WithinLimit, result.Outcome);
        Assert.Equal(gap, result.DistanceMm, 6);
        Assert.InRange(result.PointOnA.X, 7_000, 7_500);
    }

    [Fact]
    public void GapLargerThanLimit_ReturnsBeyondLimit()
    {
        var result = MeshDistance.Measure(Box(0, 0, 0, 100, 100, 100), Box(0, 0, 201, 100, 100, 300), 100);
        Assert.Equal(MeshDistanceOutcome.BeyondLimit, result.Outcome);
    }

    [Fact]
    public void DiagonalCorners_UsesTrueDistanceNotAxisGap()
    {
        var result = MeshDistance.Measure(Box(0, 0, 0, 100, 100, 100), Box(130, 140, 0, 200, 200, 100), 100);
        Assert.Equal(50, result.DistanceMm, 6);
    }

    [Fact]
    public void CrossingSurfaces_ReturnsZero()
    {
        var result = MeshDistance.Measure(Box(0, 0, 0, 1000, 100, 100), Box(400, -500, 20, 450, 500, 80), 10);
        Assert.Equal(0, result.DistanceMm);
    }

    [Fact]
    public void TooManyTrianglePairs_IsReportedInsteadOfGuessed()
    {
        var result = MeshDistance.Measure(Box(0, 0, 0, 1, 1, 1), Box(2, 0, 0, 3, 1, 1), 10, maxTrianglePairs: 10);
        Assert.Equal(MeshDistanceOutcome.TooComplex, result.Outcome);
    }

    private static List<Triangle3> Box(double x0, double y0, double z0, double x1, double y1, double z1)
    {
        Vec3 P(int i) => new((i & 1) == 0 ? x0 : x1, (i & 2) == 0 ? y0 : y1, (i & 4) == 0 ? z0 : z1);
        int[][] quads = [[0, 1, 3, 2], [4, 5, 7, 6], [0, 1, 5, 4], [2, 3, 7, 6], [0, 2, 6, 4], [1, 3, 7, 5]];
        return quads
            .SelectMany(q => new[] { new Triangle3(P(q[0]), P(q[1]), P(q[2])), new Triangle3(P(q[0]), P(q[2]), P(q[3])) })
            .ToList();
    }
}
