using System.Windows.Controls;
using System.Windows.Ink;
using InkFlow.Core.Models;

namespace InkFlow.App.Adapters;

/// <summary>
/// Maintains an incremental 1:1 mapping between <see cref="BoardPage.Strokes"/> and
/// WPF <see cref="InkCanvas.Strokes"/> so drawing, erasing, selection transforms, and
/// undo/redo only touch the affected strokes instead of rebuilding the entire page.
/// </summary>
public sealed class IncrementalStrokeSynchronizer : IDisposable
{
    private readonly InkCanvas _canvas;
    private StrokeCollection _strokes;

    private readonly Dictionary<Guid, SyncedEntry> _entriesById = [];
    private readonly Dictionary<Stroke, Guid> _idByWpfStroke = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Guid> _reconcileSeenIds = [];

    private readonly HashSet<Guid> _pendingEraseRemovedIds = [];
    private readonly List<Stroke> _pendingEraseAddedStrokes = [];
    private readonly HashSet<Stroke> _pendingEraseAddedSet = new(ReferenceEqualityComparer.Instance);

    private Guid? _boundPageId;
    private long _syncedStrokesVersion = -1;
    private bool _hasUncommittedPreview;
    private bool _isInternalMutation;
    private bool _suppressReconcile;
    private bool _disposed;

    public IncrementalStrokeSynchronizer(InkCanvas canvas)
    {
        _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
        _strokes = _canvas.Strokes;
        _strokes.StrokesChanged += OnStrokesChanged;
    }

    public bool IsSyncing => _isInternalMutation;
    public bool HasPendingErase => _pendingEraseRemovedIds.Count > 0 || _pendingEraseAddedStrokes.Count > 0;
    public bool HasUncommittedPreview => _hasUncommittedPreview;

    public long FullRebuildCount { get; private set; }
    public long IncrementalAddCount { get; private set; }
    public long IncrementalUpdateCount { get; private set; }
    public long IncrementalRemoveCount { get; private set; }
    public long SkippedReconcileCount { get; private set; }

    public void Reconcile(BoardPage page, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (_suppressReconcile)
        {
            SkippedReconcileCount++;
            return;
        }

        if (!force &&
            !_hasUncommittedPreview &&
            !HasPendingErase &&
            _boundPageId == page.Id &&
            _syncedStrokesVersion == page.StrokesVersion &&
            ReferenceEquals(_canvas.Strokes, _strokes) &&
            _entriesById.Count == page.Strokes.Count &&
            _strokes.Count == page.Strokes.Count)
        {
            SkippedReconcileCount++;
            return;
        }

        if (_boundPageId != page.Id || !ReferenceEquals(_canvas.Strokes, _strokes))
        {
            RebuildForPage(page);
            return;
        }

        ReconcileSamePage(page);
    }

    public void CommitCollectedStroke(Stroke wpfStroke, BoardPage page, Action<StrokeData> addToSession)
    {
        ArgumentNullException.ThrowIfNull(wpfStroke);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(addToSession);

        var data = WpfStrokeMapper.FromWpfStroke(wpfStroke);
        WpfStrokeMapper.SetStrokeId(wpfStroke, data.Id);

        if (_boundPageId != page.Id || !ReferenceEquals(_canvas.Strokes, _strokes) || HasPendingErase)
        {
            addToSession(data);
            Reconcile(page, force: true);
            return;
        }

        var slotIndex = _strokes.Count > 0 && ReferenceEquals(_strokes[^1], wpfStroke)
            ? _strokes.Count - 1
            : _strokes.IndexOf(wpfStroke);

        _entriesById[data.Id] = new SyncedEntry(wpfStroke, data, slotIndex);
        _idByWpfStroke[wpfStroke] = data.Id;
        IncrementalAddCount++;

        RunLocalSessionCommit(page, () => addToSession(data));
    }

    public void RemoveUntrackedStroke(Stroke wpfStroke)
    {
        ArgumentNullException.ThrowIfNull(wpfStroke);

        _isInternalMutation = true;
        try
        {
            if (_idByWpfStroke.Remove(wpfStroke, out var id))
            {
                _entriesById.Remove(id);
            }

            if (_pendingEraseAddedSet.Remove(wpfStroke))
            {
                _pendingEraseAddedStrokes.Remove(wpfStroke);
            }

            _strokes.Remove(wpfStroke);
        }
        finally
        {
            _isInternalMutation = false;
        }
    }

