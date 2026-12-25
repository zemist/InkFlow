using InkFlow.Platform.Displays;

namespace InkFlow.Platform.Tests;

public class DisplayModelSmokeTests
{
    [Fact]
    public void DisplayInfo_ComputesDipDimensionsFromScaleFactor()
    {
        var secondary = new DisplayInfo(
            Id: @"\\.\DISPLAY2",
            FriendlyName: "Classroom Whiteboard",
            BoundsPx: new RectPx(1920, 0, 3840, 2160),
            WorkAreaPx: new RectPx(1920, 0, 3840, 2120),
            ScaleFactor: 1.5,
            IsPrimary: false);

        Assert.Equal(2560.0, secondary.WidthDip, precision: 3);
        Assert.Equal(1440.0, secondary.HeightDip, precision: 3);
        Assert.True(secondary.BoundsPx.Contains(2000, 100));
        Assert.False(secondary.BoundsPx.Contains(100, 100));
    }
}
