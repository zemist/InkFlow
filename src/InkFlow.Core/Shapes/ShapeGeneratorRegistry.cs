using InkFlow.Core.Models;

namespace InkFlow.Core.Shapes;

public sealed class ShapeGeneratorRegistry : IShapeGeneratorRegistry
{
    private readonly Dictionary<ShapeKind, IShapeGenerator> _generators = [];
    private readonly IReadOnlyList<ShapeKind> _supportedShapes;

    public ShapeGeneratorRegistry()
        : this([
            new LineShapeGenerator(),
            new DashedLineShapeGenerator(),
            new ArrowShapeGenerator(),
            new RectangleShapeGenerator(),
            new EllipseShapeGenerator()
        ])
    {
    }

    public ShapeGeneratorRegistry(IEnumerable<IShapeGenerator> generators)
    {
        ArgumentNullException.ThrowIfNull(generators);

        var supported = new List<ShapeKind>();
        foreach (var generator in generators)
        {
            ArgumentNullException.ThrowIfNull(generator);
            if (!_generators.ContainsKey(generator.Kind))
            {
                supported.Add(generator.Kind);
            }

            _generators[generator.Kind] = generator;
        }

        _supportedShapes = supported;
    }

    public IReadOnlyList<ShapeKind> SupportedShapes => _supportedShapes;

    public IShapeGenerator Get(ShapeKind kind)
    {
        if (_generators.TryGetValue(kind, out var generator))
        {
            return generator;
        }

        throw new NotSupportedException($"No shape generator is registered for '{kind}'.");
    }
}
