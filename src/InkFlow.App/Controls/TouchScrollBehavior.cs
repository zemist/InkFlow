using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace InkFlow.App.Controls;

/// <summary>
/// Enables reliable finger, stylus, and mouse-emulated touch vertical scrolling on WPF
/// <see cref="ScrollViewer"/> controls (including inside <see cref="Popup"/> menus with buttons).
/// </summary>
public static class TouchScrollBehavior
{
    public const double DragThresholdDip = 8.0;

    public static readonly DependencyProperty EnableTouchDragProperty =
        DependencyProperty.RegisterAttached(
            "EnableTouchDrag",
            typeof(bool),
            typeof(TouchScrollBehavior),
            new PropertyMetadata(false, OnEnableTouchDragChanged));

    private static readonly DependencyProperty DragStateProperty =
        DependencyProperty.RegisterAttached(
            "DragState",
            typeof(DragScrollState),
            typeof(TouchScrollBehavior),
            new PropertyMetadata(null));

    public static bool GetEnableTouchDrag(DependencyObject obj) => (bool)obj.GetValue(EnableTouchDragProperty);
    public static void SetEnableTouchDrag(DependencyObject obj, bool value) => obj.SetValue(EnableTouchDragProperty, value);

    private static void OnEnableTouchDragChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer scrollViewer)
        {
            return;
        }

        if (e.NewValue is true)
        {
            scrollViewer.PanningMode = PanningMode.VerticalOnly;
            scrollViewer.PanningDeceleration = 0.001;
            scrollViewer.PanningRatio = 1.0;
            scrollViewer.CanContentScroll = false;

            scrollViewer.SetValue(DragStateProperty, new DragScrollState());
            scrollViewer.ManipulationBoundaryFeedback += OnManipulationBoundaryFeedback;
            scrollViewer.ManipulationDelta += OnManipulationDelta;
            scrollViewer.ManipulationCompleted += OnManipulationCompleted;
            scrollViewer.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            scrollViewer.PreviewMouseMove += OnPreviewMouseMove;
            scrollViewer.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
            scrollViewer.IsVisibleChanged += OnIsVisibleChanged;
        }
        else
        {
            scrollViewer.ManipulationBoundaryFeedback -= OnManipulationBoundaryFeedback;
            scrollViewer.ManipulationDelta -= OnManipulationDelta;
            scrollViewer.ManipulationCompleted -= OnManipulationCompleted;
            scrollViewer.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
            scrollViewer.PreviewMouseMove -= OnPreviewMouseMove;
            scrollViewer.PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
            scrollViewer.IsVisibleChanged -= OnIsVisibleChanged;
            scrollViewer.ClearValue(DragStateProperty);
        }
    }

    private static DragScrollState GetState(ScrollViewer scrollViewer)
    {
        if (scrollViewer.GetValue(DragStateProperty) is DragScrollState state)
        {
            return state;
        }

        state = new DragScrollState();
        scrollViewer.SetValue(DragStateProperty, state);
        return state;
    }

    private static void OnManipulationBoundaryFeedback(object? sender, ManipulationBoundaryFeedbackEventArgs e)
    {
        // Prevent the outer Popup or Window from bouncing when hitting top/bottom scroll limits.
        e.Handled = true;
    }

    private static void OnManipulationDelta(object? sender, ManipulationDeltaEventArgs e)
    {
        if (sender is ScrollViewer scrollViewer && Math.Abs(e.DeltaManipulation.Translation.Y) > 0.01)
        {
            var state = GetState(scrollViewer);
            state.IsNativeManipulationActive = true;
            state.ResetPointerDrag();
        }
    }

    private static void OnManipulationCompleted(object? sender, ManipulationCompletedEventArgs e)
    {
        if (sender is ScrollViewer scrollViewer)
        {
            GetState(scrollViewer).IsNativeManipulationActive = false;
        }
    }

    private static void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is ScrollViewer scrollViewer && e.NewValue is false)
        {
            var state = GetState(scrollViewer);
            state.IsNativeManipulationActive = false;
            state.ResetPointerDrag();
        }
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ScrollViewer scrollViewer)
        {
            return;
        }

        var state = GetState(scrollViewer);
        state.ResetPointerDrag();
        if (e.StylusDevice is null)
        {
            state.IsNativeManipulationActive = false;
        }

        if (state.IsNativeManipulationActive || scrollViewer.ScrollableHeight <= 0.5)
        {
            return;
        }

        if (IsInteractiveDragExcluded(e.OriginalSource as DependencyObject, scrollViewer))
        {
            return;
        }

        state.IsTracking = true;
        state.StartPoint = e.GetPosition(scrollViewer);
        state.StartVerticalOffset = scrollViewer.VerticalOffset;
    }

    private static void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not ScrollViewer scrollViewer)
        {
            return;
        }

        var state = GetState(scrollViewer);
        if (!state.IsTracking || state.IsNativeManipulationActive)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            state.ResetPointerDrag();
            return;
        }

        Point current = e.GetPosition(scrollViewer);
        double deltaY = current.Y - state.StartPoint.Y;
        double deltaX = current.X - state.StartPoint.X;

        if (!state.IsDragging)
        {
            if (Math.Abs(deltaY) < DragThresholdDip || Math.Abs(deltaY) < Math.Abs(deltaX))
            {
                return;
            }

            state.IsDragging = true;

            // Cancel pressed state on any inner Button so scrolling never triggers a click.
            // Never capture mouse on ScrollViewer itself, as changing capture inside Popup(StaysOpen=False) can dismiss it.
            if (Mouse.Captured is ButtonBase capturedButton)
            {
                capturedButton.ReleaseMouseCapture();
            }
        }

        double targetOffset = Math.Clamp(state.StartVerticalOffset - deltaY, 0.0, scrollViewer.ScrollableHeight);
        scrollViewer.ScrollToVerticalOffset(targetOffset);
        e.Handled = true;
    }

    private static void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ScrollViewer scrollViewer)
        {
            return;
        }

        var state = GetState(scrollViewer);
        bool wasDragging = state.IsDragging;
        state.ResetPointerDrag();

        if (wasDragging)
        {
            e.Handled = true;
        }
    }

    public static bool IsInteractiveDragExcluded(DependencyObject? source, DependencyObject stopAt)
    {
        DependencyObject? current = source;
        while (current is not null && !ReferenceEquals(current, stopAt))
        {
            if (current is Slider or ScrollBar or Thumb or TextBoxBase)
            {
                return true;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private sealed class DragScrollState
    {
        public bool IsNativeManipulationActive { get; set; }
        public bool IsTracking { get; set; }
        public bool IsDragging { get; set; }
        public Point StartPoint { get; set; }
        public double StartVerticalOffset { get; set; }

        public void ResetPointerDrag()
        {
            IsTracking = false;
            IsDragging = false;
        }
    }
}
