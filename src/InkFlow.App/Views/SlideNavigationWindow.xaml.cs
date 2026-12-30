using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Windowing;

namespace InkFlow.App.Views;

public partial class SlideNavigationWindow : Window
{
    private readonly IOverlayWindowService _overlay;
    private DisplayInfo? _display;
    private SlideNavigationLayout? _layout;
    private SlideNavigationPosition? _position;
    private RectPx _bounds;
    private nint _hwnd;

    public SlideNavigationWindow(IOverlayWindowService overlay)
    {
        _overlay = overlay;
        InitializeComponent();
        Width = SlideNavigationLayout.WidthDip;
        Height = SlideNavigationLayout.HeightDip;
        _position = LoadPosition();
    }

    public event EventHandler<bool>? StepRequested;

    public void ShowFor(DisplayInfo display, int pageNumber, int pageCount)
    {
        PageLabel.Text = $"{pageNumber}/{pageCount}";
        if (IsVisible && display == _display)
        {
            return;
        }

        if (Grip.IsDragging)
        {
            Grip.CancelDrag();
        }

        _display = display;
        _layout = new SlideNavigationLayout(display);
        _bounds = _layout.Bounds(_position);
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }

        // WM_DPICHANGED may resize the first move from the primary monitor.
        PlaceWindow();
        PlaceWindow();
        _overlay.SetTopMost(_hwnd, true);
        Opacity = 1;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        _overlay.HideFromAltTab(_hwnd, true);
        HwndSource.FromHwnd(_hwnd)?.AddHook(PreventActivation);
    }

    private static nint PreventActivation(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int wmMouseActivate = 0x0021, wmPointerActivate = 0x024B;
        if (msg is wmMouseActivate or wmPointerActivate)
        {
            handled = true;
            return 3; // MA_NOACTIVATE / PA_NOACTIVATE. Keep the input without taking focus from WPS.
        }

        return 0;
    }

    private void OnPrevious(object sender, RoutedEventArgs e) => StepRequested?.Invoke(this, false);
    private void OnNext(object sender, RoutedEventArgs e) => StepRequested?.Invoke(this, true);

    private void OnDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_layout is null || _display is null) return;
        double scale = _display.SafeScaleFactor;
        _position = _layout.Position(
            _bounds.Left + e.HorizontalChange * scale,
            _bounds.Top + e.VerticalChange * scale);
        _bounds = _layout.Bounds(_position);
        PlaceWindow();
    }

    private void PlaceWindow()
    {
        const uint swpNoZOrder = 0x0004, swpNoActivate = 0x0010;
        SetWindowPos(_hwnd, 0, _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height,
            swpNoZOrder | swpNoActivate);
    }

    private string PositionFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "InkFlow", "slide-nav-right-v2.json");

    private SlideNavigationPosition? LoadPosition()
    {
        try
        {
            return File.Exists(PositionFile)
                ? JsonSerializer.Deserialize(File.ReadAllText(PositionFile), SlideNavigationJson.Default.SlideNavigationPosition)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void OnDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled || _position is not { } position) return;
        try
        {
            string file = PositionFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(position, SlideNavigationJson.Default.SlideNavigationPosition));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the in-memory position on classroom PCs with a read-only profile.
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}

[JsonSerializable(typeof(SlideNavigationPosition))]
internal partial class SlideNavigationJson : JsonSerializerContext;
