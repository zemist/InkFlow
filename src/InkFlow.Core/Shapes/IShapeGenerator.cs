using InkFlow.Core.Models;

namespace InkFlow.Core.Shapes;

public interface IShapeGenerator
{
    ShapeKind Kind { get; }
    IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style);
}

public interface IShapeGeneratorRegistry
{
    IReadOnlyList<ShapeKind> SupportedShapes { get; }
    IShapeGenerator Get(ShapeKind kind);
}
