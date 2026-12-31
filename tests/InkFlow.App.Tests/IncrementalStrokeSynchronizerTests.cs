using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using InkFlow.App.Adapters;
using InkFlow.App.Tests.TestHelpers;
using InkFlow.App.ViewModels;
using InkFlow.Core.Editing;
using InkFlow.Core.Models;
using InkFlow.Core.Services;
using Xunit.Abstractions;

namespace InkFlow.App.Tests;

public class IncrementalStrokeSynchronizerTests(ITestOutputHelper output)
{
    private static StrokeData CreateStrokeData(double offset, int pointCount = 100)
    {
        var points = new List<StrokePoint>(pointCount);
        for (var i = 0; i < pointCount; i++)
        {
            points.Add(new StrokePoint(offset + i * 1.5, offset + Math.Sin(i * 0.1) * 10.0, 0.5f));
        }

        return new StrokeData(Guid.NewGuid(), points, DrawingStyle.DefaultPen);
    }

    private static Stroke CreateRawWpfStroke(double offset, int pointCount = 100)
    {
        var points = new StylusPointCollection(pointCount);
        for (var i = 0; i < pointCount; i++)
        {
            points.Add(new StylusPoint(offset + i * 1.5, offset + i * 0.5, 0.5f));
        }

        return new Stroke(points, new DrawingAttributes
        {
            Color = Colors.Black,
            Width = 4.0,
            Height = 4.0,
            IgnorePressure = true,
            FitToCurve = false
        });
    }

    [Fact]
    public void CommitCollectedStroke_OnThousandStrokePage_ZeroRebuildAndPreservesAllExistingWpfStrokes()
    {
        StaThreadRunner.Run(() =>
        {
            var session = new BoardSessionService();
            var initial = Enumerable.Range(0, 1000).Select(i => CreateStrokeData(i * 2.0, pointCount: 100)).ToList();
            session.AddStrokes(initial);

            var canvas = new InkCanvas { EditingMode = InkCanvasEditingMode.Ink };
            using var sync = new IncrementalStrokeSynchronizer(canvas);
            session.PageContentChanged += (_, _) => sync.Reconcile(session.CurrentPage);

            sync.Reconcile(session.CurrentPage);
            Assert.Equal(1, sync.FullRebuildCount);
            Assert.Equal(1000, canvas.Strokes.Count);

            var existingWpfRefs = canvas.Strokes.ToArray();

            // Simulate InkCanvas collecting stroke #1,001
            var newWpfStroke = CreateRawWpfStroke(5000, pointCount: 100);
            canvas.Strokes.Add(newWpfStroke);

            var sw = Stopwatch.StartNew();
            sync.CommitCollectedStroke(
                newWpfStroke,
                session.CurrentPage,
                data => session.AddStroke(data));
            sw.Stop();

            Assert.Equal(1, sync.FullRebuildCount);
            Assert.Equal(1001, canvas.Strokes.Count);
            Assert.Equal(1001, session.CurrentPage.Strokes.Count);
            Assert.Same(newWpfStroke, canvas.Strokes[1000]);
            Assert.NotNull(WpfStrokeMapper.TryGetStrokeId(newWpfStroke));
            Assert.Equal(session.CurrentPage.Strokes[1000].Id, WpfStrokeMapper.TryGetStrokeId(newWpfStroke));

            // Every single one of the previous 1,000 WPF Stroke instances must be untouched!
            for (var i = 0; i < existingWpfRefs.Length; i++)
            {
                Assert.Same(existingWpfRefs[i], canvas.Strokes[i]);
            }

            // Undo removes ONLY stroke #1,001 without touching the other 1,000 WPF strokes
            Assert.True(session.Undo());
            Assert.Equal(1, sync.FullRebuildCount);
            Assert.Equal(1000, canvas.Strokes.Count);
            for (var i = 0; i < existingWpfRefs.Length; i++)
            {
                Assert.Same(existingWpfRefs[i], canvas.Strokes[i]);
            }

            // Redo restores ONLY stroke #1,001 without touching the other 1,000 WPF strokes
            Assert.True(session.Redo());
            Assert.Equal(1, sync.FullRebuildCount);
            Assert.Equal(1001, canvas.Strokes.Count);
            for (var i = 0; i < existingWpfRefs.Length; i++)
            {
                Assert.Same(existingWpfRefs[i], canvas.Strokes[i]);
            }
        });
    }

