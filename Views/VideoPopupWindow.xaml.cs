using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BambuMonitor.Views;

public partial class VideoPopupWindow : Window
{
    private BitmapImage? _originalImage;
    private double _scaleFactor = 1.0;

    public VideoPopupWindow(BitmapImage frame)
    {
        InitializeComponent();
        UpdateFrame(frame);
        // 窗口加载并完成布局后再按窗口大小计算初始缩放
        Loaded += (_, _) => FitToWindow();
    }

    /// <summary>
    /// 打开时自动将画面缩放到刚好适配窗口大小（等比缩放，保持纵横比）
    /// </summary>
    private void FitToWindow()
    {
        if (_originalImage == null) return;
        var availW = VideoScroll.ActualWidth;
        var availH = VideoScroll.ActualHeight;
        if (availW <= 0 || availH <= 0) return;

        var scaleX = availW / _originalImage.PixelWidth;
        var scaleY = availH / _originalImage.PixelHeight;
        var fit = Math.Clamp(Math.Min(scaleX, scaleY), 0.25, 4.0);

        _scaleFactor = fit;
        ApplyZoom();
    }

    public void UpdateFrame(BitmapImage frame)
    {
        _originalImage = frame;
        ApplyZoom();
    }

    private void OnZoomIn(object sender, RoutedEventArgs e)
    {
        _scaleFactor = Math.Min(_scaleFactor * 1.25, 4.0);
        ApplyZoom();
    }

    private void OnZoomOut(object sender, RoutedEventArgs e)
    {
        _scaleFactor = Math.Max(_scaleFactor / 1.25, 0.25);
        ApplyZoom();
    }

    private void OnZoomReset(object sender, RoutedEventArgs e)
    {
        _scaleFactor = 1.0;
        ApplyZoom();
    }

    private void ApplyZoom()
    {
        if (_originalImage == null) return;

        var transformed = new TransformedBitmap(_originalImage, new ScaleTransform(_scaleFactor, _scaleFactor));
        VideoImage.Source = transformed;
        ZoomLabel.Text = $"{(int)(_scaleFactor * 100)}%";
    }
}
