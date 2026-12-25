using InkFlow.Core.Editing;
using InkFlow.Core.Models;
using InkFlow.Core.Preferences;
using InkFlow.Core.Services;
using InkFlow.Core.Shapes;
using InkFlow.Core.Stamps;

namespace InkFlow.Core.Tests;

public class V2FeaturesTests
{
    [Theory]
    [InlineData(ShapeKind.DashedArrow)]
    [InlineData(ShapeKind.DoubleArrow)]
    [InlineData(ShapeKind.RightTriangle)]
    [InlineData(ShapeKind.CircleFromCenter)]
    [InlineData(ShapeKind.CoordinatePlane)]
    [InlineData(ShapeKind.FirstQuadrantAxes)]
    public void PhysicsShapeGenerators_ProduceValidFiniteStrokes(ShapeKind kind)
    {
        var registry = new ShapeGeneratorRegistry();
        var gen = registry.Get(kind);
        var strokes = gen.Generate(new StrokePoint(100, 100), new StrokePoint(320, 260), DrawingStyle.DefaultPen);

        Assert.NotEmpty(strokes);
        foreach (var stroke in strokes)
        {
            Assert.Equal(kind, stroke.SourceShape);
            Assert.True(stroke.Points.Count >= 2);
            Assert.All(stroke.Points, p =>
            {
                Assert.True(double.IsFinite(p.X));
                Assert.True(double.IsFinite(p.Y));
            });
        }
    }

    [Fact]
    public void CircleFromCenter_UsesStartAsCenterAndDistanceToEndAsRadius()
    {
        var gen = new CircleFromCenterShapeGenerator();
        var center = new StrokePoint(200, 150);
        var edge = new StrokePoint(260, 230); // distance = 100
        var strokes = gen.Generate(center, edge, DrawingStyle.DefaultPen);

        var pts = Assert.Single(strokes).Points;
        Assert.All(pts, p =>
        {
            var r = double.Hypot(p.X - center.X, p.Y - center.Y);
            Assert.Equal(100.0, r, precision: 5);
        });
    }

    [Fact]
    public void ShapeConstraintHelper_SnapsNearlyHorizontalLineToExactHorizontal()
    {
        var start = new StrokePoint(100, 100);
        var end = new StrokePoint(300, 112); // slight slant
        var snapped = ShapeConstraintHelper.ApplyAlignment(start, end, ShapeKind.Line, alignmentEnabled: true);

        Assert.Equal(100.0, snapped.Y, precision: 5);
        Assert.True(snapped.X > 290.0);
    }

    [Fact]
    public void StrokeTransformService_SelectTranslateRotateFlipScaleClone_Works()
    {
        var s1 = new StrokeData(Guid.NewGuid(), [new StrokePoint(10, 10), new StrokePoint(50, 10)], DrawingStyle.DefaultPen);
        var s2 = new StrokeData(Guid.NewGuid(), [new StrokePoint(500, 500), new StrokePoint(540, 520)], DrawingStyle.DefaultPen);

        var hit = StrokeTransformService.SelectByRectangle([s1, s2], new StrokeBounds(0, 0, 100, 100));
        Assert.Single(hit);
        Assert.Equal(s1.Id, hit[0].Id);

        var moved = StrokeTransformService.Translate(hit, 20, 30);
        Assert.Equal(30, moved[0].Points[0].X, precision: 5);
        Assert.Equal(40, moved[0].Points[0].Y, precision: 5);

        var bounds = StrokeTransformService.ComputeBounds(moved);
        var rotated = StrokeTransformService.Rotate(moved, new StrokePoint(bounds.CenterX, bounds.CenterY), 90);
        Assert.Equal(bounds.CenterX, rotated[0].Points[0].X, precision: 5);

        var flippedH = StrokeTransformService.FlipHorizontal(hit, 30);
        Assert.Equal(50, flippedH[0].Points[0].X, precision: 5);
        Assert.Equal(10, flippedH[0].Points[1].X, precision: 5);

        var flippedV = StrokeTransformService.FlipVertical(hit, 20);
        Assert.Equal(30, flippedV[0].Points[0].Y, precision: 5);

        var cloned = StrokeTransformService.CloneWithOffset(hit, 15, 25);
        Assert.NotEqual(s1.Id, cloned[0].Id);
        Assert.Equal(25, cloned[0].Points[0].X, precision: 5);
    }