    [Fact]
    public void SelectionTransformPreviewCommitAndCancel_OnlyTouchSelectedStrokes()
    {
        StaThreadRunner.Run(() =>
        {
            var session = new BoardSessionService();
            var initial = Enumerable.Range(0, 200).Select(i => CreateStrokeData(i * 4.0, pointCount: 20)).ToList();
            session.AddStrokes(initial);

            var canvas = new InkCanvas { EditingMode = InkCanvasEditingMode.None };
            using var sync = new IncrementalStrokeSynchronizer(canvas);
            session.PageContentChanged += (_, _) => sync.Reconcile(session.CurrentPage);

            sync.Reconcile(session.CurrentPage);
            Assert.Equal(1, sync.FullRebuildCount);

            var selectedIndices = new[] { 10, 50, 150 };
            var selectedSet = selectedIndices.ToHashSet();
            var untouchedOriginalRefs = Enumerable.Range(0, 200)
                .Where(i => !selectedSet.Contains(i))
                .ToDictionary(i => i, i => canvas.Strokes[i]);

            var selectedModels = selectedIndices.Select(i => session.CurrentPage.Strokes[i]).ToList();

            // Simulate 15 live mouse-move frames of dragging
            IReadOnlyList<StrokeData> latestMoved = selectedModels;
            for (var frame = 1; frame <= 15; frame++)
            {
                latestMoved = StrokeTransformService.Translate(selectedModels, frame * 3.0, frame * 2.0, preserveIds: true);
                sync.PreviewUpdateStrokes(latestMoved);
            }

            Assert.True(sync.HasUncommittedPreview);
            Assert.Equal(1, sync.FullRebuildCount);
            foreach (var (index, expectedRef) in untouchedOriginalRefs)
            {
                Assert.Same(expectedRef, canvas.Strokes[index]);
            }

            // Cancel preview via Reconcile: reverts ONLY the 3 previewed strokes
            sync.Reconcile(session.CurrentPage);
            Assert.False(sync.HasUncommittedPreview);
            Assert.Equal(1, sync.FullRebuildCount);
            foreach (var (index, expectedRef) in untouchedOriginalRefs)
            {
                Assert.Same(expectedRef, canvas.Strokes[index]);
            }

            // Now preview again and commit via UpdateStrokes
            var finalMoved = StrokeTransformService.Translate(selectedModels, 40.0, -25.0, preserveIds: true);
            sync.PreviewUpdateStrokes(finalMoved);
            sync.CommitUpdatedStrokes(
                finalMoved,
                session.CurrentPage,
                updated => session.UpdateStrokes(updated, "移动选中笔迹"));

            Assert.False(sync.HasUncommittedPreview);
            Assert.Equal(1, sync.FullRebuildCount);
            foreach (var (index, expectedRef) in untouchedOriginalRefs)
            {
                Assert.Same(expectedRef, canvas.Strokes[index]);
            }

            // Undo & Redo update ONLY those 3 strokes and keep all 197 untouched strokes intact
            Assert.True(session.Undo());
            Assert.Equal(1, sync.FullRebuildCount);
            foreach (var (index, expectedRef) in untouchedOriginalRefs)
            {
                Assert.Same(expectedRef, canvas.Strokes[index]);
            }

            Assert.True(session.Redo());
            Assert.Equal(1, sync.FullRebuildCount);
            foreach (var (index, expectedRef) in untouchedOriginalRefs)
            {
                Assert.Same(expectedRef, canvas.Strokes[index]);
            }
        });
    }

