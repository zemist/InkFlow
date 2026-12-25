using InkFlow.Core.Models;
using InkFlow.Core.Shapes;

namespace InkFlow.Core.Tests;

public class ShapeGeneratorTests
{
    public static TheoryData<ShapeKind> AllShapes =>
        new()
        {
            ShapeKind.Line,
            ShapeKind.DashedLine,
            ShapeKind.Arrow,
            ShapeKind.DashedArrow,
            ShapeKind.DoubleArrow,
            ShapeKind.Rectangle,
            ShapeKind.RightTriangle,
            ShapeKind.CircleFromCenter,
            ShapeKind.Ellipse,
            ShapeKind.CoordinatePlane,
            ShapeKind.FirstQuadrantAxes
        };

    [Fact]
    public void Registry_RegistersAllShapesAndRejectsUnsupported()
    {
        var registry = new ShapeGeneratorRegistry();

        Assert.Equal(Enum.GetValues<ShapeKind>().Length, registry.SupportedShapes.Count);
        foreach (var kind in Enum.GetValues<ShapeKind>())
        {
            Assert.Contains(kind, registry.SupportedShapes);
            var generator = registry.Get(kind);
            Assert.Equal(kind, generator.Kind);
        }

        Assert.Throws<NotSupportedException>(() => registry.Get((ShapeKind)999));
        Assert.Throws<ArgumentNullException>(() => new ShapeGeneratorRegistry(null!));
    }

    [Theory]
    [MemberData(nameof(AllShapes))]
    public void AllGenerators_ProduceValidFiniteStrokes_ForForwardAndReverseDrags(ShapeKind kind)
    {
        var registry = new ShapeGeneratorRegistry();
        var generator = registry.Get(kind);
        var style = new DrawingStyle(ColorRgba.Blue, 4.0);

        var drags = new[]
        {
            (Start: new StrokePoint(10, 20), End: new StrokePoint(210, 140)),
            (Start: new StrokePoint(210, 140), End: new StrokePoint(10, 20)),
            (Start: new StrokePoint(-50, 80), End: new StrokePoint(70, -40))
        };

        foreach (var (start, end) in drags)
        {
            var strokes = generator.Generate(start, end, style);
            Assert.NotEmpty(strokes);
            foreach (var stroke in strokes)
            {
                Assert.NotEqual(Guid.Empty, stroke.Id);
                Assert.Equal(kind, stroke.SourceShape);
                Assert.Equal(style, stroke.Style);
                Assert.True(stroke.Points.Count >= 2);
                Assert.All(stroke.Points, p =>
                {
                    Assert.True(double.IsFinite(p.X));
                    Assert.True(double.IsFinite(p.Y));
                    Assert.True(float.IsFinite(p.Pressure));
                });
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllShapes))]
    public void AllGenerators_DegenerateZeroLength_ProduceFiniteMinimalStrokeWithoutNaN(ShapeKind kind)
    {
        var registry = new ShapeGeneratorRegistry();
        var generator = registry.Get(kind);
        var style = DrawingStyle.DefaultPen;

        var points = new[]
        {
            (Start: new StrokePoint(50, 50), End: new StrokePoint(50, 50)),
            (Start: new StrokePoint(50, 50), End: new StrokePoint(50 + 1e-9, 50 - 1e-9))
        };

        foreach (var (start, end) in points)
        {
            var strokes = generator.Generate(start, end, style);
            var stroke = Assert.Single(strokes);
            Assert.Equal(kind, stroke.SourceShape);
            Assert.True(stroke.Points.Count >= 2);
            Assert.All(stroke.Points, p =>
            {
                Assert.True(double.IsFinite(p.X));
                Assert.True(double.IsFinite(p.Y));
            });
        }
    }

