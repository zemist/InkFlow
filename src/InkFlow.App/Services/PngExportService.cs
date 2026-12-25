using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InkFlow.App.Services;

public interface IPngExportService
{
    void ExportElementToPng(FrameworkElement element, string filePath, double scaleFactor = 1.0);
}

public sealed class WpfPngExportService : IPngExportService
{
    public void ExportElementToPng(FrameworkElement element, string filePath, double scaleFactor = 1.0)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var safeScale = scaleFactor > 0.1 ? scaleFactor : 1.0;
        var dpi = 96.0 * safeScale;
        var widthDip = Math.Max(1.0, element.ActualWidth);
        var heightDip = Math.Max(1.0, element.ActualHeight);
        var pixelWidth = Math.Max(1, (int)Math.Round(widthDip * safeScale));
        var pixelHeight = Math.Max(1, (int)Math.Round(heightDip * safeScale));

        var rtb = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi, dpi, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var brush = new VisualBrush(element)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top
            };
            context.DrawRectangle(brush, null, new Rect(0, 0, widthDip, heightDip));
        }

        rtb.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));

        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }
}
