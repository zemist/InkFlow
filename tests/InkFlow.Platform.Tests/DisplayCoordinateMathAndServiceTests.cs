using InkFlow.Platform.Displays;

namespace InkFlow.Platform.Tests;

public class DisplayCoordinateMathAndServiceTests
{
    [Theory]
    [InlineData(96u, 96u, 1.0)]
    [InlineData(120u, 120u, 1.25)]
    [InlineData(144u, 144u, 1.5)]
    [InlineData(192u, 192u, 2.0)]
    [InlineData(0u, 144u, 1.5)]
    [InlineData(10u, 96u, 1.0)]
    [InlineData(0u, 0u, 1.0)]
    [InlineData(23u, 23u, 1.0)]
    public void ComputeScaleFactor_ComputesExpectedScaleAndFallbacks(uint dpiX, uint dpiY, double expected)
    {
        var scale = DisplayCoordinateMath.ComputeScaleFactor(dpiX, dpiY);
        Assert.Equal(expected, scale, precision: 4);
    }

    [Theory]
    [InlineData(0, 0, 1920, 1080, 1.0, 0.0, 0.0, 1920.0, 1080.0)]
    [InlineData(1920, 0, 2500, 1500, 1.25, 1536.0, 0.0, 2000.0, 1200.0)]
    [InlineData(1920, 0, 3840, 2160, 1.5, 1280.0, 0.0, 2560.0, 1440.0)]
    [InlineData(-1920, -240, 1920, 1080, 1.5, -1280.0, -160.0, 1280.0, 720.0)]
    [InlineData(-3840, 0, 3840, 2160, 2.0, -1920.0, 0.0, 1920.0, 1080.0)]
    public void PhysicalPixelsToDipBounds_HandlesMixedDpiAndNegativeCoordinates(
        int leftPx, int topPx, int widthPx, int heightPx, double scale,
        double expectedLeftDip, double expectedTopDip, double expectedWidthDip, double expectedHeightDip)
    {
        var result = DisplayCoordinateMath.PhysicalPixelsToDipBounds(
            new RectPx(leftPx, topPx, widthPx, heightPx),
            scale);

        Assert.Equal(expectedLeftDip, result.LeftDip, precision: 4);
        Assert.Equal(expectedTopDip, result.TopDip, precision: 4);
        Assert.Equal(expectedWidthDip, result.WidthDip, precision: 4);
        Assert.Equal(expectedHeightDip, result.HeightDip, precision: 4);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void BoundsConversions_InvalidScaleFactor_FallBackToOne(double invalidScale)
    {
        var boundsPx = new RectPx(100, 200, 1920, 1080);
        var dip = DisplayCoordinateMath.PhysicalPixelsToDipBounds(boundsPx, invalidScale);
        Assert.Equal((100.0, 200.0, 1920.0, 1080.0), dip);

        var px = DisplayCoordinateMath.DipBoundsToPhysicalPixels(100, 200, 1920, 1080, invalidScale);
        Assert.Equal(boundsPx, px);
    }

    [Theory]
    [InlineData(0.0, 0.0, 1920.0, 1080.0, 1.0, 0, 0, 1920, 1080)]
    [InlineData(1536.0, 0.0, 2000.0, 1200.0, 1.25, 1920, 0, 2500, 1500)]
    [InlineData(1280.0, 0.0, 2560.0, 1440.0, 1.5, 1920, 0, 3840, 2160)]
    [InlineData(-1280.0, -160.0, 1280.0, 720.0, 1.5, -1920, -240, 1920, 1080)]
    [InlineData(-1920.0, 0.0, 1920.0, 1080.0, 2.0, -3840, 0, 3840, 2160)]
    public void DipBoundsToPhysicalPixels_HandlesMixedDpiAndNegativeCoordinates(
        double leftDip, double topDip, double widthDip, double heightDip, double scale,
        int expectedLeftPx, int expectedTopPx, int expectedWidthPx, int expectedHeightPx)
    {
        var result = DisplayCoordinateMath.DipBoundsToPhysicalPixels(leftDip, topDip, widthDip, heightDip, scale);
        Assert.Equal(new RectPx(expectedLeftPx, expectedTopPx, expectedWidthPx, expectedHeightPx), result);
    }

    [Fact]
    public void DipBoundsToPhysicalPixels_NegativeDimensions_ClampsToZero()
    {
        var result = DisplayCoordinateMath.DipBoundsToPhysicalPixels(-100, -50, -30, -20, 1.5);
        Assert.Equal(new RectPx(-150, -75, 0, 0), result);
    }

    [Fact]
    public void FindDisplayAtPhysicalPoint_FindsCorrectDisplayOrNull()
    {
        var leftSecondary = new DisplayInfo(
            @"\\.\DISPLAY2", "Left Monitor",
            new RectPx(-1920, 0, 1920, 1080),
            new RectPx(-1920, 0, 1920, 1040),
            1.0, IsPrimary: false);

        var primary = new DisplayInfo(
            @"\\.\DISPLAY1", "Primary",
            new RectPx(0, 0, 1920, 1080),
            new RectPx(0, 0, 1920, 1040),
            1.25, IsPrimary: true);

        var right4k = new DisplayInfo(
            @"\\.\DISPLAY3", "Right 4K",
            new RectPx(1920, 0, 3840, 2160),
            new RectPx(1920, 0, 3840, 2100),
            1.5, IsPrimary: false);

        var displays = new[] { leftSecondary, primary, right4k };

        Assert.Same(leftSecondary, DisplayCoordinateMath.FindDisplayAtPhysicalPoint(displays, -1920, 0));
        Assert.Same(leftSecondary, DisplayCoordinateMath.FindDisplayAtPhysicalPoint(displays, -1, 1079));
        Assert.Same(primary, DisplayCoordinateMath.FindDisplayAtPhysicalPoint(displays, 0, 0));
        Assert.Same(right4k, DisplayCoordinateMath.FindDisplayAtPhysicalPoint(displays, 1920, 500));
        Assert.Null(DisplayCoordinateMath.FindDisplayAtPhysicalPoint(displays, 0, 1080));
        Assert.Null(DisplayCoordinateMath.FindDisplayAtPhysicalPoint(displays, 6000, 100));
        Assert.Null(DisplayCoordinateMath.FindDisplayAtPhysicalPoint([], 0, 0));
    }

    [Fact]
    public void Win32DisplayService_EnumeratesPrimaryAndSupportsCaseInsensitiveLookup()
    {
        var service = new Win32DisplayService();

        var displays = service.GetDisplays();
        Assert.NotEmpty(displays);

        var primary = service.GetPrimaryDisplay();
        Assert.Contains(primary, displays);
        Assert.True(primary.BoundsPx.Width > 0);
        Assert.True(primary.BoundsPx.Height > 0);
        Assert.True(primary.SafeScaleFactor >= 0.1);

        var byExactId = service.FindById(primary.Id);
        var byLowerId = service.FindById(primary.Id.ToLowerInvariant());
        var byUpperId = service.FindById(primary.Id.ToUpperInvariant());

        Assert.NotNull(byExactId);
        Assert.Equal(primary.Id, byExactId!.Id);
        Assert.Equal(primary.Id, byLowerId?.Id);
        Assert.Equal(primary.Id, byUpperId?.Id);

        Assert.Null(service.FindById(null!));
        Assert.Null(service.FindById(""));
        Assert.Null(service.FindById("   "));
        Assert.Null(service.FindById(@"\\.\NON_EXISTENT_DISPLAY_999"));
    }

    [Fact]
    public void Win32DisplayService_HandleWindowMessage_RaisesDisplaysChangedOnlyForWmDisplayChange()
    {
        var service = new Win32DisplayService();
        var raised = 0;
        service.DisplaysChanged += (_, _) => raised++;

        Assert.False(service.HandleWindowMessage(0x000F)); // WM_PAINT
        Assert.False(service.HandleWindowMessage(0x0010)); // WM_CLOSE
        Assert.Equal(0, raised);

        Assert.True(service.HandleWindowMessage(Win32DisplayService.WmDisplayChange)); // 0x007E
        Assert.Equal(1, raised);

        service.NotifyDisplaysChanged();
        Assert.Equal(2, raised);
    }
}
