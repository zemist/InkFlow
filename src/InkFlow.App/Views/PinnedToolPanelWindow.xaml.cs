using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using InkFlow.App.ViewModels;
using InkFlow.Core.Models;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Windowing;

namespace InkFlow.App.Views;

/// <summary>
/// Unified floating tool panel window for Pen, Highlighter, Shapes/Stamps, and Eraser.
/// Toggling Pin ON/OFF NEVER moves the window — it simply changes whether the panel stays open
/// like an independent draggable window or auto-hides after picking / losing focus.
/// </summary>
public partial class PinnedToolPanelWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly IOverlayWindowService _overlayWindowService;
    private readonly StampGalleryViewModel? _stampGalleryViewModel;
    private nint _hwnd;
    private bool _isPinned;
    private bool _isContextMenuOpen;
    private bool _isModalDialogOpen;
    private bool _hasBeenManuallyPositioned;
    private DateTime _lastAutoHideUtc = DateTime.MinValue;

    public PinnedToolPanelWindow(
        PinnedPanelKind panelKind,
        MainViewModel viewModel,
        IOverlayWindowService overlayWindowService,
        StampGalleryViewModel? stampGalleryViewModel = null)
    {
        PanelKind = panelKind;
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _overlayWindowService = overlayWindowService ?? throw new ArgumentNullException(nameof(overlayWindowService));
        _stampGalleryViewModel = stampGalleryViewModel;

        InitializeComponent();
        DataContext = _viewModel;
        ShapeGalleryHost.DataContext = _stampGalleryViewModel;

        ConfigureSection(panelKind);
        UpdatePinVisual();

        _viewModel.TargetDisplayChanged += OnTargetDisplayChanged;
        SourceInitialized += OnSourceInitialized;
        Deactivated += OnWindowDeactivated;
        Closed += (_, _) => _viewModel.TargetDisplayChanged -= OnTargetDisplayChanged;
    }

    public PinnedPanelKind PanelKind { get; }
    public bool IsPinned => _isPinned;

    public void ShowAnchoredAbove(Point anchorCenterDip, double anchorTopDip)
    {
        if (!_isPinned && !IsVisible && (DateTime.UtcNow - _lastAutoHideUtc).TotalMilliseconds < 220)
        {
            return;
        }

        bool shouldPosition = !_hasBeenManuallyPositioned && !_isPinned;
        bool wasVisible = IsVisible;

        if (shouldPosition)
        {
            // Pre-measure before Show() so the native HWND is created directly at the target position
            // instead of flashing at Windows' default top-left cascade position on first open.
            Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double estW = ActualWidth > 1 ? ActualWidth : (DesiredSize.Width > 1 ? DesiredSize.Width : 280);
            double estH = ActualHeight > 1 ? ActualHeight : (DesiredSize.Height > 1 ? DesiredSize.Height : 220);
            ApplyAnchoredPosition(anchorCenterDip, anchorTopDip, estW, estH);
        }

        if (!wasVisible)
        {
            bool firstShow = !IsLoaded;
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
                ApplyAnchoredPosition(anchorCenterDip, anchorTopDip, realW, realH);
            }

            if (firstShow)
            {
                Opacity = 1;
            }
        }
        else if (shouldPosition)
        {
            UpdateLayout();
            double realW = ActualWidth > 1 ? ActualWidth : DesiredSize.Width;
            double realH = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;
            ApplyAnchoredPosition(anchorCenterDip, anchorTopDip, realW, realH);
        }

        Activate();
        if (_hwnd != nint.Zero)
        {
            _overlayWindowService.SetTopMost(_hwnd, topMost: true);
        }

        if (PanelKind == PinnedPanelKind.Shape)
        {
            TriggerShapeGalleryRefresh();
        }
    }

    private void ApplyAnchoredPosition(Point anchorCenterDip, double anchorTopDip, double width, double height)
    {
        double w = width > 1 ? width : 280;
        double h = height > 1 ? height : 220;
        double desiredLeft = anchorCenterDip.X - w * 0.5;
        double desiredTop = anchorTopDip - h - 6.0;

        if (_viewModel.SelectedDisplay is { } display)
        {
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
            Left = desiredLeft;
            Top = desiredTop;
        }
    }

    public void HideIfNotPinned()
    {
        if (!_isPinned && IsVisible)
        {
            Hide();
        }
    }

    private void ConfigureSection(PinnedPanelKind kind)
    {
        switch (kind)
        {
            case PinnedPanelKind.Pen:
                TitleText.Text = "画笔";
                PenSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Highlighter:
                TitleText.Text = "荧光笔";
                HighlighterSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Laser:
                TitleText.Text = "激光笔";
                LaserSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Shape:
                TitleText.Text = "图形与图案";
                ShapeSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Eraser:
                TitleText.Text = "橡皮";
                EraserSection.Visibility = Visibility.Visible;
                break;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _overlayWindowService.HideFromAltTab(_hwnd, hide: true);
        _overlayWindowService.SetTopMost(_hwnd, topMost: true);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (!_isPinned && !_isModalDialogOpen && !_isContextMenuOpen && IsVisible)
        {
            _lastAutoHideUtc = DateTime.UtcNow;
            Hide();
        }
    }

    private void OnTargetDisplayChanged(object? sender, DisplayInfo display)
    {
        _hasBeenManuallyPositioned = false;
        if (IsVisible)
        {
            var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
                Left, Top, ActualWidth > 1 ? ActualWidth : 280, ActualHeight > 1 ? ActualHeight : 220, display, marginDip: 8.0);
            if (_hwnd != nint.Zero)
            {
                _overlayWindowService.MoveFloatingWindow(_hwnd, clampedLeft, clampedTop, display);
                _overlayWindowService.SetTopMost(_hwnd, topMost: true);
            }
        }
    }

    private void OnTogglePinClick(object sender, RoutedEventArgs e)
    {
        // Never changes window Left/Top — strictly toggles pinned behavior in-place.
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

        if (_viewModel.SelectedDisplay is { } display)
        {
            var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
                Left, Top, ActualWidth, ActualHeight, display.Info, marginDip: 8.0);
            _overlayWindowService.MoveFloatingWindow(_hwnd, clampedLeft, clampedTop, display.Info);
        }
    }

    private void OnSelectPenColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ColorRgba color })
        {
            _viewModel.PenColor = color;
            _viewModel.SelectPenCommand.Execute(null);
            HideIfNotPinned();
        }
    }

    private void OnSelectHighlighterColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ColorRgba color })
        {
            _viewModel.PenColor = color;
            _viewModel.SelectHighlighterCommand.Execute(null);
            HideIfNotPinned();
        }
    }

    private void OnSelectLaserColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ColorRgba color })
        {
            _viewModel.LaserColor = color;
            _viewModel.SelectLaserPointerCommand.Execute(null);
            HideIfNotPinned();
        }
    }

    private void OnSelectShapeTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ShapeKind kind })
        {
            _viewModel.SelectShapeCommand.Execute(kind);
            HideIfNotPinned();
        }
    }

    private void OnPlaceStampTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: StampGalleryItemViewModel itemVm })
        {
            _viewModel.PlaceStampCommand.Execute(itemVm.Stamp);
            HideIfNotPinned();
        }
        else if (sender is Button { Tag: CustomStamp stamp })
        {
            _viewModel.PlaceStampCommand.Execute(stamp);
            HideIfNotPinned();
        }
    }

    private void OnStampContextMenuOpened(object sender, RoutedEventArgs e)
    {
        _isContextMenuOpen = true;
    }

    private void OnStampContextMenuClosed(object sender, RoutedEventArgs e)
    {
        _isContextMenuOpen = false;
    }

    private void OnStampContextInsertClick(object sender, RoutedEventArgs e)
    {
        if (GetContextStampItem(sender) is { } itemVm)
        {
            _viewModel.PlaceStampCommand.Execute(itemVm.Stamp);
            HideIfNotPinned();
        }
    }

    private async void OnStampContextRenameClick(object sender, RoutedEventArgs e)
    {
        if (GetContextStampItem(sender) is not { } itemVm || _stampGalleryViewModel is null)
        {
            return;
        }

        var dialog = new StampNameDialog(
            defaultName: itemVm.Title,
            dialogTitle: "重命名图案",
            promptText: "请输入新的图案名称（同步后会更新到其他设备）：",
            confirmButtonText: "保存名称")
        {
            Owner = this
        };

        bool? confirmed;
        _isModalDialogOpen = true;
        try
        {
            confirmed = dialog.ShowDialog();
        }
        finally
        {
            _isModalDialogOpen = false;
        }

        if (confirmed != true)
        {
            return;
        }

        try
        {
            _viewModel.StatusMessage = $"正在重命名图案：{dialog.StampName}...";
            var result = await _stampGalleryViewModel.RenameStampAsync(itemVm, dialog.StampName);
            _viewModel.ReloadStamps();
            _viewModel.StatusMessage = result.Message;

            if (result.Status is SyncOperationStatus.Conflict or SyncOperationStatus.Failed)
            {
                ShowModalWarning("图案重命名提示", result.Message);
            }
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"重命名图案失败：{ex.Message}";
        }
    }

    private async void OnStampContextDeleteClick(object sender, RoutedEventArgs e)
    {
        if (GetContextStampItem(sender) is not { } itemVm || _stampGalleryViewModel is null)
        {
            return;
        }

        var confirmMessage = _stampGalleryViewModel.IsHttpsConnected
            ? $"确定要删除图案「{itemVm.Title}」吗？\n\n删除会同步到其他设备，已插入画布的笔迹不受影响。"
            : $"确定要删除本机图案「{itemVm.Title}」吗？\n\n已插入画布的笔迹不受影响。";

        MessageBoxResult choice;
        _isModalDialogOpen = true;
        try
        {
            choice = MessageBox.Show(
                this,
                confirmMessage,
                "删除图案确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
        }
        finally
        {
            _isModalDialogOpen = false;
        }

        if (choice != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            _viewModel.StatusMessage = $"正在删除图案：{itemVm.Title}...";
            var result = await _stampGalleryViewModel.DeleteStampAsync(itemVm);
            _viewModel.ReloadStamps();
            _viewModel.StatusMessage = result.Message;

            if (result.Status is SyncOperationStatus.Conflict or SyncOperationStatus.Failed)
            {
                ShowModalWarning("图案删除提示", result.Message);
            }
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"删除图案失败：{ex.Message}";
        }
    }

    private async void OnStampContextRetrySyncClick(object sender, RoutedEventArgs e)
    {
        if (GetContextStampItem(sender) is not { } itemVm || _stampGalleryViewModel is null)
        {
            return;
        }

        try
        {
            await _stampGalleryViewModel.RetrySyncCommand.ExecuteAsync(itemVm);
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"重试同步失败：{ex.Message}";
        }
    }

    private void ShowModalWarning(string title, string message)
    {
        _isModalDialogOpen = true;
        try
        {
            MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isModalDialogOpen = false;
        }
    }

    private static StampGalleryItemViewModel? GetContextStampItem(object sender)
    {
        if (sender is MenuItem menuItem)
        {
            if (menuItem.DataContext is StampGalleryItemViewModel directItem)
            {
                return directItem;
            }

            if (menuItem.Parent is ContextMenu { PlacementTarget: FrameworkElement target } &&
                target.DataContext is StampGalleryItemViewModel targetItem)
            {
                return targetItem;
            }
        }

        return null;
    }

    private void TriggerShapeGalleryRefresh()
    {
        if (_stampGalleryViewModel is null)
        {
            return;
        }

        _ = RefreshShapeGallerySafeAsync();
    }

    private async Task RefreshShapeGallerySafeAsync()
    {
        if (_stampGalleryViewModel is null)
        {
            return;
        }

        try
        {
            await _stampGalleryViewModel.RefreshOnPanelOpenedAsync();
        }
        catch
        {
            // Errors are surfaced via StampGalleryViewModel.StatusText.
        }
    }

    private void OnSelectRangeEraserClick(object sender, RoutedEventArgs e)
    {
        _viewModel.UseStrokeEraser = false;
        _viewModel.SelectEraserCommand.Execute(null);
        HideIfNotPinned();
    }

    private void OnSelectStrokeEraserClick(object sender, RoutedEventArgs e)
    {
        _viewModel.UseStrokeEraser = true;
        _viewModel.SelectEraserCommand.Execute(null);
        HideIfNotPinned();
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
    {
        _isPinned = false;
        _hasBeenManuallyPositioned = false;
        UpdatePinVisual();
        Hide();
    }
}
