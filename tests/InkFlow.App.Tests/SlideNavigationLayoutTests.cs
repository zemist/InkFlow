using System.Windows;
using System.Windows.Controls;
using InkFlow.App.Tests.TestHelpers;
using InkFlow.App.Views;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Windowing;

namespace InkFlow.App.Tests;

public class SlideNavigationLayoutTests
{
    private static readonly DisplayInfo External = new("screen-2", "Whiteboard",
        new RectPx(-2560, -180, 2560, 1440), new RectPx(-2560, -180, 2560, 1380), 1.5, false);

    [Fact]
    public void NavigationButtonsRequestOneStepWithoutKeyboardFocusAndAreStackedVertically()
    {
        StaThreadRunner.Run(() =>
        {
            var window = new SlideNavigationWindow(new Win32OverlayWindowService());
            try
            {
                var steps = new List<bool>();
                window.StepRequested += (_, forward) => steps.Add(forward);
                Assert.False(window.ShowActivated);
                Assert.Equal(SlideNavigationLayout.WidthDip, window.Width);
                Assert.Equal(SlideNavigationLayout.HeightDip, window.Height);
                Assert.True(window.Height > window.Width);

                var prev = Assert.IsType<Button>(window.FindName("PreviousButton"));
                var next = Assert.IsType<Button>(window.FindName("NextButton"));
                Assert.Equal(0, Grid.GetRow(prev));
                Assert.Equal(2, Grid.GetRow(next));

                foreach (var button in new[] { prev, next })
                {
                    Assert.False(button.Focusable);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }

                Assert.Equal([false, true], steps);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void DefaultControlIsVerticalAtRightMiddleOfTheSlideDisplay()
    {
        var layout = new SlideNavigationLayout(External);
        var bounds = layout.Bounds(null);
        var work = External.WorkAreaPx;

        Assert.Equal(96, bounds.Width);
        Assert.Equal(264, bounds.Height);
        Assert.Equal(18, work.Right - bounds.Right);
        double boundsCenterY = bounds.Top + bounds.Height / 2.0;
        double workCenterY = work.Top + work.Height / 2.0;
        Assert.InRange(Math.Abs(boundsCenterY - workCenterY), 0, 1);
    }

    [Fact]
    public void DraggedOffsetsRoundTripAndSurviveResolutionAndDpiChanges()
    {
        var layout = new SlideNavigationLayout(External);
        var position = layout.Position(-1430, 465);
        var initial = layout.Bounds(position);
        Assert.Equal(-1430, initial.Left);
        Assert.Equal(465, initial.Top);

        var primary = new SlideNavigationLayout(new DisplayInfo("screen-1", "Laptop",
            new RectPx(0, 0, 1920, 1080), default, 1, true));
        var restored = primary.Bounds(position);
        Assert.InRange(restored.Left, 12, 1920 - SlideNavigationLayout.WidthDip - 12);
        Assert.InRange(restored.Top, 12, 1080 - SlideNavigationLayout.HeightDip - 12);
    }

    [Fact]
    public void DragClampsToTheScreenAndInvalidPositionsRevertToRightMiddleDefault()
    {
        var layout = new SlideNavigationLayout(External);
        var clamped = layout.Bounds(layout.Position(9000, -9000));
        Assert.Equal(External.WorkAreaPx.Right - 18, clamped.Right);
        Assert.Equal(External.WorkAreaPx.Top + 18, clamped.Top);
        Assert.Equal(layout.Bounds(null), layout.Bounds(new SlideNavigationPosition(0.3, double.NaN)));
        Assert.Equal(layout.Bounds(null), layout.Bounds(new SlideNavigationPosition(-1, 0)));
    }
}