    [Theory]
    [MemberData(nameof(AllShapes))]
    public void AllGenerators_InvalidInputs_ThrowExpectedExceptions(ShapeKind kind)
    {
        var registry = new ShapeGeneratorRegistry();
        var generator = registry.Get(kind);
        var p1 = new StrokePoint(0, 0);
        var p2 = new StrokePoint(100, 100);

        Assert.Throws<ArgumentNullException>(() => generator.Generate(p1, p2, null!));

        Assert.ThrowsAny<ArgumentException>(() => generator.Generate(new StrokePoint(double.NaN, 0), p2, DrawingStyle.DefaultPen));
        Assert.ThrowsAny<ArgumentException>(() => generator.Generate(p1, new StrokePoint(0, double.PositiveInfinity), DrawingStyle.DefaultPen));
        Assert.ThrowsAny<ArgumentException>(() => generator.Generate(new StrokePoint(double.NegativeInfinity, 0), p2, DrawingStyle.DefaultPen));

        Assert.ThrowsAny<ArgumentException>(() => generator.Generate(p1, p2, new DrawingStyle(ColorRgba.Black, 0)));
        Assert.ThrowsAny<ArgumentException>(() => generator.Generate(p1, p2, new DrawingStyle(ColorRgba.Black, -3.0)));
        Assert.ThrowsAny<ArgumentException>(() => generator.Generate(p1, p2, new DrawingStyle(ColorRgba.Black, double.NaN)));
        Assert.ThrowsAny<ArgumentException>(() => generator.Generate(p1, p2, new DrawingStyle(ColorRgba.Black, double.PositiveInfinity)));
    }

    [Fact]
    public void LineGenerator_ReturnsSingleTwoPointStroke()
    {
        var generator = new ShapeGeneratorRegistry().Get(ShapeKind.Line);
        var start = new StrokePoint(12, 34);
        var end = new StrokePoint(98, 76);

        var strokes = generator.Generate(start, end, DrawingStyle.DefaultPen);
        var stroke = Assert.Single(strokes);
        Assert.Equal([start, end], stroke.Points);
    }

    [Fact]
    public void DashedLineGenerator_EmitsMultipleDashesForLongLineAndSingleSegmentForShortLine()
    {
        var generator = new ShapeGeneratorRegistry().Get(ShapeKind.DashedLine);
        var style = new DrawingStyle(ColorRgba.Black, 3.0);

        // Short line should collapse cleanly to a single segment
        var shortStrokes = generator.Generate(new StrokePoint(0, 0), new StrokePoint(4, 0), style);
        var single = Assert.Single(shortStrokes);
        Assert.Equal(0.0, single.Points[0].X, 5);
        Assert.Equal(4.0, single.Points[^1].X, 5);

        // Long line should emit multiple disjoint segments that never overshoot end
        var longStrokes = generator.Generate(new StrokePoint(10, 20), new StrokePoint(210, 20), style);
        Assert.True(longStrokes.Count > 1);
        foreach (var dash in longStrokes)
        {
            Assert.Equal(2, dash.Points.Count);
            Assert.InRange(dash.Points[0].X, 10.0, 210.0);
            Assert.InRange(dash.Points[1].X, 10.0, 210.0);
            Assert.Equal(20.0, dash.Points[0].Y, 5);
            Assert.Equal(20.0, dash.Points[1].Y, 5);
            Assert.True(dash.Points[1].X > dash.Points[0].X);
        }
        Assert.Equal(10.0, longStrokes[0].Points[0].X, 5);
        Assert.True(longStrokes[^1].Points[1].X <= 210.0 + 1e-6);
    }

