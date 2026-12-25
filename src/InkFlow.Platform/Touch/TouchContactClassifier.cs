namespace InkFlow.Platform.Touch;

public sealed class TouchContactClassifier : ITouchContactClassifier
{
    public static double ComputeEffectiveSizeDip(double contactWidthDip, double contactHeightDip)
    {
        if (!double.IsFinite(contactWidthDip) || !double.IsFinite(contactHeightDip) ||
            contactWidthDip <= 0.0 || contactHeightDip <= 0.0)
        {
            return 0.0;
        }

        double product = contactWidthDip * contactHeightDip;
        return product > 0.0 && double.IsFinite(product)
            ? Math.Sqrt(product)
            : Math.Sqrt(contactWidthDip) * Math.Sqrt(contactHeightDip);
    }

    public TouchAction Classify(
        double contactWidthDip,
        double contactHeightDip,
        double palmEraseThresholdDip = 40.0,
        double palmRejectThresholdDip = 180.0)
    {
        if (!double.IsFinite(palmEraseThresholdDip) || palmEraseThresholdDip <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(palmEraseThresholdDip),
                palmEraseThresholdDip,
                "Palm erase threshold must be finite and greater than zero.");
        }

        if (!double.IsFinite(palmRejectThresholdDip) || palmRejectThresholdDip < palmEraseThresholdDip)
        {
            throw new ArgumentOutOfRangeException(
                nameof(palmRejectThresholdDip),
                palmRejectThresholdDip,
                "Palm reject threshold must be finite and greater than or equal to the palm erase threshold.");
        }

        double effectiveSize = ComputeEffectiveSizeDip(contactWidthDip, contactHeightDip);
        if (effectiveSize <= 0.0)
        {
            return TouchAction.Ignore;
        }

        if (effectiveSize >= palmRejectThresholdDip)
        {
            return TouchAction.Ignore;
        }

        if (effectiveSize >= palmEraseThresholdDip)
        {
            return TouchAction.AreaErase;
        }

        return TouchAction.Write;
    }
}
