using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InkFlow.App.Controls;

public sealed record EncodedBoardImage(
    byte[] JpegBytes,
    string MediaType,
    int PixelWidth,
    int PixelHeight);

public static class SafeImageDecoder
{
    public const int MaxFileBytes = 24 * 1024 * 1024;
    public const long MaxPixelCount = 64_000_000L;
    public const int ThumbnailMaxEdgePx = 260;
    public const int InsertMaxLongEdgePx = 3000;
    public const int InsertJpegQuality = 88;

    public static BitmapSource DecodeThumbnail(byte[] bytes, int maxEdgePx = ThumbnailMaxEdgePx)
    {
        if (maxEdgePx <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEdgePx), "Maximum edge size must be positive.");
        }

        return DecodeInternal(bytes, maxEdgePx);
    }

    public static BitmapSource DecodeForDisplay(byte[] bytes)
    {
        return DecodeInternal(bytes, maxEdgePx: null);
    }

    public static EncodedBoardImage EncodeForBoardInsert(
        byte[] bytes,
        int maxLongEdgePx = InsertMaxLongEdgePx,
        int jpegQuality = InsertJpegQuality)
    {
        if (maxLongEdgePx <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLongEdgePx), "Maximum long edge must be positive.");
        }

        var decoded = DecodeInternal(bytes, maxLongEdgePx);
        var encoder = new JpegBitmapEncoder
        {
            QualityLevel = Math.Clamp(jpegQuality, 1, 100)
        };
        encoder.Frames.Add(BitmapFrame.Create(decoded));

        using var output = new MemoryStream();
        encoder.Save(output);

        return new EncodedBoardImage(
            output.ToArray(),
            "image/jpeg",
            decoded.PixelWidth,
            decoded.PixelHeight);
    }

    private static BitmapSource DecodeInternal(byte[] bytes, int? maxEdgePx)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes.Length == 0 || bytes.Length > MaxFileBytes)
        {
            throw new InvalidDataException($"Image byte length must be between 1 and {MaxFileBytes} bytes.");
        }

        var (rawWidth, rawHeight, rotation) = InspectHeader(bytes);

        using var decodeStream = new MemoryStream(bytes, writable: false);
        var bitmapImage = new BitmapImage();
        bitmapImage.BeginInit();
        bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
        bitmapImage.CreateOptions = BitmapCreateOptions.None;
        bitmapImage.Rotation = rotation;

        if (maxEdgePx.HasValue)
        {
            var cap = Math.Max(1, maxEdgePx.Value);
            if (rawWidth >= rawHeight)
            {
                bitmapImage.DecodePixelWidth = Math.Min(rawWidth, cap);
            }
            else
            {
                bitmapImage.DecodePixelHeight = Math.Min(rawHeight, cap);
            }
        }

        bitmapImage.StreamSource = decodeStream;
        bitmapImage.EndInit();

        BitmapSource result = bitmapImage;
        if (maxEdgePx.HasValue)
        {
            var postLongEdge = Math.Max(result.PixelWidth, result.PixelHeight);
            if (postLongEdge > maxEdgePx.Value && postLongEdge > 0)
            {
                var scale = (double)maxEdgePx.Value / postLongEdge;
                result = new TransformedBitmap(result, new ScaleTransform(scale, scale));
            }
        }

        if (result.CanFreeze)
        {
            result.Freeze();
        }

        return result;
    }

    private static (int RawWidth, int RawHeight, Rotation Rotation) InspectHeader(byte[] bytes)
    {
        using var headerStream = new MemoryStream(bytes, writable: false);
        var frame = BitmapFrame.Create(
            headerStream,
            BitmapCreateOptions.DelayCreation,
            BitmapCacheOption.None);

        var rawWidth = frame.PixelWidth;
        var rawHeight = frame.PixelHeight;

        if (rawWidth <= 0 || rawHeight <= 0)
        {
            throw new InvalidDataException("Image dimensions must be positive.");
        }

        var totalPixels = (long)rawWidth * rawHeight;
        if (totalPixels > MaxPixelCount)
        {
            throw new InvalidDataException($"Image pixel count ({totalPixels}) exceeds the {MaxPixelCount} pixel limit.");
        }

        var orientation = ReadExifOrientation(frame);
        var rotation = orientation switch
        {
            3 => Rotation.Rotate180,
            6 => Rotation.Rotate90,
            8 => Rotation.Rotate270,
            _ => Rotation.Rotate0
        };

        return (rawWidth, rawHeight, rotation);
    }

    private static ushort ReadExifOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata &&
                metadata.ContainsQuery("/app1/ifd/{ushort=274}"))
            {
                var queryValue = metadata.GetQuery("/app1/ifd/{ushort=274}");
                return queryValue switch
                {
                    ushort u => u,
                    short s when s > 0 => (ushort)s,
                    int i when i > 0 => (ushort)i,
                    byte b => b,
                    _ => 1
                };
            }
        }
        catch
        {
            // Ignore malformed or unsupported EXIF metadata blocks and default to upright orientation.
        }

        return 1;
    }
}