    [Fact]
    public void ArrowGenerator_GeneratesShaftAndSymmetricBackwardWings()
    {
        var generator = new ShapeGeneratorRegistry().Get(ShapeKind.Arrow);
        var start = new StrokePoint(0, 0);
        var end = new StrokePoint(100, 0);

        var strokes = generator.Generate(start, end, DrawingStyle.DefaultPen);
        var allPoints = strokes.SelectMany(s => s.Points).ToList();

        Assert.Contains(allPoints, p => Math.Abs(p.X - start.X) < 1e-6 && Math.Abs(p.Y - start.Y) < 1e-6);
        Assert.Contains(allPoints, p => Math.Abs(p.X - end.X) < 1e-6 && Math.Abs(p.Y - end.Y) < 1e-6);

        // Wing endpoints are off the shaft (Y != 0) and symmetric about Y = 0, behind X = 100
        var offAxis = allPoints.Where(p => Math.Abs(p.Y) > 1.0).ToList();
        Assert.Equal(2, offAxis.Count);
        Assert.All(offAxis, p => Assert.True(p.X < end.X && p.X > start.X));
        Assert.Equal(offAxis[0].X, offAxis[1].X, 5);
        Assert.Equal(-offAxis[0].Y, offAxis[1].Y, 5);
    }

    [Fact]
    public void RectangleGenerator_ProducesClosedFivePointAxisAlignedBox()
    {
        var generator = new ShapeGeneratorRegistry().Get(ShapeKind.Rectangle);
        var strokes = generator.Generate(new StrokePoint(120, 80), new StrokePoint(20, 10), DrawingStyle.DefaultPen);

        var rect = Assert.Single(strokes);
        Assert.Equal(5, rect.Points.Count);
        Assert.Equal(rect.Points[0], rect.Points[^1]);

        Assert.Equal(20.0, rect.Points.Min(p => p.X), 5);
        Assert.Equal(120.0, rect.Points.Max(p => p.X), 5);
        Assert.Equal(10.0, rect.Points.Min(p => p.Y), 5);
        Assert.Equal(80.0, rect.Points.Max(p => p.Y), 5);
    }

    [Fact]
    public void EllipseGenerator_ProducesClosedLoopWithExactCardinalExtrema()
    {
        var generator = new ShapeGeneratorRegistry().Get(ShapeKind.Ellipse);
        var strokes = generator.Generate(new StrokePoint(100, 200), new StrokePoint(300, 100), DrawingStyle.DefaultPen);

        var ellipse = Assert.Single(strokes);
        Assert.True(ellipse.Points.Count >= 16);
        Assert.Equal(ellipse.Points[0], ellipse.Points[^1]);

        Assert.Equal(100.0, ellipse.Points.Min(p => p.X), 2);
        Assert.Equal(300.0, ellipse.Points.Max(p => p.X), 2);
        Assert.Equal(100.0, ellipse.Points.Min(p => p.Y), 2);
        Assert.Equal(200.0, ellipse.Points.Max(p => p.Y), 2);
    }

    [Theory]
    [MemberData(nameof(AllShapes))]
    public void AllGenerators_ExtremeHugeFiniteCoordinates_ReturnFiniteStrokesWithoutHanging(ShapeKind kind)
    {
        var registry = new ShapeGeneratorRegistry();
        var generator = registry.Get(kind);
        var style = DrawingStyle.DefaultPen;

        var extremeDrags = new[]
        {
            (Start: new StrokePoint(-1e308, 0), End: new StrokePoint(1e308, 0)),
            (Start: new StrokePoint(0, 0), End: new StrokePoint(1e308, 1e308)),
            (Start: new StrokePoint(1e308, 0), End: new StrokePoint(1e308, 100)),
            (Start: new StrokePoint(-double.MaxValue, -double.MaxValue), End: new StrokePoint(double.MaxValue, double.MaxValue))
        };

        foreach (var (start, end) in extremeDrags)
        {
            var strokes = generator.Generate(start, end, style);
            Assert.NotEmpty(strokes);
            foreach (var stroke in strokes)
            {
                Assert.NotEqual(Guid.Empty, stroke.Id);
                Assert.Equal(kind, stroke.SourceShape);
                Assert.True(stroke.Points.Count >= 2);
                Assert.All(stroke.Points, p =>
                {
                    Assert.True(double.IsFinite(p.X));
                    Assert.True(double.IsFinite(p.Y));
                    Assert.True(float.IsFinite(p.Pressure));
                });
            }
        }
    }
}
