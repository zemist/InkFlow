using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using InkFlow.App.Controls;
using InkFlow.App.Tests.TestHelpers;
using InkFlow.App.Views;
using InkFlow.Platform.Windowing;
using static InkFlow.App.Tests.TestHelpers.PresentationFixture;

namespace InkFlow.App.Tests;

public sealed class TouchScrollBehaviorTests
{
    [Fact]
    public void EnableTouchDrag_ConfiguresVerticalPanningAndExcludesInteractiveTrackControls()
    {
        StaThreadRunner.Run(() =>
        {
            var slider = new Slider { Minimum = 0, Maximum = 100 };
            var button = new Button { Content = "Item" };
            var scrollBar = new ScrollBar();
            var panel = new StackPanel();
            panel.Children.Add(slider);
            panel.Children.Add(button);
            panel.Children.Add(scrollBar);

            var scrollViewer = new ScrollViewer { Content = panel };
            TouchScrollBehavior.SetEnableTouchDrag(scrollViewer, true);

            Assert.Equal(PanningMode.VerticalOnly, scrollViewer.PanningMode);
            Assert.False(scrollViewer.CanContentScroll);
            Assert.True(TouchScrollBehavior.IsInteractiveDragExcluded(slider, scrollViewer));
            Assert.True(TouchScrollBehavior.IsInteractiveDragExcluded(scrollBar, scrollViewer));
            Assert.False(TouchScrollBehavior.IsInteractiveDragExcluded(button, scrollViewer));
        });
    }

    [Fact]
    public void MoreMenuScrollViewer_HasTouchDragAndVerticalPanningEnabled()
    {
        StaThreadRunner.Run(() =>
        {
            var toolbar = new FloatingToolbarWindow(CreateViewModel(), new Win32OverlayWindowService());
            try
            {
                var scrollViewer = Assert.IsType<ScrollViewer>(toolbar.FindName("MoreMenuScrollViewer"));
                Assert.True(TouchScrollBehavior.GetEnableTouchDrag(scrollViewer));
                Assert.Equal(PanningMode.VerticalOnly, scrollViewer.PanningMode);
                Assert.False(scrollViewer.CanContentScroll);
            }
            finally
            {
                toolbar.Close();
            }
        });
    }
}
