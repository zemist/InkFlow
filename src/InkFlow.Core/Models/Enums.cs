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
    PointEraser,
    StrokeEraser,
    Shape
}

public enum ShapeKind
{
    Line,
    DashedLine,
    Arrow,
    Rectangle,
    Ellipse
}

public enum BoardBackground
{
    Transparent,
    White,
    Blackboard,
    ChalkGreen
}