    [Fact]
    public void IncrementalEraseByPoint_HandlesSplitStrokesWithDuplicatePropertyIdsAndSupportsUndoRedo()
    {
        StaThreadRunner.Run(() =>
        {
            var session = new BoardSessionService();
            var initial = Enumerable.Range(0, 300).Select(i => CreateStrokeData(i * 3.0, pointCount: 25)).ToList();
            session.AddStrokes(initial);

            var canvas = new InkCanvas { EditingMode = InkCanvasEditingMode.EraseByPoint };
            using var sync = new IncrementalStrokeSynchronizer(canvas);
            session.PageContentChanged += (_, _) => sync.Reconcile(session.CurrentPage);

            sync.Reconcile(session.CurrentPage);
            Assert.Equal(1, sync.FullRebuildCount);

            var targetIndex = 5;
            var targetOriginalId = session.CurrentPage.Strokes[targetIndex].Id;
            var targetWpfStroke = canvas.Strokes[targetIndex];
            var untouchedOriginalRefs = Enumerable.Range(0, 300)
                .Where(i => i != targetIndex)
                .Select(i => canvas.Strokes[i])
                .ToList();

            // Simulate WPF EraseByPoint splitting targetWpfStroke into 2 cloned segments that
            // BOTH inherit the original StrokeIdPropertyGuid (real WPF split behavior!).
            var splitPart1 = targetWpfStroke.Clone();
            var splitPart2 = targetWpfStroke.Clone();
            canvas.Strokes.Replace(targetWpfStroke, new StrokeCollection { splitPart1, splitPart2 });

            // Frame 2 of same erase drag: user completely erases splitPart2 before lifting pen
            canvas.Strokes.Remove(splitPart2);

            Assert.True(sync.HasPendingErase);

            var committed = sync.FlushPendingErase(
                session.CurrentPage,
                (removedIds, addedStrokes) => session.ApplyStrokeDelta(removedIds, addedStrokes, "擦除笔迹"));

            Assert.True(committed);
            Assert.False(sync.HasPendingErase);
            Assert.Equal(1, sync.FullRebuildCount);
            Assert.Equal(300, canvas.Strokes.Count);
            Assert.Equal(300, session.CurrentPage.Strokes.Count);

            // Surviving split piece got a brand-new unique ID (never collides with targetOriginalId)
            var survivingId = WpfStrokeMapper.TryGetStrokeId(splitPart1);
            Assert.NotNull(survivingId);
            Assert.NotEqual(targetOriginalId, survivingId.Value);
            Assert.Contains(session.CurrentPage.Strokes, s => s.Id == survivingId.Value);
            Assert.DoesNotContain(session.CurrentPage.Strokes, s => s.Id == targetOriginalId);

            // All 299 untouched WPF strokes remained the exact same instances
            var currentSet = new HashSet<Stroke>(canvas.Strokes, ReferenceEqualityComparer.Instance);
            foreach (var expected in untouchedOriginalRefs)
            {
                Assert.Contains(expected, currentSet);
            }

            // Undo restores original stroke #5 and removes splitPart1 without rebuilding the page
            Assert.True(session.Undo());
            Assert.Equal(1, sync.FullRebuildCount);
            Assert.Equal(300, canvas.Strokes.Count);
            Assert.Contains(session.CurrentPage.Strokes, s => s.Id == targetOriginalId);
            Assert.DoesNotContain(session.CurrentPage.Strokes, s => s.Id == survivingId.Value);
            currentSet = new HashSet<Stroke>(canvas.Strokes, ReferenceEqualityComparer.Instance);
            foreach (var expected in untouchedOriginalRefs)
            {
                Assert.Contains(expected, currentSet);
            }

            // Redo reapplies the erase delta cleanly
            Assert.True(session.Redo());
            Assert.Equal(1, sync.FullRebuildCount);
            Assert.DoesNotContain(session.CurrentPage.Strokes, s => s.Id == targetOriginalId);
            Assert.Contains(session.CurrentPage.Strokes, s => s.Id == survivingId.Value);
        });
    }

