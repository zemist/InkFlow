using System.IO;
using System.Windows;
using System.Windows.Controls;
using InkFlow.App.Controls;
using InkFlow.App.Tests.TestHelpers;
using InkFlow.App.Views;
using InkFlow.Core.Models;
using InkFlow.Core.Preferences;
using InkFlow.Platform.Windowing;
using static InkFlow.App.Tests.TestHelpers.PresentationFixture;

namespace InkFlow.App.Tests;

public sealed class TwoFingerPanAndMoreMenuTests
{
    [Fact]
    public void TwoFingerPanTracker_StartsOnSecondFingerTracksCentroidAndCoolsDownUntilAllFingersLift()
    {
        var tracker = new TwoFingerPanTracker();

        // Single finger stays inactive so normal drawing works immediately.
        var down1 = tracker.OnTouchDown(1, new Point(100, 100), canStartPan: true);
        Assert.Equal(TwoFingerPanKind.Inactive, down1.Kind);
        Assert.False(tracker.IsPanningOrCoolingDown);

        // First finger moves slightly before second finger lands; tracker keeps its position fresh.
        var move1Before = tracker.OnTouchMove(1, new Point(110, 100));
        Assert.Equal(TwoFingerPanKind.Inactive, move1Before.Kind);

        // Second finger lands -> starts pan with zero jump.
        var down2 = tracker.OnTouchDown(2, new Point(210, 200), canStartPan: true);
        Assert.Equal(TwoFingerPanKind.Started, down2.Kind);
        Assert.True(tracker.IsPanning);
        Assert.True(tracker.IsPanningOrCoolingDown);

        // Move both fingers by (+40, -20) total: centroid moves by (+40, -20).
        var moveA = tracker.OnTouchMove(1, new Point(150, 80));
        Assert.Equal(TwoFingerPanKind.Active, moveA.Kind);
        Assert.Equal(20, moveA.DeltaX, 4);
        Assert.Equal(-10, moveA.DeltaY, 4);

        var moveB = tracker.OnTouchMove(2, new Point(250, 180));
        Assert.Equal(TwoFingerPanKind.Active, moveB.Kind);
        Assert.Equal(20, moveB.DeltaX, 4);
        Assert.Equal(-10, moveB.DeltaY, 4);

        // First finger lifts -> cools down without jumping or letting the remaining finger draw.
        var up1 = tracker.OnTouchUp(1);
        Assert.Equal(TwoFingerPanKind.CoolingDown, up1.Kind);
        Assert.False(tracker.IsPanning);
        Assert.True(tracker.IsCoolingDown);
        Assert.True(tracker.IsPanningOrCoolingDown);

        // Remaining finger slides slightly before lifting -> still cooling down, zero pan delta.
        var moveWhileCooling = tracker.OnTouchMove(2, new Point(255, 185));
        Assert.Equal(TwoFingerPanKind.CoolingDown, moveWhileCooling.Kind);
        Assert.Equal(0, moveWhileCooling.DeltaX);
        Assert.Equal(0, moveWhileCooling.DeltaY);

        // Last finger lifts -> cleanly ends gesture.
        var up2 = tracker.OnTouchUp(2);
        Assert.Equal(TwoFingerPanKind.Ended, up2.Kind);
        Assert.False(tracker.IsPanningOrCoolingDown);
    }

    [Fact]
    public void TwoFingerPanTracker_DoesNotStartWhenDisabledOrInDesktopMode()
    {
        var tracker = new TwoFingerPanTracker();

        Assert.Equal(TwoFingerPanKind.Inactive, tracker.OnTouchDown(1, new Point(10, 10), canStartPan: false).Kind);
        Assert.Equal(TwoFingerPanKind.Inactive, tracker.OnTouchDown(2, new Point(50, 50), canStartPan: false).Kind);
        Assert.False(tracker.IsPanningOrCoolingDown);

        Assert.Equal(TwoFingerPanKind.Inactive, tracker.OnTouchUp(1).Kind);
        Assert.Equal(TwoFingerPanKind.Inactive, tracker.OnTouchUp(2).Kind);
    }

    [Fact]
    public void GestureAndPanButtonSettings_AreIndependentAndPersisted()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"inkflow-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var service = new JsonUserPreferencesService(tempFile);
            var defaults = service.Load();
            Assert.True(defaults.TwoFingerPanEnabled);
            Assert.True(defaults.ShowPanToolbarButton);

            service.Save(defaults with { TwoFingerPanEnabled = true, ShowPanToolbarButton = false });
            var reloaded = service.Load();
            Assert.True(reloaded.TwoFingerPanEnabled);
            Assert.False(reloaded.ShowPanToolbarButton);

            service.Save(reloaded with { TwoFingerPanEnabled = false, ShowPanToolbarButton = true });
            var reloaded2 = service.Load();
            Assert.False(reloaded2.TwoFingerPanEnabled);
            Assert.True(reloaded2.ShowPanToolbarButton);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void HidingPanToolbarButton_SwitchesAwayFromPanToolWithoutAffectingTwoFingerPan()
    {
        var vm = CreateViewModel();
        vm.CanvasMode = CanvasMode.Whiteboard;
        vm.TwoFingerPanEnabled = true;
        vm.ShowPanToolbarButton = true;
        vm.ActiveTool = ToolKind.Pan;

        vm.ShowPanToolbarButton = false;

        Assert.Equal(ToolKind.Pen, vm.ActiveTool);
        Assert.True(vm.TwoFingerPanEnabled);
        Assert.False(vm.ShowPanToolbarButton);

        vm.TwoFingerPanEnabled = false;
        Assert.False(vm.TwoFingerPanEnabled);
        Assert.False(vm.ShowPanToolbarButton);
    }

