using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InkFlow.Core.Models;

namespace InkFlow.App.Controls;

public sealed class BoardImageLayerControl : Canvas
{
    private readonly Dictionary<Guid, CachedImageVisual> _visualsById = [];
    private IReadOnlyList<BoardImageItem> _images = [];

    public BoardImageLayerControl()
    {
        IsHitTestVisible = false;
        Background = null;
    }

    public void SetImages(IReadOnlyList<BoardImageItem>? images)
    {
        _images = images ?? [];

        if (_images.Count == 0)
        {
            if (Children.Count > 0)
            {
                Children.Clear();
            }

            _visualsById.Clear();
            return;
        }

        var activeIds = new HashSet<Guid>(_images.Count);
        foreach (var item in _images)
        {
            activeIds.Add(item.Id);
        }

        var staleIds = _visualsById.Keys.Where(id => !activeIds.Contains(id)).ToList();
        foreach (var staleId in staleIds)
        {
            if (_visualsById.Remove(staleId, out var staleVisual))
            {
                Children.Remove(staleVisual.Control);
            }
        }

        for (var i = 0; i < _images.Count; i++)
        {
            var item = _images[i];
            var visual = GetOrCreateVisual(item);
            ApplyLayout(visual, item.CenterX, item.CenterY, item.Width, item.Height, item.RotationDegrees);

            if (Children.Count <= i || !ReferenceEquals(Children[i], visual.Control))
            {
                Children.Remove(visual.Control);
                if (i < Children.Count)
                {
                    Children.Insert(i, visual.Control);
                }
                else
                {
                    Children.Add(visual.Control);
                }
            }
        }
    }

    public void PreviewImageTransform(
        Guid imageId,
        double centerX,
        double centerY,
        double width,
        double height,
        double rotationDegrees)
    {
        if (!_visualsById.TryGetValue(imageId, out var visual))
        {
            return;
        }

        ApplyLayout(visual, centerX, centerY, width, height, rotationDegrees);
    }

    public BoardImageItem? HitTest(Point canvasPoint)
    {
        for (var i = _images.Count - 1; i >= 0; i--)
        {
            var item = _images[i];
            var dx = canvasPoint.X - item.CenterX;
            var dy = canvasPoint.Y - item.CenterY;
            var rad = -item.RotationDegrees * Math.PI / 180.0;
            var cos = Math.Cos(rad);
            var sin = Math.Sin(rad);
            var localX = dx * cos - dy * sin;
            var localY = dx * sin + dy * cos;

            if (Math.Abs(localX) <= item.Width * 0.5 &&
                Math.Abs(localY) <= item.Height * 0.5)
            {
                return item;
            }
        }

        return null;
    }

    public static (double CenterX, double CenterY, double Width, double Height) ComputeRotatedResize(
        BoardImageItem original,
        Point pointerCanvas,
        string handleTag)
    {
        ArgumentNullException.ThrowIfNull(original);

        var hx = handleTag is "TR" or "BR" ? 1.0 : -1.0;
        var hy = handleTag is "BL" or "BR" ? 1.0 : -1.0;

        var ax = -hx * original.Width * 0.5;
        var ay = -hy * original.Height * 0.5;

        var negRad = -original.RotationDegrees * Math.PI / 180.0;
        var negCos = Math.Cos(negRad);
        var negSin = Math.Sin(negRad);
        var dx = pointerCanvas.X - original.CenterX;
        var dy = pointerCanvas.Y - original.CenterY;
        var px = dx * negCos - dy * negSin;
        var py = dx * negSin + dy * negCos;

        var newW = Math.Clamp(hx * (px - ax), 24.0, 12000.0);
        var newH = Math.Clamp(hy * (py - ay), 24.0, 12000.0);

        var lcx = ax + hx * newW * 0.5;
        var lcy = ay + hy * newH * 0.5;

        var posRad = original.RotationDegrees * Math.PI / 180.0;
        var posCos = Math.Cos(posRad);
        var posSin = Math.Sin(posRad);
        var newCx = original.CenterX + lcx * posCos - lcy * posSin;
        var newCy = original.CenterY + lcx * posSin + lcy * posCos;

        return (newCx, newCy, newW, newH);
    }

    private CachedImageVisual GetOrCreateVisual(BoardImageItem item)
    {
        if (_visualsById.TryGetValue(item.Id, out var existing))
        {
            if (!ReferenceEquals(existing.BytesRef, item.ImageBytes))
            {
                existing.Control.Source = TryDecodeBitmap(item.ImageBytes);
                existing.BytesRef = item.ImageBytes;
            }

            return existing;
        }

        var rotateTransform = new RotateTransform(item.RotationDegrees);
        var imageControl = new Image
        {
            Source = TryDecodeBitmap(item.ImageBytes),
            Stretch = Stretch.Fill,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = rotateTransform,
            IsHitTestVisible = false,
            SnapsToDevicePixels = false
        };
        RenderOptions.SetBitmapScalingMode(imageControl, BitmapScalingMode.HighQuality);

        var created = new CachedImageVisual(imageControl, rotateTransform, item.ImageBytes);
        _visualsById[item.Id] = created;
        return created;
    }

    private static void ApplyLayout(
        CachedImageVisual visual,
        double centerX,
        double centerY,
        double width,
        double height,
        double rotationDegrees)
    {
        SetLeft(visual.Control, centerX - width * 0.5);
        SetTop(visual.Control, centerY - height * 0.5);
        visual.Control.Width = width;
        visual.Control.Height = height;
        visual.RotateTransform.Angle = rotationDegrees;
    }

    private static BitmapSource? TryDecodeBitmap(byte[] bytes)
    {
        try
        {
            return SafeImageDecoder.DecodeForDisplay(bytes);
        }
        catch
        {
            return null;
        }
    }

    private sealed class CachedImageVisual(
        Image control,
        RotateTransform rotateTransform,
        byte[] bytesRef)
    {
        public Image Control { get; } = control;
        public RotateTransform RotateTransform { get; } = rotateTransform;
        public byte[] BytesRef { get; set; } = bytesRef;
    }
}
