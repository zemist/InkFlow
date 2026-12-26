using System.Windows;
using InkFlow.App.Controls;
using InkFlow.App.Tests.TestHelpers;
using InkFlow.Core.Models;

namespace InkFlow.App.Tests;

public class BoardImageLayerMathTests
{
    public static IEnumerable<object[]> AngleAndHandleCases()
    {
        double[] angles = [0.0, 45.0, 90.0, -30.0];
        string[] handles = ["TL", "TR", "BL", "BR"];

        foreach (var angle in angles)
        {
            foreach (var handle in handles)
            {
                yield return [angle, handle];
            }
        }
    }

    [Theory]
    [MemberData(nameof(AngleAndHandleCases))]
    public void ComputeRotatedResize_EnlargeAndShrink_KeepsOppositeCornerAnchored(
        double rotationDegrees,
        string handleTag)
    {
        var original = new BoardImageItem(
            Guid.NewGuid(),
            "image/jpeg",
            [1, 2, 3],
            CenterX: 500.0,
            CenterY: 320.0,
            Width: 240.0,
            Height: 160.0,
            RotationDegrees: rotationDegrees);

        var (hx, hy) = GetHandleSigns(handleTag);
        var originalAnchor = LocalToCanvas(
            original.CenterX,
            original.CenterY,
            original.RotationDegrees,
            -hx * original.Width * 0.5,
            -hy * original.Height * 0.5);

        // Enlarge along dragged handle direction in rotated local space
        var enlargePointer = LocalToCanvas(
            original.CenterX,
            original.CenterY,
            original.RotationDegrees,
            hx * (original.Width * 0.5 + 90.0),
            hy * (original.Height * 0.5 + 50.0));

        var enlarged = BoardImageLayerControl.ComputeRotatedResize(original, enlargePointer, handleTag);
        Assert.Equal(original.Width + 90.0, enlarged.Width, precision: 6);
        Assert.Equal(original.Height + 50.0, enlarged.Height, precision: 6);

        var enlargedAnchor = LocalToCanvas(
            enlarged.CenterX,
            enlarged.CenterY,
            original.RotationDegrees,
            -hx * enlarged.Width * 0.5,
            -hy * enlarged.Height * 0.5);

        Assert.Equal(originalAnchor.X, enlargedAnchor.X, precision: 6);
        Assert.Equal(originalAnchor.Y, enlargedAnchor.Y, precision: 6);

        // Shrink past minimum (clamped to 24.0) while still anchoring opposite corner
        var collapsePointer = LocalToCanvas(
            original.CenterX,
            original.CenterY,
            original.RotationDegrees,
            -hx * (original.Width * 0.5 + 40.0),
            -hy * (original.Height * 0.5 + 40.0));

        var collapsed = BoardImageLayerControl.ComputeRotatedResize(original, collapsePointer, handleTag);
        Assert.Equal(24.0, collapsed.Width, precision: 6);
        Assert.Equal(24.0, collapsed.Height, precision: 6);

        var collapsedAnchor = LocalToCanvas(
            collapsed.CenterX,
            collapsed.CenterY,
            original.RotationDegrees,
            -hx * collapsed.Width * 0.5,
            -hy * collapsed.Height * 0.5);

        Assert.Equal(originalAnchor.X, collapsedAnchor.X, precision: 6);
        Assert.Equal(originalAnchor.Y, collapsedAnchor.Y, precision: 6);
    }

    [Fact]
    public void HitTest_OnStaThread_SelectsTopmostOverlappingRotatedImageAndRespectsRotation()
    {
        var jpeg = SyntheticImageFactory.CreateJpegWithExifOrientation(40, 20, 1);

        // Bottom image: centered at (200, 200), 200x60, rotated 45 degrees.
        // Top image: centered at (240, 200), 180x60, rotated -30 degrees (overlaps bottom near (220, 200)).
        var bottom = new BoardImageItem(
            Guid.NewGuid(),
            "image/jpeg",
            jpeg,
            CenterX: 200.0,
            CenterY: 200.0,
            Width: 200.0,
            Height: 60.0,
            RotationDegrees: 45.0);

        var top = new BoardImageItem(
            Guid.NewGuid(),
            "image/jpeg",
            jpeg,
            CenterX: 240.0,
            CenterY: 200.0,
            Width: 180.0,
            Height: 60.0,
            RotationDegrees: -30.0);

        StaThreadRunner.Run(() =>
        {
            var layer = new BoardImageLayerControl();
            layer.SetImages([bottom, top]);

            // Overlap point: (215, 205) is inside both rotated boxes -> top wins
            var hitOverlap = layer.HitTest(new Point(215.0, 205.0));
            Assert.NotNull(hitOverlap);
            Assert.Equal(top.Id, hitOverlap.Id);

            // Point along bottom's 45-degree major axis outside top: (145, 145)
            // Relative to bottom (200,200): (-55, -55) -> rotated -45 deg => local (-77.78, 0), inside [-100..100]x[-30..30]
            var hitBottomOnly = layer.HitTest(new Point(145.0, 145.0));
            Assert.NotNull(hitBottomOnly);
            Assert.Equal(bottom.Id, hitBottomOnly.Id);

            // Point inside bottom's unrotated AABB corner, but outside its 45-degree rotated rectangle: (265, 145)
            // Relative to bottom (200,200): (+65, -55) -> rotated -45 deg => local (7.07, -84.85), |localY| > 30
            Assert.Null(layer.HitTest(new Point(265.0, 145.0)));

            // Point far outside both
            Assert.Null(layer.HitTest(new Point(800.0, 800.0)));
        });
    }

    private static (double Hx, double Hy) GetHandleSigns(string handleTag) => handleTag switch
    {
        "TL" => (-1.0, -1.0),
        "TR" => (1.0, -1.0),
        "BL" => (-1.0, 1.0),
        "BR" => (1.0, 1.0),
        _ => throw new ArgumentOutOfRangeException(nameof(handleTag))
    };

    private static Point LocalToCanvas(
        double centerX,
        double centerY,
        double rotationDegrees,
        double localX,
        double localY)
    {
        var rad = rotationDegrees * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        return new Point(
            centerX + localX * cos - localY * sin,
            centerY + localX * sin + localY * cos);
    }
}
