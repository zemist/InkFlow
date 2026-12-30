using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InkFlow.App.Services;
using InkFlow.App.Tests.TestHelpers;
using InkFlow.App.ViewModels;
using InkFlow.App.Views;
using InkFlow.Core.Models;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Touch;
using InkFlow.Platform.Windowing;
using static InkFlow.App.Tests.TestHelpers.PresentationFixture;

namespace InkFlow.App.Tests;

public sealed class PresentationInputTests
{
    [Fact]
    public void MouseRemote_IsScopedToSlideSurface_AndAdvancesOncePerDetent()
    {
        WithCanvas((vm, canvas) =>
        {
            var steps = new List<bool>();
            vm.SlideStepRequested += (_, forward) => steps.Add(forward);

            vm.ActiveTool = ToolKind.Pen;
            Assert.False(Click(canvas, MouseButton.Left));
            vm.UpdatePresentation(Slide());
            Assert.True(Click(canvas, MouseButton.Left));
            Assert.True(Click(canvas, MouseButton.Right));
            Assert.True(Wheel(canvas, -60));
            Assert.Equal([true, false], steps);
            Assert.True(Wheel(canvas, -60));
            Assert.True(Wheel(canvas, 120));
            Assert.Equal([true, false, true, false], steps);
            Assert.Empty(vm.ActiveSession.CurrentPage.Strokes);

            var control = Assert.IsType<Button>(canvas.FindName("SelectionDeleteButton"));
            Click(control, MouseButton.Left);
            vm.ActiveTool = ToolKind.Pointer;
            Assert.False(Click(canvas, MouseButton.Left));
            Assert.False(Wheel(canvas, 120));
            vm.CanvasMode = CanvasMode.Whiteboard;
            Assert.False(Click(canvas, MouseButton.Left));
            Assert.False(Wheel(canvas, -120));
            vm.UpdatePresentation(null);
            Assert.False(Click(canvas, MouseButton.Right));
            Assert.Equal(4, steps.Count);
        });
    }

    [Fact]
    public void SlideChange_FlushesPendingEraseToOutgoingPage()
    {
        WithCanvas((vm, canvas) =>
        {
            vm.UpdatePresentation(Slide());
            vm.ActiveSession.AddStroke(new StrokeData(Guid.NewGuid(), [new StrokePoint(10, 20)],
                vm.GetCurrentDrawingStyle()));
            Assert.Single(canvas.Strokes);
            canvas.Strokes.Clear();
            canvas.RaiseEvent(new RoutedEventArgs(InkCanvas.StrokeErasedEvent));

            vm.UpdatePresentation(Slide(2));
            Assert.False(vm.ActiveSession.Undo());
            vm.UpdatePresentation(Slide());
            Assert.Empty(vm.ActiveSession.CurrentPage.Strokes);
            Assert.True(vm.ActiveSession.Undo());
            Assert.Single(vm.ActiveSession.CurrentPage.Strokes);
        });
    }

    private static void WithCanvas(Action<MainViewModel, InkCanvas> test)
    {
        StaThreadRunner.Run(() =>
        {
            var vm = CreateViewModel();
            var window = new CanvasOverlayWindow(vm, new Win32DisplayService(), new Win32OverlayWindowService(),
                new TouchContactClassifier(), new WpfPngExportService());
            try
            {
                test(vm, Assert.IsType<InkCanvas>(window.FindName("MainInkCanvas")));
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static bool Click(UIElement target, MouseButton button)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button)
            { RoutedEvent = Mouse.PreviewMouseDownEvent };
        target.RaiseEvent(args);
        return args.Handled;
    }

    private static bool Wheel(UIElement target, int delta)
    {
        var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            { RoutedEvent = Mouse.PreviewMouseWheelEvent };
        target.RaiseEvent(args);
        return args.Handled;
    }
}
