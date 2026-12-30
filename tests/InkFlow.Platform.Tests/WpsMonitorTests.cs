using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using InkFlow.Platform.Presentations;

namespace InkFlow.Platform.Tests;

public class WpsMonitorTests
{
    private static readonly WpsSlide First = new(438, "deck.pptx", 256, 1, 3, new(0, 0, 1920, 1080));
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData("WPS Presentation Slide Show - [deck.pptx]", true)]
    [InlineData("WPS 幻灯片放映 - [deck.pptx]", true)]
    [InlineData("WPS 演讲者视图 - [deck.pptx]", false)]
    [InlineData("WPS Presenter View Slide Show - [deck.pptx]", false)]
    [InlineData("WPS Presentation Slide Show - [anotherdeck.pptx]", false)]
    [InlineData("WPS 幻灯片放映 - 九班-deck.pptx", false)]
    [InlineData("WPS 幻灯片放映 - deck.pptx - 演讲者视图", false)]
    [InlineData("WPS 幻灯片放映 - deck.pptx", true)]
    [InlineData("deck.pptx - WPS Office", false)]
    public void FallbackMatchesOnlyProjectionOfThisDeck(string title, bool matches) =>
        Assert.Equal(matches, WpsComClient.IsProjectionTitle(title, "deck.pptx"));

    [Fact]
    public async Task MonitorSerializesInputOnSta_DropsStaleCommands_AndWaitsForTrueSlideChange()
    {
        var fake = new FakeClient();
        using var monitor = new WpsMonitor(() => fake);
        var changes = new ConcurrentQueue<WpsSlide?>();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Changed += (_, slide) =>
        {
            changes.Enqueue(slide);
            if (slide is null) ended.TrySetResult();
            else if (slide.PageNumber == 1)
            {
                monitor.Step(slide with { Window = 777 }, true);
                monitor.Step(slide with { DocumentKey = "old.pptx" }, true);
                monitor.Step(slide, true); // An animation, not a new slide.
                monitor.Step(slide, true);
            }
            else monitor.Exit(slide);
        };
        monitor.Start();
        await ended.Task.WaitAsync(Timeout);
        monitor.Dispose();
        await fake.Closed.Task.WaitAsync(Timeout);
        Assert.Collection(changes,
            slide => Assert.Equal(First, slide),
            slide => Assert.Equal(First with { SlideId = 257, PageNumber = 2 }, slide),
            slide => Assert.Null(slide));
        Assert.Equal(2, fake.Steps);
        Assert.True(fake.SameSta);
    }

    private sealed class FakeClient : IWpsClient
    {
        private WpsSlide? _slide = First;
        private int? _worker;
        private int _readCount;
        public bool SameSta { get; private set; } = true;
        public int Steps { get; private set; }
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private void CheckThread()
        {
            _worker ??= Environment.CurrentManagedThreadId;
            SameSta &= _worker == Environment.CurrentManagedThreadId &&
                Thread.CurrentThread.GetApartmentState() == ApartmentState.STA;
        }

        public WpsSlide? Read()
        {
            CheckThread();
            if (++_readCount == 2) throw new COMException("busy");
            return _slide;
        }

        public bool Step(nint expectedWindow, bool forward)
        {
            CheckThread();
            if (++Steps == 2) _slide = First with { SlideId = 257, PageNumber = 2 };
            return true;
        }

        public bool Exit(nint expectedWindow)
        {
            CheckThread();
            _slide = null;
            return true;
        }

        public void Dispose()
        {
            CheckThread();
            Closed.TrySetResult();
        }
    }
}
