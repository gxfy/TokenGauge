using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class TaskbarSlotTests
{
    private static readonly PixelRect Bar = new(0, 1032, 1920, 48);
    private static readonly PixelRect Tray = new(1590, 1032, 330, 48);

    [Fact]
    public void UsesFreeSpaceImmediatelyBeforeNotificationTray()
    {
        var slot = TaskbarSlotPlanner.Find(Bar, Tray, [new(16, 1036, 352, 40)], 340, 280, 36, 12);
        Assert.Equal(new PixelRect(1238, 1038, 340, 36), slot);
    }

    [Fact]
    public void ShrinksToAvailableWidthAndKeepsMarginsOnBothSides()
    {
        var button = new PixelRect(1100, 1036, 150, 40);
        var slot = TaskbarSlotPlanner.Find(Bar, Tray, [button], 400, 280, 36, 12);
        Assert.Equal(new PixelRect(1262, 1038, 316, 36), slot);
        Assert.True(slot!.Value.Left >= button.Right + 12);
        Assert.Equal(Tray.Left - 12, slot.Value.Right);
    }

    [Fact]
    public void HidesWhenAppsUseTheSpaceBeforeTrayEvenWithLargeEarlierGaps()
    {
        Assert.Null(TaskbarSlotPlanner.Find(Bar, Tray,
            [new(16, 1036, 350, 40), new(1400, 1036, 140, 40)], 340, 280, 36, 12));
    }

    [Fact]
    public void HandlesNegativeMonitorCoordinatesAndScaledPixels()
    {
        var slot = TaskbarSlotPlanner.Find(new(-2400, 1290, 2400, 60), new(-412, 1290, 412, 60),
            [new(-2380, 1295, 440, 50)], 425, 350, 45, 15);
        Assert.Equal(new PixelRect(-852, 1297, 425, 45), slot);
    }

    [Fact]
    public void CannotPlaceWithoutReliableAppGeometryOrOnVerticalTaskbar()
    {
        Assert.Null(TaskbarSlotPlanner.Find(Bar, Tray, [], 340, 280, 36, 12));
        Assert.Null(TaskbarSlotPlanner.Find(new(0, 0, 48, 1080), Tray, [new(0, 0, 40, 40)], 340, 280, 36, 12));
    }

    [Fact]
    public void OverlappingUnsortedButtonsAndOffTaskbarElementsRemainSafe()
    {
        var slot = TaskbarSlotPlanner.Find(Bar, Tray,
            [new(700, 1034, 300, 44), new(10, 1034, 600, 44), new(500, 1034, 300, 44), new(1250, 900, 400, 40)],
            340, 280, 36, 12);
        Assert.Equal(new PixelRect(1238, 1038, 340, 36), slot);
    }
}