    public void PreviewUpdateStrokes(IReadOnlyList<StrokeData> transformedStrokes)
    {
        ArgumentNullException.ThrowIfNull(transformedStrokes);
        if (transformedStrokes.Count == 0)
        {
            return;
        }

        _isInternalMutation = true;
        try
        {
            _hasUncommittedPreview = true;

            for (var i = 0; i < transformedStrokes.Count; i++)
            {
                var updated = transformedStrokes[i];
                if (!_entriesById.TryGetValue(updated.Id, out var existing))
                {
                    continue;
                }

                if (ReferenceEquals(existing.ModelRef, updated))
                {
                    continue;
                }

                var index = ResolveStrokeIndex(existing);
                if (index < 0)
                {
                    continue;
                }

                var newWpf = WpfStrokeMapper.ToWpfStroke(updated);
                _strokes[index] = newWpf;

                _idByWpfStroke.Remove(existing.WpfStroke);
                _idByWpfStroke[newWpf] = updated.Id;
                _entriesById[updated.Id] = new SyncedEntry(newWpf, updated, index);
                IncrementalUpdateCount++;
            }
        }
        finally
        {
            _isInternalMutation = false;
        }
    }

    public void CommitUpdatedStrokes(
        IReadOnlyList<StrokeData> updatedStrokes,
        BoardPage page,
        Action<IReadOnlyList<StrokeData>> commitToSession)
    {
        ArgumentNullException.ThrowIfNull(updatedStrokes);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(commitToSession);

        if (updatedStrokes.Count == 0)
        {
            return;
        }

        if (_boundPageId != page.Id || !ReferenceEquals(_canvas.Strokes, _strokes))
        {
            commitToSession(updatedStrokes);
            Reconcile(page, force: true);
            return;
        }

        PreviewUpdateStrokes(updatedStrokes);
        _hasUncommittedPreview = false;

        RunLocalSessionCommit(page, () => commitToSession(updatedStrokes));
    }

    public bool FlushPendingErase(
        BoardPage page,
        Action<IReadOnlyCollection<Guid>, IReadOnlyList<StrokeData>> commitDelta)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(commitDelta);

        if (!HasPendingErase)
        {
            return false;
        }

        var removedIds = _pendingEraseRemovedIds.ToList();
        var addedData = new List<StrokeData>(_pendingEraseAddedStrokes.Count);

        for (var i = 0; i < _pendingEraseAddedStrokes.Count; i++)
        {
            var addedWpf = _pendingEraseAddedStrokes[i];
            var newId = Guid.NewGuid();
            WpfStrokeMapper.SetStrokeId(addedWpf, newId);
            var data = WpfStrokeMapper.FromWpfStroke(addedWpf, newId);
            var slotIndex = _strokes.IndexOf(addedWpf);
            _entriesById[newId] = new SyncedEntry(addedWpf, data, slotIndex);
            _idByWpfStroke[addedWpf] = newId;
            addedData.Add(data);
        }

        ClearPendingEraseBuffers();

        IncrementalRemoveCount += removedIds.Count;
        IncrementalAddCount += addedData.Count;

        if (_boundPageId != page.Id || !ReferenceEquals(_canvas.Strokes, _strokes))
        {
            commitDelta(removedIds, addedData);
            Reconcile(page, force: true);
            return true;
        }

