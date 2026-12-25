using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace InkFlow.App.Controls;

/// <summary>
/// Allows clicking anywhere on a WPF Slider track to jump immediately AND drag smoothly
/// in a single continuous mouse or touch gesture.
/// </summary>
public static class SliderBehavior
{
    public static readonly DependencyProperty JumpAndDragProperty =
        DependencyProperty.RegisterAttached(
            "JumpAndDrag",
            typeof(bool),
            typeof(SliderBehavior),
            new PropertyMetadata(false, OnJumpAndDragChanged));

    public static bool GetJumpAndDrag(DependencyObject obj) => (bool)obj.GetValue(JumpAndDragProperty);
    public static void SetJumpAndDrag(DependencyObject obj, bool value) => obj.SetValue(JumpAndDragProperty, value);

    private static void OnJumpAndDragChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider)
        {
            return;
        }

        if (e.NewValue is true)
        {
            slider.IsMoveToPointEnabled = true;
            slider.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            slider.PreviewMouseMove += OnPreviewMouseMove;
            slider.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
            slider.LostMouseCapture += OnLostMouseCapture;
        }
        else
        {
            slider.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
            slider.PreviewMouseMove -= OnPreviewMouseMove;
            slider.PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
            slider.LostMouseCapture -= OnLostMouseCapture;
        }
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsEnabled)
        {
            return;
        }

        UpdateValueFromPointer(slider, e.GetPosition(slider));
        slider.CaptureMouse();
        e.Handled = true;
    }

    private static void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsMouseCaptured)
        {
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            UpdateValueFromPointer(slider, e.GetPosition(slider));
            e.Handled = true;
        }
        else
        {
            slider.ReleaseMouseCapture();
        }
    }

    private static void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsMouseCaptured)
        {
            return;
        }

        UpdateValueFromPointer(slider, e.GetPosition(slider));
        slider.ReleaseMouseCapture();
        e.Handled = true;
    }

    private static void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        // No extra state to clear; value is already committed live.
    }

    private static void UpdateValueFromPointer(Slider slider, Point pos)
    {
        const double thumbEdgePad = 6.0;
        double usableWidth = Math.Max(1.0, slider.ActualWidth - thumbEdgePad * 2);
        double ratio = Math.Clamp((pos.X - thumbEdgePad) / usableWidth, 0.0, 1.0);
        double raw = slider.Minimum + ratio * (slider.Maximum - slider.Minimum);

        if (slider.IsSnapToTickEnabled && slider.TickFrequency > 0)
        {
            raw = slider.Minimum + Math.Round((raw - slider.Minimum) / slider.TickFrequency) * slider.TickFrequency;
        }

        slider.Value = Math.Clamp(raw, slider.Minimum, slider.Maximum);
    }
}
