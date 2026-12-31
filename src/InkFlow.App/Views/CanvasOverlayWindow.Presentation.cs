using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;

namespace InkFlow.App.Views;

public partial class CanvasOverlayWindow
{
    private int _wheelRemainder;

    [DllImport("user32.dll")]
    private static extern nint GetMessageExtraInfo();

    private bool IsPresentationMouse(MouseEventArgs e)
    {
        if (!_viewModel.IsPresentationCanvas || _viewModel.IsClickThroughActive || e.StylusDevice is not null)
        {
            return false;
        }

        // Some drivers promote pen/touch to a mouse message before WPF sees the stylus.
        // Windows tags both types with MI_WP_SIGNATURE in the high 24 bits.
        return (GetMessageExtraInfo().ToInt64() & 0xFFFFFF00L) != 0xFF515700L;
    }

    // Only the ink surface handles remote input. Selection handles, buttons and other
    // windows retain their normal mouse behavior, including in presenter view.
    private bool TryStepPresentation(MouseButtonEventArgs e)
    {
        if (!IsPresentationMouse(e))
        {
            return false;
        }

        e.Handled = true;
        _wheelRemainder = 0;
        _viewModel.RequestSlideStep(e.ChangedButton == MouseButton.Left);
        return true;
    }

    private void OnCanvasPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        => TryStepPresentation(e);

    private void OnCanvasPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!IsPresentationMouse(e) || e.Delta == 0)
        {
            return;
        }

        e.Handled = true;
        // Accumulate high-resolution wheels, but never queue multiple steps from
        // one accelerated message or carry a partial detent across a reversal.
        if (Math.Sign(e.Delta) != Math.Sign(_wheelRemainder))
        {
            _wheelRemainder = 0;
        }

        _wheelRemainder += e.Delta;
        if (Math.Abs(_wheelRemainder) >= Mouse.MouseWheelDeltaForOneLine)
        {
            _wheelRemainder %= Mouse.MouseWheelDeltaForOneLine;
            _viewModel.RequestSlideStep(e.Delta < 0);
        }
    }

    private void OnPresentationPageChanging(object? sender, EventArgs e)
    {
        // Lost capture commits InkCanvas's in-flight stroke. Do it while ActiveSession
        // still targets the outgoing page, before the next page replaces the strokes.
        if (MainInkCanvas.IsStylusCaptured)
        {
            MainInkCanvas.ReleaseStylusCapture();
        }

        if (MainInkCanvas.IsMouseCaptured || SelectionFrameHost.IsMouseCaptureWithin)
        {
            Mouse.Capture(null);
        }

        FlushPendingEraserCommit();
        _isPalmEraseOverride = false;
        _activePalmTouchId = null;
        EraserCircleIndicator.Visibility = Visibility.Collapsed;
        _wheelRemainder = 0;
        LaserOverlay.ClearAll();

        _isPanning = false;
        _isDrawingShape = false;
        _latestPreviewStrokes = null;
        ShapePreviewInkCanvas.Strokes.Clear();
        CircleCenterIndicator.Visibility = Visibility.Collapsed;

        _isLassoSelecting = false;
        _lassoPoints.Clear();
        LassoSelectionFill.Visibility = Visibility.Collapsed;
        LassoSelectionPath.Visibility = Visibility.Collapsed;
        _isDraggingSelection = false;
        _isRotatingSelection = false;
        _activeResizeHandle = null;
        _selectionOriginalSelected = null;
        if (_strokeSync.HasUncommittedPreview)
        {
            _strokeSync.Reconcile(_viewModel.ActiveSession.CurrentPage);
        }

        ClearSelectionVisual();
    }
}
