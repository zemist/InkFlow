using InkFlow.Core.Models;

namespace InkFlow.Core.Input;

/// <summary>
/// Pluggable stroke width policy. V1 uses UniformWidthPolicy (pressure-free classroom whiteboards);
/// V2 can plug in velocity-simulated or hardware-pressure policies without changing core or UI.
/// </summary>
public interface IWidthPolicy
{
    double ComputeWidth(double baseThickness, StrokePoint previous, StrokePoint current, TimeSpan deltaTime);
}

public sealed class UniformWidthPolicy : IWidthPolicy
{
    public double ComputeWidth(double baseThickness, StrokePoint previous, StrokePoint current, TimeSpan deltaTime)
        => Math.Max(0.5, baseThickness);
}