    [Fact]
    public void StrokeTransformService_SelectByLasso_CatchesEnclosedPointsAndCrossingLineSegments()
    {
        // Stroke inside the lasso
        var inside = new StrokeData(Guid.NewGuid(), [new StrokePoint(110, 110), new StrokePoint(120, 120)], DrawingStyle.DefaultPen);
        // Long straight line whose endpoints are OUTSIDE the lasso, but segment crosses through the middle
        var crossing = new StrokeData(Guid.NewGuid(), [new StrokePoint(0, 120), new StrokePoint(300, 120)], DrawingStyle.DefaultPen);
        // Far away stroke
        var farAway = new StrokeData(Guid.NewGuid(), [new StrokePoint(400, 400), new StrokePoint(450, 450)], DrawingStyle.DefaultPen);

        StrokePoint[] lasso =
        [
            new(100, 100),
            new(150, 100),
            new(150, 150),
            new(100, 150)
        ];

        var hits = StrokeTransformService.SelectByLasso([inside, crossing, farAway], lasso);
        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, s => s.Id == inside.Id);
        Assert.Contains(hits, s => s.Id == crossing.Id);
    }

    [Theory]
    [InlineData(29.0, 30.0, true)]
    [InlineData(-46.5, -45.0, true)]
    [InlineData(88.2, 90.0, true)]
    [InlineData(178.5, 180.0, true)]
    [InlineData(-178.5, 180.0, true)]
    [InlineData(17.0, 17.0, false)]
    public void StrokeTransformService_SnapRotationAngle_SnapsCommonAnglesAndKeepsFreeAngles(
        double raw, double expected, bool expectSnapped)
    {
        var (angle, snapped) = StrokeTransformService.SnapRotationAngle(raw);
        Assert.Equal(expectSnapped, snapped);
        Assert.Equal(expected, angle, precision: 5);
    }

    [Fact]
    public void FileCustomStampRepository_SaveListInstantiateDelete_RoundTripsCleanly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"inkflow-stamps-{Guid.NewGuid():N}");
        try
        {
            var repo = new FileCustomStampRepository(tempDir);
            var source = new StrokeData(
                Guid.NewGuid(),
                [new StrokePoint(100, 200), new StrokePoint(200, 200), new StrokePoint(200, 300)],
                DrawingStyle.DefaultPen);

            var created = repo.CreateFromStrokes("小灯泡", [source]);
            var all = repo.ListAll();
            var loaded = Assert.Single(all);
            Assert.Equal("小灯泡", loaded.Name);
            Assert.Equal(100, loaded.Width, precision: 3);
            Assert.Equal(100, loaded.Height, precision: 3);

            var placed = repo.InstantiateAt(loaded, new StrokePoint(500, 400));
            var placedBounds = StrokeTransformService.ComputeBounds(placed);
            Assert.Equal(500, placedBounds.CenterX, precision: 3);
            Assert.Equal(400, placedBounds.CenterY, precision: 3);

            Assert.True(repo.Delete(created.Id));
            Assert.Empty(repo.ListAll());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonUserPreferencesService_SavesAndRecoversFromCorruption()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"inkflow-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var svc = new JsonUserPreferencesService(tempPath);
            var defaults = svc.Load();
            Assert.Equal(BoardBackground.WarmYellow, defaults.WhiteboardBackground);

            var custom = defaults with
            {
                WhiteboardBackground = BoardBackground.SoftMint,
                WhiteboardPaperPattern = BoardPaperPattern.Grid,
                EraserDiameterDip = 52.0,
                ShapeAlignmentEnabled = true,
                LaserColorHex = "#FF22C55E",
                LaserHoldSeconds = 2.0,
                LaserThickness = 12.0
            };
            svc.Save(custom);

            var loaded = svc.Load();
            Assert.Equal(BoardBackground.SoftMint, loaded.WhiteboardBackground);
            Assert.Equal(BoardPaperPattern.Grid, loaded.WhiteboardPaperPattern);
            Assert.Equal(52.0, loaded.EraserDiameterDip);
            Assert.True(loaded.ShapeAlignmentEnabled);
            Assert.Equal("#FF22C55E", loaded.LaserColorHex);
            Assert.Equal(2.0, loaded.LaserHoldSeconds, precision: 3);
            Assert.Equal(12.0, loaded.LaserThickness, precision: 3);

            File.WriteAllText(tempPath, "{ broken json");
            Assert.Equal(BoardBackground.WarmYellow, svc.Load().WhiteboardBackground);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    [Fact]
    public void BoardSession_PaperPatternUndoAndDeletePage_WorksSafely()
    {
        var session = new BoardSessionService();
        session.SetCurrentPagePaperPattern(BoardPaperPattern.Grid);
        Assert.Equal(BoardPaperPattern.Grid, session.CurrentPage.PaperPattern);
        Assert.True(session.Undo());
        Assert.Equal(BoardPaperPattern.None, session.CurrentPage.PaperPattern);

        session.AddPage(BoardBackground.WarmYellow, BoardPaperPattern.Coordinate);
        Assert.Equal(2, session.PageCount);
        Assert.Equal(1, session.CurrentPageIndex);

        var serializer = new JsonDocumentSerializer();
        var roundTripped = serializer.Deserialize(serializer.Serialize(session.Document));
        Assert.Equal(BoardPaperPattern.Coordinate, roundTripped.Pages[1].PaperPattern);

        Assert.True(session.DeletePage(1));
        Assert.Equal(1, session.PageCount);
        Assert.Equal(0, session.CurrentPageIndex);
    }
}
