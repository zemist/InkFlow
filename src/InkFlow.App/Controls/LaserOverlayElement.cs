using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace InkFlow.App.Controls;

/// <summary>
/// High-performance, vsync-paced ephemeral laser pointer renderer.
/// Uses a single frozen StreamGeometry per trail with baked-alpha pens and
/// zero WPF layout passes during pointer movement, unhooking CompositionTarget.Rendering
/// automatically when idle (0% idle CPU).
/// </summary>
public sealed class LaserOverlayElement : FrameworkElement
{
    private const double MinPointDistanceSq = 4.0; // 2.0 px
    private const double FadeDurationSeconds = 0.50;

    private sealed class LaserTrail
    {
        public required List<Point> Points { get; init; }
        public required Pen OuterPen { get; init; }
        public required Pen MidPen { get; init; }
        public required Pen CorePen { get; init; }
        public required Brush OuterBrush { get; init; }
        public required Brush MidBrush { get; init; }
        public required double DotOuterRadius { get; init; }
        public required double DotMidRadius { get; init; }
        public required double DotCoreRadius { get; init; }
        public required double HoldSeconds { get; init; }

        public StreamGeometry? CachedGeometry { get; set; }
        public bool GeometryDirty { get; set; } = true;
        public long EndTimestamp { get; set; } // 0 while still actively drawing
    }

    private static readonly Brush CoreWhiteBrush;

    private readonly List<LaserTrail> _trails = [];
    private LaserTrail? _activeTrail;

    private Color _laserColor = Color.FromRgb(255, 59, 48);
    private double _highlightWidth = 9.0;

    // Cached frozen rendering resources rebuilt only when color/thickness changes
    private Brush _hoverOuterBrush = null!;
    private Brush _hoverMidBrush = null!;
    private Pen _cachedOuterPen = null!;
    private Pen _cachedMidPen = null!;
    private Pen _cachedCorePen = null!;
    private bool _resourcesDirty = true;

    private bool _showHoverDot;
    private Point _hoverPoint;

    private bool _isRenderingHooked;
    private bool _needsRender;

    static LaserOverlayElement()
    {
        CoreWhiteBrush = new SolidColorBrush(Color.FromArgb(242, 255, 255, 255));
        CoreWhiteBrush.Freeze();
    }

    public LaserOverlayElement()
    {
        IsHitTestVisible = false;
        Unloaded += (_, _) => UnhookRendering();
    }

    public void ConfigureStyle(Color color, double highlightWidth)
    {
        double clamped = Math.Clamp(highlightWidth, 4.0, 24.0);
        if (_laserColor == color && Math.Abs(_highlightWidth - clamped) < 0.01 && !_resourcesDirty)
        {
            return;
        }

        _laserColor = color;
        _highlightWidth = clamped;
        _resourcesDirty = true;
        MarkDirty();
    }

    public void UpdateHoverDot(Point position)
    {
        if (_showHoverDot &&
            Math.Abs(position.X - _hoverPoint.X) < 0.2 &&
            Math.Abs(position.Y - _hoverPoint.Y) < 0.2)
        {
            return;
        }

        _hoverPoint = position;
        _showHoverDot = true;
        MarkDirty();
    }

    public void HideHoverDot()
    {
        if (!_showHoverDot)
        {
            return;
        }

        _showHoverDot = false;
        MarkDirty();
    }

    public bool HasActiveTrail => _activeTrail is not null;

    public void StartTrail(Point start, double holdSeconds)
    {
        EndActiveTrail();
        EnsureResources();

        double coreWidth = Math.Clamp(_highlightWidth * 0.38, 2.5, 6.0);
        var trail = new LaserTrail
        {
            Points = [start],
            OuterPen = _cachedOuterPen,
            MidPen = _cachedMidPen,
            CorePen = _cachedCorePen,
            OuterBrush = _hoverOuterBrush,
            MidBrush = _hoverMidBrush,
            DotOuterRadius = _highlightWidth * 1.15,
            DotMidRadius = _highlightWidth * 0.55,
            DotCoreRadius = coreWidth * 0.65,
            HoldSeconds = Math.Clamp(holdSeconds, 0.5, 3.5)
        };

        _trails.Add(trail);
        _activeTrail = trail;
        MarkDirty();
    }

    public void AppendPoint(Point position)
    {
        if (_activeTrail is null)
        {
            return;
        }

        var pts = _activeTrail.Points;
        if (pts.Count > 0)
        {
            var last = pts[^1];
            double dx = position.X - last.X;
            double dy = position.Y - last.Y;
            if (dx * dx + dy * dy < MinPointDistanceSq)
            {
                return;
            }
        }

        pts.Add(position);
        _activeTrail.GeometryDirty = true;
        MarkDirty();
    }

    public void EndActiveTrail()
    {
        if (_activeTrail is null)
        {
            return;
        }

        _activeTrail.EndTimestamp = Stopwatch.GetTimestamp();
        _activeTrail = null;
        MarkDirty();
    }

    public void ClearAll()
    {
        _activeTrail = null;
        if (_trails.Count == 0 && !_showHoverDot)
        {
            UnhookRendering();
            return;
        }

        _trails.Clear();
        _showHoverDot = false;
        UnhookRendering();
        InvalidateVisual();
    }

