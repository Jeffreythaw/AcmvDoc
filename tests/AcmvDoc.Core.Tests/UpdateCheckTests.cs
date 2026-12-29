using AcmvDoc.Core.Updates;
using Xunit;

namespace AcmvDoc.Core.Tests;

public class UpdateCheckTests
{
    [Theory]
    [InlineData("v0.4.1", true)]
    [InlineData("v0.10.0", true)]
    [InlineData("0.5.0", true)]
    [InlineData("v0.4.0", false)]
    [InlineData("v0.3.9", false)]
    [InlineData("latest", false)]
    [InlineData("v1", false)]
    [InlineData(null, false)]
    public void IsNewer_ComparesNumbersAndIgnoresUnreadableTags(string? tag, bool expected) =>
        Assert.Equal(expected, UpdateCheck.IsNewer(tag, new Version(0, 4, 0, 0)));

    [Theory]
    [InlineData("""{"tag_name":"v0.5.0"}""", "v0.5.0")]
    [InlineData("""{"message":"Not Found"}""", null)]
    [InlineData("[]", null)]
    public void ReadTag_ReadsOnlyTheTag(string json, string? expected) =>
        Assert.Equal(expected, UpdateCheck.ReadTag(json));

    [Theory]
    [InlineData(-23, false)]
    [InlineData(-25, true)]
    [InlineData(5, true)]
    public void IsDue_OnceADayOrWhenTheClockMovedBack(int hoursFromNow, bool expected)
    {
        var now = new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, UpdateCheck.IsDue(new UpdateState(now.AddHours(hoursFromNow), null, null), now));
    }

    [Fact]
    public void State_RoundTripsAndDamagedFileStartsFresh()
    {
        var path = Path.GetTempFileName();
        try
        {
            var state = new UpdateState(DateTimeOffset.UnixEpoch, "v0.5.0", "v0.4.0");
            UpdateCheck.SaveState(path, state);
            Assert.Equal(state, UpdateCheck.LoadState(path));

            File.WriteAllText(path, "{broken");
            Assert.Equal(UpdateState.Empty, UpdateCheck.LoadState(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
