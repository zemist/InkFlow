namespace InkFlow.Platform.Touch;

public enum TouchAction
{
    Ignore,
    Write,
    AreaErase
}

/// <summary>
/// Classifies classroom infrared/capacitive touch contacts by contact size (in DIPs)
/// to separate finger writing from palm erasing without requiring hardware stylus pressure.
/// </summary>
public interface ITouchContactClassifier
{
    TouchAction Classify(
        double contactWidthDip,
        double contactHeightDip,
        double palmEraseThresholdDip = 40.0,
        double palmRejectThresholdDip = 180.0);
}