    [Fact]
    public void MoreMenu_HasCategorizedSubmenusAndIndependentGestureToggles()
    {
        StaThreadRunner.Run(() =>
        {
            var vm = CreateViewModel();
            var toolbar = new FloatingToolbarWindow(vm, new Win32OverlayWindowService())
            {
                ShowInTaskbar = false,
                Opacity = 0,
                Left = -30000,
                Top = -30000
            };
            var morePopup = Assert.IsType<System.Windows.Controls.Primitives.Popup>(toolbar.FindName("MorePopup"));
            try
            {
                toolbar.Show();
                morePopup.IsOpen = true;

                var rootPanel = Assert.IsType<StackPanel>(toolbar.FindName("MoreRootPanel"));
                var gesturePanel = Assert.IsType<StackPanel>(toolbar.FindName("MoreGesturePanel"));
                var openGestureBtn = Assert.IsType<Button>(toolbar.FindName("MoreOpenGestureButton"));
                var twoFingerToggle = Assert.IsType<CheckBox>(toolbar.FindName("TwoFingerPanToggle"));
                var showPanToggle = Assert.IsType<CheckBox>(toolbar.FindName("ShowPanButtonToggle"));
                var panButton = Assert.IsType<Button>(toolbar.FindName("PanButton"));

                Assert.Equal(Visibility.Visible, rootPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, gesturePanel.Visibility);

                openGestureBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Collapsed, rootPanel.Visibility);
                Assert.Equal(Visibility.Visible, gesturePanel.Visibility);

                Assert.True(twoFingerToggle.IsChecked);
                Assert.True(showPanToggle.IsChecked);
                Assert.Equal(Visibility.Visible, panButton.Visibility);

                showPanToggle.IsChecked = false;
                Assert.False(vm.ShowPanToolbarButton);
                Assert.True(vm.TwoFingerPanEnabled);
                Assert.Equal(Visibility.Collapsed, panButton.Visibility);

                twoFingerToggle.IsChecked = false;
                Assert.False(vm.TwoFingerPanEnabled);
                Assert.False(vm.ShowPanToolbarButton);
            }
            finally
            {
                morePopup.IsOpen = false;
                toolbar.Close();
            }
        });
    }

    [Fact]
    public void ClearPageCommand_ClearsStrokesOnlyAndPreservesBoardImages()
    {
        var vm = CreateViewModel();
        vm.CanvasMode = CanvasMode.Whiteboard;

        var image = new BoardImageItem(
            Guid.NewGuid(),
            "image/jpeg",
            [0xFF, 0xD8, 0xFF, 0xD9],
            500,
            300,
            200,
            150,
            0);
        var stroke = new StrokeData(
            Guid.NewGuid(),
            [new StrokePoint(10, 10), new StrokePoint(50, 50)],
            vm.GetCurrentDrawingStyle());

        vm.ActiveSession.AddImage(image);
        vm.ActiveSession.AddStroke(stroke);

        vm.ClearPageCommand.Execute(null);
        Assert.Empty(vm.ActiveSession.CurrentPage.Strokes);
        var kept = Assert.Single(vm.ActiveSession.CurrentPage.Images);
        Assert.Equal(image.Id, kept.Id);

        // A second click when only images remain must still keep the image untouched.
        vm.ClearPageCommand.Execute(null);
        Assert.Single(vm.ActiveSession.CurrentPage.Images);

        // Image can still be explicitly removed and undone.
        vm.ActiveSession.RemoveImage(image.Id, "删除选中图片");
        Assert.Empty(vm.ActiveSession.CurrentPage.Images);
        Assert.True(vm.ActiveSession.Undo());
        Assert.Single(vm.ActiveSession.CurrentPage.Images);
    }

    [Fact]
    public void TogglePointerPenCommand_TogglesBetweenClickThroughAndPenIncludingDuringWpsPresentation()
    {
        var vm = CreateViewModel();

        // Default startup is DesktopAnnotation + Pointer (click-through)
        Assert.True(vm.IsClickThroughActive);

        vm.TogglePointerPenCommand.Execute(null);
        Assert.Equal(CanvasMode.DesktopAnnotation, vm.CanvasMode);
        Assert.Equal(ToolKind.Pen, vm.ActiveTool);
        Assert.False(vm.IsClickThroughActive);

        vm.TogglePointerPenCommand.Execute(null);
        Assert.Equal(CanvasMode.DesktopAnnotation, vm.CanvasMode);
        Assert.Equal(ToolKind.Pointer, vm.ActiveTool);
        Assert.True(vm.IsClickThroughActive);

        // From Whiteboard mode, toggling switches directly to desktop click-through so teacher can click video/desktop.
        vm.CanvasMode = CanvasMode.Whiteboard;
        Assert.False(vm.IsClickThroughActive);
        vm.TogglePointerPenCommand.Execute(null);
        Assert.Equal(CanvasMode.DesktopAnnotation, vm.CanvasMode);
        Assert.Equal(ToolKind.Pointer, vm.ActiveTool);
        Assert.True(vm.IsClickThroughActive);

        // During WPS slideshow presentation, toggling Pointer <-> Pen keeps presentation session intact.
        vm.UpdatePresentation(Slide(1));
        Assert.True(vm.IsPresentationCanvas);
        Assert.Equal(ToolKind.Pen, vm.ActiveTool);

        vm.TogglePointerPenCommand.Execute(null);
        Assert.True(vm.IsPresentationCanvas);
        Assert.True(vm.IsClickThroughActive);
        Assert.Equal(ToolKind.Pointer, vm.ActiveTool);

        vm.TogglePointerPenCommand.Execute(null);
        Assert.True(vm.IsPresentationCanvas);
        Assert.False(vm.IsClickThroughActive);
        Assert.Equal(ToolKind.Pen, vm.ActiveTool);
    }
}
