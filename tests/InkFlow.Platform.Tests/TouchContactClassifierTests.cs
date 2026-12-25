using InkFlow.Platform.Touch;

namespace InkFlow.Platform.Tests;

public class TouchContactClassifierTests
{
    private readonly TouchContactClassifier _classifier = new();

    [Theory]
    [InlineData(1.0, 1.0, TouchAction.Write)]
    [InlineData(12.0, 15.0, TouchAction.Write)]
    [InlineData(39.9, 39.9, TouchAction.Write)]
    [InlineData(20.0, 79.0, TouchAction.Write)]       // geom mean ~39.75 < 40
    [InlineData(40.0, 40.0, TouchAction.AreaErase)]   // exact lower boundary
    [InlineData(20.0, 80.0, TouchAction.AreaErase)]   // elongated geom mean = sqrt(1600) = 40.0
    [InlineData(85.0, 110.0, TouchAction.AreaErase)]
    [InlineData(179.9, 179.9, TouchAction.AreaErase)]
    [InlineData(180.0, 180.0, TouchAction.Ignore)]    // exact palm reject boundary
    [InlineData(90.0, 360.0, TouchAction.Ignore)]     // elongated geom mean = 180.0
    [InlineData(240.0, 210.0, TouchAction.Ignore)]
    public void Classify_DefaultThresholds_ClassifiesWriteEraseAndPalmRejectBoundaries(
        double widthDip, double heightDip, TouchAction expected)
    {
        Assert.Equal(expected, _classifier.Classify(widthDip, heightDip));
    }

    [Theory]
    [InlineData(0.0, 20.0)]
    [InlineData(20.0, 0.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(-5.0, 20.0)]
    [InlineData(20.0, -5.0)]
    [InlineData(double.NaN, 20.0)]
    [InlineData(20.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 20.0)]
    [InlineData(20.0, double.NegativeInfinity)]
    public void Classify_ZeroNegativeOrNonFiniteDimensions_ReturnsIgnore(double widthDip, double heightDip)
    {
        Assert.Equal(TouchAction.Ignore, _classifier.Classify(widthDip, heightDip));
        Assert.Equal(0.0, TouchContactClassifier.ComputeEffectiveSizeDip(widthDip, heightDip));
    }

    [Theory]
    [InlineData(1e-200, 1e-200, TouchAction.Write)]  // must not underflow product to 0 -> Ignore
    [InlineData(1e200, 1e200, TouchAction.Ignore)]   // must not overflow/fail -> Ignore
    public void Classify_ExtremeTinyAndExtremeLargePositiveContacts_AvoidUnderflowAndOverflow(
        double widthDip, double heightDip, TouchAction expected)
    {
        Assert.Equal(expected, _classifier.Classify(widthDip, heightDip));
    }

    [Fact]
    public void ComputeEffectiveSizeDip_ComputesGeometricMean()
    {
        Assert.Equal(40.0, TouchContactClassifier.ComputeEffectiveSizeDip(20.0, 80.0), precision: 6);
        Assert.Equal(180.0, TouchContactClassifier.ComputeEffectiveSizeDip(90.0, 360.0), precision: 6);
    }

    [Fact]
    public void Classify_CustomThresholds_RespectsCustomBoundsAndRejectsInvalidThresholds()
    {
        Assert.Equal(TouchAction.Write, _classifier.Classify(24.0, 24.0, palmEraseThresholdDip: 25.0, palmRejectThresholdDip: 100.0));
        Assert.Equal(TouchAction.AreaErase, _classifier.Classify(25.0, 25.0, palmEraseThresholdDip: 25.0, palmRejectThresholdDip: 100.0));
        Assert.Equal(TouchAction.Ignore, _classifier.Classify(100.0, 100.0, palmEraseThresholdDip: 25.0, palmRejectThresholdDip: 100.0));

        // Equal thresholds: >= reject takes precedence -> Ignore
        Assert.Equal(TouchAction.Ignore, _classifier.Classify(50.0, 50.0, palmEraseThresholdDip: 50.0, palmRejectThresholdDip: 50.0));

        Assert.Throws<ArgumentOutOfRangeException>(() => _classifier.Classify(10, 10, palmEraseThresholdDip: 0.0, palmRejectThresholdDip: 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _classifier.Classify(10, 10, palmEraseThresholdDip: -5.0, palmRejectThresholdDip: 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _classifier.Classify(10, 10, palmEraseThresholdDip: double.NaN, palmRejectThresholdDip: 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _classifier.Classify(10, 10, palmEraseThresholdDip: 40.0, palmRejectThresholdDip: 39.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _classifier.Classify(10, 10, palmEraseThresholdDip: 40.0, palmRejectThresholdDip: double.PositiveInfinity));
    }
}
