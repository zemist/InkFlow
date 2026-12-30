using InkFlow.Platform.Displays;

namespace InkFlow.Platform.Windowing;

public interface IOverlayWindowService
{
    void AttachWindowToDisplay(nint hwnd, DisplayInfo display);
    void MoveFloatingWindow(nint hwnd, double leftDip, double topDip, DisplayInfo display);
    void SetClickThrough(nint hwnd, bool enabled);
    void SetTopMost(nint hwnd, bool topMost);
    void HideFromAltTab(nint hwnd, bool hide);

    (double LeftDip, double TopDip) ClampFloatingBounds(
        double leftDip,
        double topDip,
        double widthDip,
        double heightDip,
        DisplayInfo display,
        double marginDip = 8.0);
}
