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
