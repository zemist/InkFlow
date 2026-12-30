using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using InkFlow.App.ViewModels;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Windowing;

namespace InkFlow.App.Views;

public partial class CloudAlbumWindow : Window
{
    private readonly CloudAlbumViewModel _viewModel;
    private readonly MainViewModel _mainViewModel;
    private readonly IOverlayWindowService _overlayWindowService;
    private nint _hwnd;
    private bool _isPinned;
    private bool _isModalDialogOpen;
    private bool _hasBeenManuallyPositioned;

    public CloudAlbumWindow(
        CloudAlbumViewModel viewModel,
        MainViewModel mainViewModel,
        IOverlayWindowService overlayWindowService)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _mainViewModel = mainViewModel ?? throw new ArgumentNullException(nameof(mainViewModel));
        _overlayWindowService = overlayWindowService ?? throw new ArgumentNullException(nameof(overlayWindowService));

        InitializeComponent();
        DataContext = _viewModel;

        HeaderConnectionBadge.Text = _mainViewModel.CloudConnectionStatus;
        UpdatePinVisual();

        _viewModel.ConfirmPlainHttpCallback = ConfirmPlainHttp;
        _viewModel.ModalDialogStateAction = isOpen => _isModalDialogOpen = isOpen;
        _viewModel.HideAlbumIfUnpinnedAction = HideIfNotPinned;
        _viewModel.ClearPasswordInputAction = () => SecretBox.Clear();

        _mainViewModel.PropertyChanged += OnMainViewModelPropertyChanged;
        _mainViewModel.TargetDisplayChanged += OnTargetDisplayChanged;

