using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InkFlow.App.Tests.TestHelpers;

internal static class SyntheticImageFactory
{
    public static byte[] CreateJpegWithExifOrientation(int rawWidth, int rawHeight, ushort orientation)
    {
        var stride = rawWidth * 4;
        var pixels = new byte[stride * rawHeight];

        for (var y = 0; y < rawHeight; y++)
        {
            for (var x = 0; x < rawWidth; x++)
            {
                var offset = y * stride + x * 4;
                var top = y < rawHeight / 2;
                var left = x < rawWidth / 2;

                // Distinct colors per quadrant (BGRA)
                (byte b, byte g, byte r) = (top, left) switch
                {
                    (true, true) => ((byte)40, (byte)60, (byte)220),
                    (true, false) => ((byte)40, (byte)200, (byte)60),
                    (false, true) => ((byte)220, (byte)80, (byte)40),
                    (false, false) => ((byte)50, (byte)210, (byte)230)
                };

                pixels[offset] = b;
                pixels[offset + 1] = g;
                pixels[offset + 2] = r;
                pixels[offset + 3] = 255;
            }
        }

        var bitmap = BitmapSource.Create(
            rawWidth,
            rawHeight,
            96,
            96,
            PixelFormats.Bgr32,
            null,
            pixels,
            stride);
        bitmap.Freeze();

        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=274}", orientation);

        var encoder = new JpegBitmapEncoder
        {
            QualityLevel = 90
        };
        encoder.Frames.Add(BitmapFrame.Create(bitmap, thumbnail: null, metadata, colorContexts: null));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public static byte[] CreateOversizedHeaderJpeg(ushort fakeWidth, ushort fakeHeight)
    {
        var bytes = CreateJpegWithExifOrientation(16, 16, orientation: 1);

        // Walk JPEG marker segments until SOF0 (0xC0) or SOF2 (0xC2) and patch height/width.
        var i = 0;
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
        {
            throw new InvalidOperationException("Synthetic JPEG did not start with SOI.");
        }

        i = 2;
        while (i + 3 < bytes.Length)
        {
            while (i < bytes.Length && bytes[i] != 0xFF)
            {
                i++;
            }

            while (i < bytes.Length && bytes[i] == 0xFF)
            {
                i++;
            }

            if (i >= bytes.Length)
            {
                break;
            }

            var marker = bytes[i++];
            if (marker == 0x00 || marker == 0xD9 || marker == 0xDA)
            {
                break;
            }

            if (marker is >= 0xD0 and <= 0xD7)
            {
                continue;
            }

            if (i + 1 >= bytes.Length)
            {
                break;
            }

            var segmentLength = (bytes[i] << 8) | bytes[i + 1];
            if (marker is 0xC0 or 0xC2)
            {
                // Segment layout: [lenHi, lenLo, precision, heightHi, heightLo, widthHi, widthLo, ...]
                if (i + 6 >= bytes.Length)
                {
                    throw new InvalidOperationException("Truncated SOF segment.");
                }

                bytes[i + 3] = (byte)(fakeHeight >> 8);
                bytes[i + 4] = (byte)(fakeHeight & 0xFF);
                bytes[i + 5] = (byte)(fakeWidth >> 8);
                bytes[i + 6] = (byte)(fakeWidth & 0xFF);
                return bytes;
            }

            i += segmentLength;
        }

        throw new InvalidOperationException("Could not find SOF marker in synthetic JPEG.");
    }
}
