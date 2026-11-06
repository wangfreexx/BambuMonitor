using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace BambuMonitor.Views;

public partial class VideoPopupWindow : Window
{
    private BitmapImage? _currentFrame;
    private double _scaleFactor = 1.0;

    // 默认自动适配窗口；用户手动缩放后暂停自适应，点「适应窗口」可恢复
    private bool _autoFit = true;

    public VideoPopupWindow(BitmapImage frame)
    {
        InitializeComponent();
        // 传入的这一帧只用于立刻出画面，后续帧由 MainViewModel 持续调用 UpdateFrame
        UpdateFrame(frame);
        // 窗口完成布局后才能拿到可视区域尺寸，此时再计算一次初始缩放
        Loaded += (_, _) => FitToWindow();
    }

    /// <summary>
    /// 窗口尺寸变化时，只要还处于自动模式就重新等比适配
    /// </summary>
    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_autoFit) FitToWindow();
    }

    /// <summary>
    /// 按当前可视区域等比缩放画面（保持纵横比，不裁切、不拉伸）
    /// </summary>
    private void FitToWindow()
    {
        if (_currentFrame == null) return;

        // 自动模式下滚动条为 Disabled，ActualWidth/Height 就是完整可视区域
        var availW = VideoScroll.ActualWidth;
        var availH = VideoScroll.ActualHeight;
        if (availW <= 0 || availH <= 0 ||
            _currentFrame.PixelWidth <= 0 || _currentFrame.PixelHeight <= 0) return;

        var fit = Math.Min(availW / _currentFrame.PixelWidth, availH / _currentFrame.PixelHeight);
        // 不设 0.25 下限：1080p 画面放进小窗口时需要的比例会小于 0.25
        _scaleFactor = Math.Clamp(fit, 0.02, 16.0);
        ApplyZoom();
    }

    /// <summary>
    /// 由 MainViewModel 在每一帧到达时调用，保证弹出窗口显示实时画面而不是快照
    /// </summary>
    public void UpdateFrame(BitmapImage frame)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => UpdateFrame(frame)));
            return;
        }

        var resolutionChanged = _currentFrame == null ||
            _currentFrame.PixelWidth != frame.PixelWidth ||
            _currentFrame.PixelHeight != frame.PixelHeight;

        _currentFrame = frame;
        // 只替换 Source，缩放交给 LayoutTransform，避免每帧重建 TransformedBitmap
        VideoImage.Source = frame;
        Placeholder.Visibility = Visibility.Collapsed;

        if (_autoFit && resolutionChanged) FitToWindow();
        else UpdateZoomLabel();
    }

    /// <summary>
    /// 视频流停止时清空画面，避免停留在最后一帧看起来像「卡住了」
    /// </summary>
    public void ClearFrame()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(ClearFrame));
            return;
        }
        _currentFrame = null;
        VideoImage.Source = null;
        Placeholder.Visibility = Visibility.Visible;
        ZoomLabel.Text = "无信号";
    }

    private void OnZoomIn(object sender, RoutedEventArgs e)
    {
        _autoFit = false;
        _scaleFactor = Math.Min(_scaleFactor * 1.25, 4.0);
        ApplyZoom();
    }

    private void OnZoomOut(object sender, RoutedEventArgs e)
    {
        _autoFit = false;
        _scaleFactor = Math.Max(_scaleFactor / 1.25, 0.25);
        ApplyZoom();
    }

    private void OnZoomReset(object sender, RoutedEventArgs e)
    {
        _autoFit = false;
        _scaleFactor = 1.0;
        ApplyZoom();
    }

    private void OnFitToWindow(object sender, RoutedEventArgs e)
    {
        _autoFit = true;
        FitToWindow();
    }

    private void ApplyZoom()
    {
        if (_currentFrame == null) return;

        ImageScale.ScaleX = _scaleFactor;
        ImageScale.ScaleY = _scaleFactor;

        // 自动模式下画面刚好装得下，禁用滚动条；手动放大后允许滚动查看
        var bars = _autoFit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        VideoScroll.HorizontalScrollBarVisibility = bars;
        VideoScroll.VerticalScrollBarVisibility = bars;

        UpdateZoomLabel();
    }

    private void UpdateZoomLabel()
    {
        ZoomLabel.Text = _autoFit
            ? $"适应窗口 ({_scaleFactor * 100:0}%)"
            : $"{_scaleFactor * 100:0}%";
    }
}
