namespace InkFlow.Core.Models;

public enum CanvasMode
{
    DesktopAnnotation,
    Whiteboard
}

public enum ToolKind
{
    Pointer,
    Pen,
    Highlighter,
    LaserPointer,
    PointEraser,
    StrokeEraser,
    Shape,
    Select,
    Pan
}

public enum ShapeKind
{
    Line,
    DashedLine,
    Arrow,
    Rectangle,
    Ellipse,
    DashedArrow,
    DoubleArrow,
    RightTriangle,
    CircleFromCenter,
    CoordinatePlane,
    FirstQuadrantAxes
}

public enum BoardBackground
{
    Transparent,
    White,
    Blackboard,
    ChalkGreen,
    WarmYellow,
    SoftGray,
    SoftMint
}

public enum BoardPaperPattern
{
    None,
    Grid,
    Ruled,
    Coordinate
}
