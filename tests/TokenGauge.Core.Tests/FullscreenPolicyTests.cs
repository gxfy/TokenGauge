using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Core.Tests;

public class FullscreenPolicyTests
{
    [Theory]
    [InlineData(0, false, "App", true)]
    [InlineData(0x80, false, "CaptureOverlay", false)]
    [InlineData(0x08000000, false, "SelectionOverlay", false)]
    [InlineData(0, true, "Popup", false)]
    [InlineData(0, false, "Progman", false)]
    [InlineData(0, false, "WorkerW", false)]
    [InlineData(0, false, "Shell_TrayWnd", false)]
    public void DistinguishesOverlaysFromFullscreenApps(long style, bool owned, string windowClass, bool expected) =>
        Assert.Equal(expected, FullscreenPolicy.ShouldHideWidget(new(0, 0, 1920, 1080), new(0, 0, 1920, 1080), style, owned, windowClass));

    [Fact]
    public void WorkAreaAndOtherMonitorDoNotHide() {
        Assert.False(FullscreenPolicy.ShouldHideWidget(new(0, 0, 1920, 1032), new(0, 0, 1920, 1080), 0, false, "App"));
        Assert.False(FullscreenPolicy.ShouldHideWidget(new(1920, 0, 1920, 1080), new(0, 0, 1920, 1080), 0, false, "App"));
    }
}
