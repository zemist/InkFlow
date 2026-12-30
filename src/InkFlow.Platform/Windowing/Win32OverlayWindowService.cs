using System.Runtime.InteropServices;
using InkFlow.Platform.Displays;

namespace InkFlow.Platform.Windowing;

public sealed class Win32OverlayWindowService : IOverlayWindowService
{
    private const int GwlExStyle = -20;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    private static readonly nint HwndTopMost = new(-1);
    private static readonly nint HwndNoTopMost = new(-2);

    public void AttachWindowToDisplay(nint hwnd, DisplayInfo display)
    {
        ValidateWindowHandle(hwnd);
        ArgumentNullException.ThrowIfNull(display);

        const uint flags = SwpNoZOrder | SwpNoActivate | SwpFrameChanged;
        RectPx bounds = display.BoundsPx;

        // Apply twice so mixed-DPI monitor transitions settle at exact target physical pixels.
        _ = SetWindowPos(hwnd, nint.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, flags);
        _ = SetWindowPos(hwnd, nint.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, flags);
    }

    public void MoveFloatingWindow(nint hwnd, double leftDip, double topDip, DisplayInfo display)
    {
        ValidateWindowHandle(hwnd);
        ArgumentNullException.ThrowIfNull(display);

        // Window.Left/Top would translate target coordinates using the previous monitor's DPI.
        // Keep WPF in charge of sizing and repeat the move after WM_DPICHANGED.
        var target = DisplayCoordinateMath.DipBoundsToPhysicalPixels(
            leftDip, topDip, 0, 0, display.SafeScaleFactor);
        const uint flags = SwpNoSize | SwpNoZOrder | SwpNoActivate;
        _ = SetWindowPos(hwnd, 0, target.Left, target.Top, 0, 0, flags);
        _ = SetWindowPos(hwnd, 0, target.Left, target.Top, 0, 0, flags);
    }

    public void SetClickThrough(nint hwnd, bool enabled)
    {
        ValidateWindowHandle(hwnd);

        nint currentStyle = GetWindowLongPtrCompat(hwnd, GwlExStyle);
        nint updatedStyle = OverlayWindowMath.ComputeClickThroughExStyle(currentStyle, enabled);
        _ = SetWindowLongPtrCompat(hwnd, GwlExStyle, updatedStyle);

        _ = SetWindowPos(
            hwnd,
            nint.Zero,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    public void SetTopMost(nint hwnd, bool topMost)
    {
        ValidateWindowHandle(hwnd);

        nint insertAfter = topMost ? HwndTopMost : HwndNoTopMost;

        // Explicitly omit SWP_SHOWWINDOW so updating Z-order never reveals a hidden window.
        _ = SetWindowPos(
            hwnd,
            insertAfter,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    public void HideFromAltTab(nint hwnd, bool hide)
    {
        ValidateWindowHandle(hwnd);

        nint currentStyle = GetWindowLongPtrCompat(hwnd, GwlExStyle);
        nint updatedStyle = OverlayWindowMath.ComputeAltTabExStyle(currentStyle, hide);
        _ = SetWindowLongPtrCompat(hwnd, GwlExStyle, updatedStyle);

        _ = SetWindowPos(
            hwnd,
            nint.Zero,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    public (double LeftDip, double TopDip) ClampFloatingBounds(
        double leftDip,
        double topDip,
        double widthDip,
        double heightDip,
        DisplayInfo display,
        double marginDip = 8.0)
        => OverlayWindowMath.ClampFloatingBounds(leftDip, topDip, widthDip, heightDip, display, marginDip);

    private static void ValidateWindowHandle(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            throw new ArgumentException("Window handle cannot be zero.", nameof(hwnd));
        }
    }

    private static nint GetWindowLongPtrCompat(nint hwnd, int nIndex)
        => nint.Size == 8
            ? GetWindowLongPtrW(hwnd, nIndex)
            : GetWindowLongW(hwnd, nIndex);

    private static nint SetWindowLongPtrCompat(nint hwnd, int nIndex, nint dwNewLong)
        => nint.Size == 8
            ? SetWindowLongPtrW(hwnd, nIndex, dwNewLong)
            : SetWindowLongW(hwnd, nIndex, unchecked((int)dwNewLong));

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLongW(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLongW(nint hWnd, int nIndex, int dwNewLong);
}