        SourceInitialized += OnSourceInitialized;
        SizeChanged += OnWindowSizeChanged;
        Deactivated += OnWindowDeactivated;
        IsVisibleChanged += OnWindowIsVisibleChanged;
        Closed += OnWindowClosed;
    }

    public bool IsPinned => _isPinned;

    public async void ShowOrToggleAlbum(bool openSettings)
    {
        if (IsVisible)
        {
            if (openSettings && !_viewModel.IsSettingsVisible)
            {
                await _viewModel.OpenAsync(openSettings: true);
                Activate();
                if (_hwnd != nint.Zero)
                {
                    _overlayWindowService.SetTopMost(_hwnd, topMost: true);
                }

                return;
            }

            if (!_isPinned && !openSettings)
            {
                Hide();
                return;
            }

            Activate();
            if (_hwnd != nint.Zero)
            {
                _overlayWindowService.SetTopMost(_hwnd, topMost: true);
            }

            return;
        }

        ShowPositionedWindow();
        await _viewModel.OpenAsync(openSettings);
    }

    public void HideIfNotPinned()
    {
        if (!_isPinned && IsVisible)
        {
            Hide();
        }
    }

    private void ShowPositionedWindow()
    {
        bool shouldPosition = !_hasBeenManuallyPositioned && !_isPinned;
        bool firstShow = !IsLoaded;

        if (shouldPosition)
        {
            Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double estW = ActualWidth > 1 ? ActualWidth : (DesiredSize.Width > 1 ? DesiredSize.Width : 636);
            double estH = ActualHeight > 1 ? ActualHeight : (DesiredSize.Height > 1 ? DesiredSize.Height : 480);
            ApplyCenteredPosition(estW, estH);
        }

        if (firstShow)
        {
            Opacity = 0;
        }

        Show();

        if (shouldPosition)
        {
            UpdateLayout();
            double realW = ActualWidth > 1 ? ActualWidth : DesiredSize.Width;
            double realH = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;
            ApplyCenteredPosition(realW, realH);
        }

        if (firstShow)
        {
            Opacity = 1;
        }

        Activate();
        if (_hwnd != nint.Zero)
        {
            _overlayWindowService.SetTopMost(_hwnd, topMost: true);
        }
    }

    private void ApplyCenteredPosition(double width, double height)
    {
        double w = width > 1 ? width : 636;
        double h = height > 1 ? height : 480;

        if (_mainViewModel.SelectedDisplay is { } display)
        {
            double scale = display.Info.SafeScaleFactor;
            RectPx work = (display.Info.WorkAreaPx.Width > 0 && display.Info.WorkAreaPx.Height > 0)
                ? display.Info.WorkAreaPx
                : display.Info.BoundsPx;

            double areaLeft = work.Left / scale;
            double areaTop = work.Top / scale;
            double areaWidth = work.Width / scale;
            double areaHeight = work.Height / scale;

            double desiredLeft = areaLeft + (areaWidth - w) * 0.5;
            double desiredTop = areaTop + Math.Max(20.0, (areaHeight - h) * 0.42);

            var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
                desiredLeft, desiredTop, w, h, display.Info, marginDip: 8.0);
            if (_hwnd == 0)
            {
                Left = clampedLeft;
                Top = clampedTop;
            }
            else
            {
                _overlayWindowService.MoveFloatingWindow(_hwnd, clampedLeft, clampedTop, display.Info);
            }
        }
        else
        {
            Left = 240;
            Top = 120;
        }
    }

    private bool ConfirmPlainHttp(string message)
    {
        return MessageBox.Show(
            this,
            message,
            "InkFlow 安全确认",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _overlayWindowService.HideFromAltTab(_hwnd, hide: true);
        _overlayWindowService.SetTopMost(_hwnd, topMost: true);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (!_isPinned && !_isModalDialogOpen && IsVisible)
        {
            Hide();
        }
    }

    private void OnWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var visible = e.NewValue is true;
        _viewModel.OnWindowVisibilityChanged(visible);
        if (!visible)
        {
            SecretBox.Clear();
        }
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CloudConnectionStatus))
        {
            HeaderConnectionBadge.Text = _mainViewModel.CloudConnectionStatus;
        }
    }

    private void OnTargetDisplayChanged(object? sender, DisplayInfo display)
    {
        _hasBeenManuallyPositioned = false;
        if (IsVisible)
        {
            ClampToDisplay(display);
            if (_hwnd != nint.Zero)
            {
                _overlayWindowService.SetTopMost(_hwnd, topMost: true);
            }
        }
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsVisible && _mainViewModel.SelectedDisplay is { } display)
        {
            ClampToDisplay(display.Info);
        }
    }

    private void ClampToDisplay(DisplayInfo display)
    {
        if (_hwnd == 0 || ActualWidth <= 1 || ActualHeight <= 1)
        {
            return;
        }

        var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
            Left,
            Top,
            ActualWidth,
            ActualHeight,
            display,
            marginDip: 8.0);
        _overlayWindowService.MoveFloatingWindow(_hwnd, clampedLeft, clampedTop, display);
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
            _hasBeenManuallyPositioned = true;
        }
        catch (InvalidOperationException)
        {
        }

        if (_mainViewModel.SelectedDisplay is { } display)
        {
            ClampToDisplay(display.Info);
        }
    }

    private void OnTogglePinClick(object sender, RoutedEventArgs e)
    {
        _isPinned = !_isPinned;
        UpdatePinVisual();
    }

    private void UpdatePinVisual()
    {
        PinToggleButton.Tag = _isPinned ? "Pinned" : null;
        PinIconPath.Fill = _isPinned ? Brushes.White : new SolidColorBrush(Color.FromRgb(148, 163, 184));
        PinIconPath.RenderTransformOrigin = new Point(0.5, 0.5);
        PinIconPath.RenderTransform = _isPinned ? Transform.Identity : new RotateTransform(35);
    }

    private async void OnTestAndConnectSeafileClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.ConnectSeafileAsync(SecretBox.Password);
    }

    private async void OnSecretBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await _viewModel.ConnectSeafileAsync(SecretBox.Password);
        }
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
    {
        _isPinned = false;
        _hasBeenManuallyPositioned = false;
        UpdatePinVisual();
        Hide();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _mainViewModel.PropertyChanged -= OnMainViewModelPropertyChanged;
        _mainViewModel.TargetDisplayChanged -= OnTargetDisplayChanged;
        _viewModel.ConfirmPlainHttpCallback = null;
        _viewModel.ModalDialogStateAction = null;
        _viewModel.HideAlbumIfUnpinnedAction = null;
        _viewModel.ClearPasswordInputAction = null;
        SecretBox.Clear();
    }
}