        RunLocalSessionCommit(page, () => commitDelta(removedIds, addedData));
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _strokes.StrokesChanged -= OnStrokesChanged;
    }

    private void RunLocalSessionCommit(BoardPage page, Action commitAction)
    {
        _suppressReconcile = true;
        try
        {
            commitAction();
        }
        catch
        {
            _suppressReconcile = false;
            Reconcile(page, force: true);
            throw;
        }
        finally
        {
            _suppressReconcile = false;
        }

        if (_boundPageId == page.Id &&
            ReferenceEquals(_canvas.Strokes, _strokes) &&
            !_hasUncommittedPreview &&
            !HasPendingErase &&
            _entriesById.Count == page.Strokes.Count &&
            _strokes.Count == page.Strokes.Count)
        {
            _syncedStrokesVersion = page.StrokesVersion;
        }
        else
        {
            Reconcile(page, force: true);
        }
    }

    private void RebuildForPage(BoardPage page)
    {
        _isInternalMutation = true;
        try
        {
            _strokes.StrokesChanged -= OnStrokesChanged;
            _entriesById.Clear();
            _idByWpfStroke.Clear();
            ClearPendingEraseBuffers();
            _hasUncommittedPreview = false;

            var pageStrokes = page.Strokes;
            var newCollection = new StrokeCollection();
            for (var i = 0; i < pageStrokes.Count; i++)
            {
                var data = pageStrokes[i];
                var wpfStroke = WpfStrokeMapper.ToWpfStroke(data);
                newCollection.Add(wpfStroke);
                _entriesById[data.Id] = new SyncedEntry(wpfStroke, data, i);
                _idByWpfStroke[wpfStroke] = data.Id;
            }

            _canvas.Strokes = newCollection;
            _strokes = newCollection;
            _strokes.StrokesChanged += OnStrokesChanged;
            _boundPageId = page.Id;
            _syncedStrokesVersion = page.StrokesVersion;
            FullRebuildCount++;
        }
        finally
        {
            _isInternalMutation = false;
        }
    }

    private void ReconcileSamePage(BoardPage page)
    {
        _isInternalMutation = true;
        try
        {
            ClearPendingEraseBuffers();
            var pageStrokes = page.Strokes;

            if (pageStrokes.Count == 0)
            {
                if (_strokes.Count > 0)
                {
                    IncrementalRemoveCount += _strokes.Count;
                    _strokes.Clear();
                }

                _entriesById.Clear();
                _idByWpfStroke.Clear();
                _hasUncommittedPreview = false;
                _syncedStrokesVersion = page.StrokesVersion;
                return;
            }

            // 1. Build target ID set and remove any untracked or stale strokes in a single O(N) reverse pass.
            _reconcileSeenIds.Clear();
            for (var i = 0; i < pageStrokes.Count; i++)
            {
                _reconcileSeenIds.Add(pageStrokes[i].Id);
            }

            for (var i = _strokes.Count - 1; i >= 0; i--)
            {
                var wpfStroke = _strokes[i];
                if (!_idByWpfStroke.TryGetValue(wpfStroke, out var id))
                {
                    _strokes.RemoveAt(i);
                    IncrementalRemoveCount++;
                    continue;
                }

                if (!_reconcileSeenIds.Contains(id))
                {
                    _strokes.RemoveAt(i);
                    _idByWpfStroke.Remove(wpfStroke);
                    _entriesById.Remove(id);
                    IncrementalRemoveCount++;
                }
            }

            // 3. Insert added strokes, replace mutated strokes in place, and leave untouched strokes undisturbed.
            for (var i = 0; i < pageStrokes.Count; i++)
            {
                var data = pageStrokes[i];
                if (_entriesById.TryGetValue(data.Id, out var existing))
                {
                    if (ReferenceEquals(existing.ModelRef, data))
                    {
                        if (i < _strokes.Count && ReferenceEquals(_strokes[i], existing.WpfStroke))
                        {
                            existing.LastKnownIndex = i;
                        }
                    }
                    else
                    {
                        var newWpf = WpfStrokeMapper.ToWpfStroke(data);
                        var currentIndex = (i < _strokes.Count && ReferenceEquals(_strokes[i], existing.WpfStroke))
                            ? i
                            : ResolveStrokeIndex(existing);
                        if (currentIndex >= 0)
                        {
                            _strokes[currentIndex] = newWpf;
                        }
                        else
                        {
                            currentIndex = Math.Min(i, _strokes.Count);
                            _strokes.Insert(currentIndex, newWpf);
                        }

                        _idByWpfStroke.Remove(existing.WpfStroke);
                        _idByWpfStroke[newWpf] = data.Id;
                        _entriesById[data.Id] = new SyncedEntry(newWpf, data, currentIndex);
                        IncrementalUpdateCount++;
                    }
                }
                else
                {
                    var newWpf = WpfStrokeMapper.ToWpfStroke(data);
                    var insertAt = Math.Min(i, _strokes.Count);
                    if (insertAt == _strokes.Count)
                    {
                        _strokes.Add(newWpf);
                    }
                    else
                    {
                        _strokes.Insert(insertAt, newWpf);
                    }

                    _entriesById[data.Id] = new SyncedEntry(newWpf, data, insertAt);
                    _idByWpfStroke[newWpf] = data.Id;
                    IncrementalAddCount++;
                }
            }

            _hasUncommittedPreview = false;
            _syncedStrokesVersion = page.StrokesVersion;
        }
        finally
        {
            _isInternalMutation = false;
        }
    }

    private void OnStrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (_isInternalMutation)
        {
            return;
        }

        if (_canvas.EditingMode is not (InkCanvasEditingMode.EraseByPoint or InkCanvasEditingMode.EraseByStroke))
        {
            return;
        }

        foreach (var removed in e.Removed)
        {
            if (_pendingEraseAddedSet.Remove(removed))
            {
                _pendingEraseAddedStrokes.Remove(removed);
            }
            else if (_idByWpfStroke.Remove(removed, out var origId))
            {
                _entriesById.Remove(origId);
                _pendingEraseRemovedIds.Add(origId);
            }
        }

        foreach (var added in e.Added)
        {
            if (_pendingEraseAddedSet.Add(added))
            {
                _pendingEraseAddedStrokes.Add(added);
            }
        }
    }

    private int ResolveStrokeIndex(SyncedEntry entry)
    {
        var hint = entry.LastKnownIndex;
        if (hint >= 0 && hint < _strokes.Count && ReferenceEquals(_strokes[hint], entry.WpfStroke))
        {
            return hint;
        }

        var idx = _strokes.IndexOf(entry.WpfStroke);
        entry.LastKnownIndex = idx;
        return idx;
    }

    private void ClearPendingEraseBuffers()
    {
        _pendingEraseRemovedIds.Clear();
        _pendingEraseAddedStrokes.Clear();
        _pendingEraseAddedSet.Clear();
    }

    private sealed class SyncedEntry(Stroke wpfStroke, StrokeData modelRef, int lastKnownIndex)
    {
        public Stroke WpfStroke { get; } = wpfStroke;
        public StrokeData ModelRef { get; } = modelRef;
        public int LastKnownIndex { get; set; } = lastKnownIndex;
    }
}
