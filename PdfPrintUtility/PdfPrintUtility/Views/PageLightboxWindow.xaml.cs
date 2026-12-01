using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using PdfPrintUtility.Models;
using PdfPrintUtility.Services;

namespace PdfPrintUtility.Views
{
    /// <summary>
    /// Full-screen lightbox preview for inspecting, zooming, rotating, or removing pages
    /// directly inside Merge &amp; Arrange without leaving the workflow.
    /// </summary>
    public partial class PageLightboxWindow : Window
    {
        private readonly ObservableCollection<PdfPageItem> _pages;
        private readonly Action<PdfPageItem> _onRotateRequested;
        private readonly Action<PdfPageItem> _onDeleteRequested;
        private int _currentIndex;
        private double _zoomScale = 1.0;
        private bool _isFitMode = true;
        private CancellationTokenSource? _renderCts;

        public PageLightboxWindow(
            ObservableCollection<PdfPageItem> pages,
            int startIndex,
            Action<PdfPageItem> onRotateRequested,
            Action<PdfPageItem> onDeleteRequested)
        {
            InitializeComponent();
            _pages = pages;
            _currentIndex = Math.Clamp(startIndex, 0, Math.Max(0, pages.Count - 1));
            _onRotateRequested = onRotateRequested;
            _onDeleteRequested = onDeleteRequested;

            Loaded += async (_, _) => await DisplayCurrentPageAsync();
            SizeChanged += (_, _) => { if (_isFitMode) ApplyZoomLayout(); };
        }

        private async Task DisplayCurrentPageAsync()
        {
            if (_pages.Count == 0)
            {
                Close();
                return;
            }

            _currentIndex = Math.Clamp(_currentIndex, 0, _pages.Count - 1);
            var item = _pages[_currentIndex];

            DocAccentDot.Background = item.AccentBrush;
            PositionBadgeText.Text = $"#{_currentIndex + 1} of {_pages.Count}";
            FileNameText.Text = item.SourceFileName;
            MetaInfoText.Text = $"Original Page {item.SourcePageIndex + 1}" +
                                (item.HasRotation ? $" · Rotated {item.Rotation}°" : " · 0° rotation");

            PrevBtn.IsEnabled = _currentIndex > 0;
            PrevBtn.Opacity = _currentIndex > 0 ? 1.0 : 0.35;
            NextBtn.IsEnabled = _currentIndex < _pages.Count - 1;
            NextBtn.Opacity = _currentIndex < _pages.Count - 1 ? 1.0 : 0.35;

            // Show thumbnail immediately so there is zero blank frame while HD renders
            PageImage.Source = item.Thumbnail;
            ApplyZoomLayout();

            _renderCts?.Cancel();
            _renderCts = new CancellationTokenSource();
            var ct = _renderCts.Token;

            HdLoadingBadge.Visibility = Visibility.Visible;
            string path = item.SourceFilePath;
            int pageIdx = item.SourcePageIndex;
            int rotation = item.Rotation;

            BitmapSource? hd = await Task.Run(() =>
            {
                if (ct.IsCancellationRequested) return null;
                try { return PdfRenderHelper.RenderPageFromFile(path, pageIdx, rotation, dpi: 200f); }
                catch { return null; }
            }, ct);

            if (ct.IsCancellationRequested) return;
            HdLoadingBadge.Visibility = Visibility.Collapsed;

            if (hd != null)
            {
                PageImage.Source = hd;
                ApplyZoomLayout();
            }
        }

        private void ApplyZoomLayout()
        {
            if (PageImage.Source is not BitmapSource src) return;

            if (_isFitMode)
            {
                double maxW = Math.Max(320, ActualWidth - 220);
                double maxH = Math.Max(320, ActualHeight - 210);
                double ratio = Math.Min(maxW / src.PixelWidth, maxH / src.PixelHeight);
                PageImage.Width = src.PixelWidth * ratio;
                PageImage.Height = src.PixelHeight * ratio;
                ZoomLabelBtn.Content = "Fit";
            }
            else
            {
                double baseScale = Math.Max(320, ActualHeight - 210) / src.PixelHeight;
                double factor = baseScale * _zoomScale;
                PageImage.Width = src.PixelWidth * factor;
                PageImage.Height = src.PixelHeight * factor;
                ZoomLabelBtn.Content = $"{Math.Round(_zoomScale * 100)}%";
            }
        }

        private async void PrevBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentIndex <= 0) return;
            _currentIndex--;
            await DisplayCurrentPageAsync();
        }

        private async void NextBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentIndex >= _pages.Count - 1) return;
            _currentIndex++;
            await DisplayCurrentPageAsync();
        }

        private async void RotateBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentIndex < 0 || _currentIndex >= _pages.Count) return;
            var item = _pages[_currentIndex];
            _onRotateRequested(item);
            await DisplayCurrentPageAsync();
        }

        private async void DeleteBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentIndex < 0 || _currentIndex >= _pages.Count) return;
            var item = _pages[_currentIndex];
            _onDeleteRequested(item);
            if (_pages.Count == 0)
            {
                Close();
                return;
            }
            if (_currentIndex >= _pages.Count)
                _currentIndex = _pages.Count - 1;
            await DisplayCurrentPageAsync();
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e)
        {
            _isFitMode = false;
            _zoomScale = Math.Min(3.5, _zoomScale + 0.25);
            ApplyZoomLayout();
        }

        private void ZoomOut_Click(object sender, RoutedEventArgs e)
        {
            _isFitMode = false;
            _zoomScale = Math.Max(0.4, _zoomScale - 0.25);
            ApplyZoomLayout();
        }

        private void ZoomFit_Click(object sender, RoutedEventArgs e)
        {
            _isFitMode = true;
            _zoomScale = 1.0;
            ApplyZoomLayout();
        }

        private void PreviewScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            e.Handled = true;
            if (e.Delta > 0) ZoomIn_Click(sender, e);
            else ZoomOut_Click(sender, e);
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    Close();
                    e.Handled = true;
                    break;
                case Key.Left:
                    PrevBtn_Click(sender, e);
                    e.Handled = true;
                    break;
                case Key.Right:
                    NextBtn_Click(sender, e);
                    e.Handled = true;
                    break;
                case Key.R:
                    RotateBtn_Click(sender, e);
                    e.Handled = true;
                    break;
                case Key.Delete:
                    DeleteBtn_Click(sender, e);
                    e.Handled = true;
                    break;
                case Key.Add:
                case Key.OemPlus:
                    ZoomIn_Click(sender, e);
                    e.Handled = true;
                    break;
                case Key.Subtract:
                case Key.OemMinus:
                    ZoomOut_Click(sender, e);
                    e.Handled = true;
                    break;
                case Key.D0:
                case Key.NumPad0:
                    ZoomFit_Click(sender, e);
                    e.Handled = true;
                    break;
            }
        }

        private void Backdrop_MouseDown(object sender, MouseButtonEventArgs e) => Close();
        private void ImageCard_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
        private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
    }
}