    private void EnsureResources()
    {
        if (!_resourcesDirty)
        {
            return;
        }

        _resourcesDirty = false;
        byte r = _laserColor.R;
        byte g = _laserColor.G;
        byte b = _laserColor.B;

        // Baked alpha on frozen brushes avoids WPF offscreen opacity surfaces.
        var outerBrush = new SolidColorBrush(Color.FromArgb(52, r, g, b));
        outerBrush.Freeze();
        var midBrush = new SolidColorBrush(Color.FromArgb(148, r, g, b));
        midBrush.Freeze();

        double coreWidth = Math.Clamp(_highlightWidth * 0.38, 2.5, 6.0);

        _hoverOuterBrush = outerBrush;
        _hoverMidBrush = midBrush;
        _cachedOuterPen = CreateFrozenPen(outerBrush, _highlightWidth * 2.1);
        _cachedMidPen = CreateFrozenPen(midBrush, _highlightWidth);
        _cachedCorePen = CreateFrozenPen(CoreWhiteBrush, coreWidth);
    }

    private static Pen CreateFrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private void MarkDirty()
    {
        _needsRender = true;
        if (!_isRenderingHooked)
        {
            _isRenderingHooked = true;
            CompositionTarget.Rendering += OnCompositionRendering;
        }
    }

    private void UnhookRendering()
    {
        if (_isRenderingHooked)
        {
            _isRenderingHooked = false;
            CompositionTarget.Rendering -= OnCompositionRendering;
        }
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        bool anyAnimating = false;

        for (int i = _trails.Count - 1; i >= 0; i--)
        {
            var trail = _trails[i];
            if (trail.EndTimestamp == 0)
            {
                continue;
            }

            double elapsed = Stopwatch.GetElapsedTime(trail.EndTimestamp, now).TotalSeconds;
            if (elapsed >= trail.HoldSeconds + FadeDurationSeconds)
            {
                _trails.RemoveAt(i);
                _needsRender = true;
            }
            else if (elapsed >= trail.HoldSeconds)
            {
                anyAnimating = true;
            }
        }

        if (_needsRender || anyAnimating)
        {
            _needsRender = false;
            InvalidateVisual();
        }

        if (_trails.Count == 0 && !_needsRender)
        {
            UnhookRendering();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        EnsureResources();
        long now = Stopwatch.GetTimestamp();

        for (int i = 0; i < _trails.Count; i++)
        {
            var trail = _trails[i];
            double opacity = 1.0;

            if (trail.EndTimestamp != 0)
            {
                double elapsed = Stopwatch.GetElapsedTime(trail.EndTimestamp, now).TotalSeconds;
                if (elapsed >= trail.HoldSeconds + FadeDurationSeconds)
                {
                    continue;
                }

                if (elapsed > trail.HoldSeconds)
                {
                    double t = Math.Clamp((elapsed - trail.HoldSeconds) / FadeDurationSeconds, 0.0, 1.0);
                    double inv = 1.0 - t;
                    opacity = inv * inv; // Smooth quadratic ease-out fade
                }
            }

            bool pushedOpacity = opacity < 0.999;
            if (pushedOpacity)
            {
                dc.PushOpacity(opacity);
            }

            if (trail.Points.Count == 1)
            {
                var p = trail.Points[0];
                dc.DrawEllipse(trail.OuterBrush, null, p, trail.DotOuterRadius, trail.DotOuterRadius);
                dc.DrawEllipse(trail.MidBrush, null, p, trail.DotMidRadius, trail.DotMidRadius);
                dc.DrawEllipse(CoreWhiteBrush, null, p, trail.DotCoreRadius, trail.DotCoreRadius);
            }
            else if (trail.Points.Count >= 2)
            {
                var geom = GetOrBuildTrailGeometry(trail);
                dc.DrawGeometry(null, trail.OuterPen, geom);
                dc.DrawGeometry(null, trail.MidPen, geom);
                dc.DrawGeometry(null, trail.CorePen, geom);
            }

            if (pushedOpacity)
            {
                dc.Pop();
            }
        }

        if (_showHoverDot)
        {
            dc.DrawEllipse(_hoverOuterBrush, null, _hoverPoint, 13.0, 13.0);
            dc.DrawEllipse(_hoverMidBrush, null, _hoverPoint, 7.0, 7.0);
            dc.DrawEllipse(CoreWhiteBrush, null, _hoverPoint, 3.0, 3.0);
        }
    }

    private static StreamGeometry GetOrBuildTrailGeometry(LaserTrail trail)
    {
        if (!trail.GeometryDirty && trail.CachedGeometry is not null)
        {
            return trail.CachedGeometry;
        }

        var pts = trail.Points;
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(pts[0], isFilled: false, isClosed: false);
            if (pts.Count == 2)
            {
                ctx.LineTo(pts[1], isStroked: true, isSmoothJoin: true);
            }
            else
            {
                // Midpoint quadratic Bezier smoothing for silky-smooth fast laser curves
                for (int i = 1; i < pts.Count - 1; i++)
                {
                    var mid = new Point(
                        (pts[i].X + pts[i + 1].X) * 0.5,
                        (pts[i].Y + pts[i + 1].Y) * 0.5);
                    ctx.QuadraticBezierTo(pts[i], mid, isStroked: true, isSmoothJoin: true);
                }

                ctx.LineTo(pts[^1], isStroked: true, isSmoothJoin: true);
            }
        }

        geom.Freeze();
        trail.CachedGeometry = geom;
        trail.GeometryDirty = false;
        return geom;
    }
}
