using System.Windows;

namespace InkFlow.App.Controls;

public enum TwoFingerPanKind
{
    Inactive,
    Started,
    Active,
    CoolingDown,
    Ended
}

public readonly record struct TwoFingerPanUpdate(TwoFingerPanKind Kind, double DeltaX = 0, double DeltaY = 0)
{
    public bool IsBlockingSingleTouch => Kind is TwoFingerPanKind.Started or TwoFingerPanKind.Active or TwoFingerPanKind.CoolingDown;
}

/// <summary>
/// Tracks multi-finger touch points in untransformed host coordinates to drive smooth
/// two-finger whiteboard panning without coordinate feedback loops or stray end-of-gesture dots.
/// </summary>
public sealed class TwoFingerPanTracker
{
    private readonly Dictionary<int, Point> _activeTouches = [];
    private Point _lastCentroid;

    public bool IsPanning { get; private set; }
    public bool IsCoolingDown { get; private set; }
    public bool IsPanningOrCoolingDown => IsPanning || IsCoolingDown;
    public int ActiveTouchCount => _activeTouches.Count;

    public TwoFingerPanUpdate OnTouchDown(int touchId, Point hostPoint, bool canStartPan)
    {
        _activeTouches[touchId] = hostPoint;

        if (IsPanning)
        {
            _lastCentroid = ComputeCentroid();
            return new TwoFingerPanUpdate(TwoFingerPanKind.Active);
        }

        if (IsCoolingDown)
        {
            if (canStartPan && _activeTouches.Count >= 2)
            {
                IsPanning = true;
                IsCoolingDown = false;
                _lastCentroid = ComputeCentroid();
                return new TwoFingerPanUpdate(TwoFingerPanKind.Active);
            }

            return new TwoFingerPanUpdate(TwoFingerPanKind.CoolingDown);
        }

        if (canStartPan && _activeTouches.Count >= 2)
        {
            IsPanning = true;
            _lastCentroid = ComputeCentroid();
            return new TwoFingerPanUpdate(TwoFingerPanKind.Started);
        }

        return new TwoFingerPanUpdate(TwoFingerPanKind.Inactive);
    }

    public TwoFingerPanUpdate OnTouchMove(int touchId, Point hostPoint)
    {
        if (!_activeTouches.ContainsKey(touchId))
        {
            return IsPanningOrCoolingDown
                ? new TwoFingerPanUpdate(TwoFingerPanKind.CoolingDown)
                : new TwoFingerPanUpdate(TwoFingerPanKind.Inactive);
        }

        _activeTouches[touchId] = hostPoint;

        if (IsPanning && _activeTouches.Count >= 2)
        {
            Point nextCentroid = ComputeCentroid();
            double dx = nextCentroid.X - _lastCentroid.X;
            double dy = nextCentroid.Y - _lastCentroid.Y;
            _lastCentroid = nextCentroid;
            return new TwoFingerPanUpdate(TwoFingerPanKind.Active, dx, dy);
        }

        if (IsCoolingDown)
        {
            return new TwoFingerPanUpdate(TwoFingerPanKind.CoolingDown);
        }

        return new TwoFingerPanUpdate(TwoFingerPanKind.Inactive);
    }

    public TwoFingerPanUpdate OnTouchUp(int touchId)
    {
        _activeTouches.Remove(touchId);

        if (IsPanning)
        {
            if (_activeTouches.Count >= 2)
            {
                _lastCentroid = ComputeCentroid();
                return new TwoFingerPanUpdate(TwoFingerPanKind.Active);
            }

            if (_activeTouches.Count == 1)
            {
                IsPanning = false;
                IsCoolingDown = true;
                return new TwoFingerPanUpdate(TwoFingerPanKind.CoolingDown);
            }

            IsPanning = false;
            IsCoolingDown = false;
            return new TwoFingerPanUpdate(TwoFingerPanKind.Ended);
        }

        if (IsCoolingDown)
        {
            if (_activeTouches.Count == 0)
            {
                IsCoolingDown = false;
                return new TwoFingerPanUpdate(TwoFingerPanKind.Ended);
            }

            return new TwoFingerPanUpdate(TwoFingerPanKind.CoolingDown);
        }

        return new TwoFingerPanUpdate(TwoFingerPanKind.Inactive);
    }

    public bool Reset()
    {
        bool wasActive = IsPanningOrCoolingDown;
        _activeTouches.Clear();
        IsPanning = false;
        IsCoolingDown = false;
        return wasActive;
    }

    private Point ComputeCentroid()
    {
        if (_activeTouches.Count == 0)
        {
            return default;
        }

        double sumX = 0;
        double sumY = 0;
        foreach (var pt in _activeTouches.Values)
        {
            sumX += pt.X;
            sumY += pt.Y;
        }

        return new Point(sumX / _activeTouches.Count, sumY / _activeTouches.Count);
    }
}
