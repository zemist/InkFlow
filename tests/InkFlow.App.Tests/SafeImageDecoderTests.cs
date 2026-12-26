using System.IO;
using InkFlow.App.Controls;
using InkFlow.App.Tests.TestHelpers;

namespace InkFlow.App.Tests;

public class SafeImageDecoderTests
{
    [Theory]
    [InlineData((ushort)1, false)]
    [InlineData((ushort)3, false)]
    [InlineData((ushort)6, true)]
    [InlineData((ushort)8, true)]
    public void ExifOrientation_DecodeAndEncode_ProduceUprightDimensionsAndPreservedAspectRatio(
        ushort orientation,
        bool swapsAxes)
    {
        const int rawWidth = 480;
        const int rawHeight = 240;
        var jpegBytes = SyntheticImageFactory.CreateJpegWithExifOrientation(rawWidth, rawHeight, orientation);

        var expectedWidth = swapsAxes ? rawHeight : rawWidth;
        var expectedHeight = swapsAxes ? rawWidth : rawHeight;

        var display = SafeImageDecoder.DecodeForDisplay(jpegBytes);
        Assert.True(display.IsFrozen);
        Assert.Equal(expectedWidth, display.PixelWidth);
        Assert.Equal(expectedHeight, display.PixelHeight);

        const int thumbMaxEdge = 260;
        var thumb = SafeImageDecoder.DecodeThumbnail(jpegBytes, thumbMaxEdge);
        Assert.True(thumb.IsFrozen);
        Assert.True(Math.Max(thumb.PixelWidth, thumb.PixelHeight) <= thumbMaxEdge);
        Assert.Equal(swapsAxes, thumb.PixelHeight > thumb.PixelWidth);
        Assert.InRange(
            Math.Max(thumb.PixelWidth, thumb.PixelHeight) / (double)Math.Min(thumb.PixelWidth, thumb.PixelHeight),
            1.95,
            2.05);

        const int insertMaxEdge = 260;
        var encoded = SafeImageDecoder.EncodeForBoardInsert(jpegBytes, maxLongEdgePx: insertMaxEdge);
        Assert.Equal("image/jpeg", encoded.MediaType);
        Assert.True(Math.Max(encoded.PixelWidth, encoded.PixelHeight) <= insertMaxEdge);
        Assert.Equal(swapsAxes, encoded.PixelHeight > encoded.PixelWidth);
        Assert.InRange(
            Math.Max(encoded.PixelWidth, encoded.PixelHeight) / (double)Math.Min(encoded.PixelWidth, encoded.PixelHeight),
            1.95,
            2.05);

        var roundTripped = SafeImageDecoder.DecodeForDisplay(encoded.JpegBytes);
        Assert.Equal(encoded.PixelWidth, roundTripped.PixelWidth);
        Assert.Equal(encoded.PixelHeight, roundTripped.PixelHeight);
    }

    [Theory]
    [InlineData((ushort)1, 3000, 2000)]
    [InlineData((ushort)6, 2000, 3000)]
    public void EncodeForBoardInsert_OversizedImage_ScalesLongEdgeToAtMost3000AsValidJpeg(
        ushort orientation,
        int expectedWidth,
        int expectedHeight)
    {
        var oversizedJpeg = SyntheticImageFactory.CreateJpegWithExifOrientation(3600, 2400, orientation);

        var encoded = SafeImageDecoder.EncodeForBoardInsert(oversizedJpeg);

        Assert.Equal("image/jpeg", encoded.MediaType);
        Assert.Equal(expectedWidth, encoded.PixelWidth);
        Assert.Equal(expectedHeight, encoded.PixelHeight);
        Assert.True(Math.Max(encoded.PixelWidth, encoded.PixelHeight) <= SafeImageDecoder.InsertMaxLongEdgePx);
        Assert.NotEmpty(encoded.JpegBytes);

        var redecoded = SafeImageDecoder.DecodeForDisplay(encoded.JpegBytes);
        Assert.Equal(expectedWidth, redecoded.PixelWidth);
        Assert.Equal(expectedHeight, redecoded.PixelHeight);
    }

    [Fact]
    public void DecodeAndEncode_Exceeding64MillionPixelsInHeader_RejectsWithInvalidDataException()
    {
        // 10000 x 7000 = 70,000,000 > 64,000,000 pixels, header-patched in ~1 KB JPEG
        var oversizedHeaderBytes = SyntheticImageFactory.CreateOversizedHeaderJpeg(10000, 7000);
        Assert.True(oversizedHeaderBytes.Length < 8192);

        Assert.Throws<InvalidDataException>(() => SafeImageDecoder.DecodeForDisplay(oversizedHeaderBytes));
        Assert.Throws<InvalidDataException>(() => SafeImageDecoder.DecodeThumbnail(oversizedHeaderBytes));
        Assert.Throws<InvalidDataException>(() => SafeImageDecoder.EncodeForBoardInsert(oversizedHeaderBytes));
    }

    [Fact]
    public void DecodeAndEncode_EmptyOrExceeding24MiB_RejectsWithInvalidDataException()
    {
        Assert.Throws<InvalidDataException>(() => SafeImageDecoder.DecodeForDisplay([]));
        Assert.Throws<InvalidDataException>(() => SafeImageDecoder.DecodeThumbnail([]));
        Assert.Throws<InvalidDataException>(() => SafeImageDecoder.EncodeForBoardInsert([]));

        var overLimit = new byte[SafeImageDecoder.MaxFileBytes + 1];
        Assert.Throws<InvalidDataException>(() => SafeImageDecoder.DecodeForDisplay(overLimit));
        Assert.Throws<InvalidDataException>(() => SafeImageDecoder.DecodeThumbnail(overLimit));
        Assert.Throws<InvalidDataException>(() => SafeImageDecoder.EncodeForBoardInsert(overLimit));
    }

    [Fact]
    public void DecodeThumbnailAndEncode_NonPositiveMaxEdge_ThrowsArgumentOutOfRangeException()
    {
        var jpeg = SyntheticImageFactory.CreateJpegWithExifOrientation(64, 64, 1);

        Assert.Throws<ArgumentOutOfRangeException>(() => SafeImageDecoder.DecodeThumbnail(jpeg, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SafeImageDecoder.DecodeThumbnail(jpeg, -10));
        Assert.Throws<ArgumentOutOfRangeException>(() => SafeImageDecoder.EncodeForBoardInsert(jpeg, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SafeImageDecoder.EncodeForBoardInsert(jpeg, -5));
    }
}
