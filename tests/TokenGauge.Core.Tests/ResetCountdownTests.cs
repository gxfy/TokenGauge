using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class ResetCountdownTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 8, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(-1, "待更新")]
    [InlineData(0, "待更新")]
    [InlineData(0.2, "1s")]
    [InlineData(59, "59s")]
    [InlineData(60, "1m 0s")]
    [InlineData(3599, "59m 59s")]
    [InlineData(3600, "1h 0m")]
    [InlineData(9120, "2h 32m")]
    [InlineData(86400, "1d 0h")]
    [InlineData(594000, "6d 21h")]
    public void FormatsTheRemainingTimeWithoutResettingQuota(double seconds, string expected) =>
        Assert.Equal(expected, ResetCountdown.Format(Now.AddSeconds(seconds), Now));

    [Fact]
    public void MissingTimeIsUnknownAndOffsetsRepresentTheSameInstant()
    {
        Assert.Equal("—", ResetCountdown.Format(null, Now));
        Assert.Equal("1h 0m", ResetCountdown.Format(Now.AddHours(1).ToOffset(TimeSpan.FromHours(8)), Now));
    }
}
