namespace InkFlow.Platform.Displays;

public readonly record struct RectPx(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;

    public bool Contains(int x, int y)
        => x >= Left && x < Right && y >= Top && y < Bottom;
}

public sealed record DisplayInfo(
    string Id,
    string FriendlyName,
    RectPx BoundsPx,
    RectPx WorkAreaPx,
    double ScaleFactor,
    bool IsPrimary)
{
    public double SafeScaleFactor => ScaleFactor > 0.1 ? ScaleFactor : 1.0;
    public double WidthDip => BoundsPx.Width / SafeScaleFactor;
    public double HeightDip => BoundsPx.Height / SafeScaleFactor;
}

public interface IDisplayService
{
    IReadOnlyList<DisplayInfo> GetDisplays();
    DisplayInfo GetPrimaryDisplay();
    DisplayInfo? FindById(string id);

    event EventHandler? DisplaysChanged;
}