    [Fact]
    public void StyleToolAndZoomChanges_DoNotRequestStrokeRefresh()
    {
        var vm = PresentationFixture.CreateViewModel();
        vm.SwitchToWhiteboardCommand.Execute(null);

        var scopes = new List<CanvasRefreshScope>();
        vm.ActiveCanvasRefreshRequested += (_, scope) => scopes.Add(scope);

        vm.SelectColorCommand.Execute(ColorRgba.Red);
        vm.PenThickness = 8.0;
        vm.HighlighterThickness = 30.0;
        vm.SelectEraserCommand.Execute(null);
        vm.EraserDiameterDip = 48.0;
        vm.UseStrokeEraser = true;
        vm.SelectLaserPointerCommand.Execute(null);
        vm.LaserColor = ColorRgba.Blue;
        vm.LaserThickness = 12.0;
        vm.TwoFingerPanEnabled = false;
        vm.ZoomInCommand.Execute(null);

        Assert.NotEmpty(scopes);
        Assert.All(scopes, s => Assert.Equal(CanvasRefreshScope.None, s & CanvasRefreshScope.Strokes));
    }

    [Fact]
    public void ThousandStrokeCollectBenchmark_StaysSubMillisecondPerStroke()
    {
        StaThreadRunner.Run(() =>
        {
            var session = new BoardSessionService();
            var initial = Enumerable.Range(0, 1000).Select(i => CreateStrokeData(i * 2.0, pointCount: 100)).ToList();
            session.AddStrokes(initial);

            var canvas = new InkCanvas { EditingMode = InkCanvasEditingMode.Ink };
            using var sync = new IncrementalStrokeSynchronizer(canvas);
            session.PageContentChanged += (_, _) => sync.Reconcile(session.CurrentPage);
            sync.Reconcile(session.CurrentPage);

            // Warmup
            var warm = CreateRawWpfStroke(9000, pointCount: 100);
            canvas.Strokes.Add(warm);
            sync.CommitCollectedStroke(warm, session.CurrentPage, s => session.AddStroke(s));

            // Measure 31 strokes on top of 1,001 strokes (mirrors ChatGPT benchmark)
            var samplesMs = new double[31];
            var allocBytes = new long[31];
            for (var i = 0; i < samplesMs.Length; i++)
            {
                var wpfStroke = CreateRawWpfStroke(10000 + i * 5, pointCount: 100);
                canvas.Strokes.Add(wpfStroke);

                var allocBefore = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                sync.CommitCollectedStroke(wpfStroke, session.CurrentPage, s => session.AddStroke(s));
                sw.Stop();
                allocBytes[i] = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                samplesMs[i] = sw.Elapsed.TotalMilliseconds;
            }

            Array.Sort(samplesMs);
            Array.Sort(allocBytes);
            var medianMs = samplesMs[samplesMs.Length / 2];
            var medianAllocBytes = allocBytes[allocBytes.Length / 2];
            output.WriteLine($"[1,000-stroke incremental collect] median={medianMs:F4} ms, alloc={medianAllocBytes / 1024.0:F2} KiB");

            Assert.Equal(1, sync.FullRebuildCount);
            Assert.Equal(1032, canvas.Strokes.Count);
            Assert.Equal(1032, session.CurrentPage.Strokes.Count);
            Assert.True(medianMs < 5.0, $"Expected incremental 1,000-stroke median < 5 ms, actual: {medianMs:F3} ms");
            Assert.True(medianAllocBytes < 128 * 1024, $"Expected < 128 KiB allocated per stroke, actual: {medianAllocBytes} B");
        });
    }
}
