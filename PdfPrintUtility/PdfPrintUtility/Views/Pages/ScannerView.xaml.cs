using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PdfPrintUtility.Models;
using PdfPrintUtility.Services;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Wpf.Ui.Controls;

namespace PdfPrintUtility.Views.Pages
{
    public partial class ScannerView : UserControl
    {
        private enum CropDragMode { None, DrawNew, Move, ResizeNW, ResizeNE, ResizeSW, ResizeSE }

        private readonly AppStateService _appState;
        private readonly SettingsData _settingsData;
        private readonly ObservableCollection<ScannedPage> _pages = new ObservableCollection<ScannedPage>();
        private System.Windows.Point _startPoint;
        private System.Windows.Point _anchorPoint;
        private System.Windows.Vector _moveOffset;
        private System.Windows.Size _moveBoxSize;
        private CropDragMode _dragMode = CropDragMode.None;
        private double _zoomLevel = 1.0;

        public ScannerView(AppStateService appState, SettingsData settingsData)
        {
            InitializeComponent();
            _appState = appState;
            _settingsData = settingsData;
            PagesListBox.ItemsSource = _pages;
        }

        private void AddPage(string filePath)
        {
            _pages.Add(new ScannedPage { ImagePath = filePath, PageName = $"Page {_pages.Count + 1}" });
            EmptyScanState.Visibility = Visibility.Collapsed;
            PagesListBox.SelectedIndex = _pages.Count - 1;
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;
            foreach (string path in dropped)
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (File.Exists(path) && Array.Exists(PrintManager.ImageExtensions, x => x == ext))
                    AddPage(path);
            }
        }

        private void ImportImageBtn_Click(object sender, RoutedEventArgs e)
        {
            const string filter = "Images (*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff)|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff";
            string[]? selected = FileDialogHelper.OpenMultipleFiles(this, "Load Document or Photo Image", filter);
            if (selected == null) return;
            foreach (string f in selected) AddPage(f);
        }

        private ScanPageSize GetSelectedScanSize()
        {
            string tag = (ScanSizeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Auto";
            return Enum.TryParse(tag, out ScanPageSize size) ? size : ScanPageSize.Auto;
        }

        private void ScanBtn_Click(object sender, RoutedEventArgs e)
        {
            int dpi = int.TryParse((DpiComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int d) ? d : 300;
            int mode = int.TryParse((ColourModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int m) ? m : 4;
            ScanPageSize size = GetSelectedScanSize();

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                string? path = ScannerService.ScanDocument(dpi, mode, size);
                if (!string.IsNullOrEmpty(path)) AddPage(path);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void PagesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
            => DisplayPagePreview(PagesListBox.SelectedItem as ScannedPage);

        private void DisplayPagePreview(ScannedPage? page)
        {
            if (page == null || string.IsNullOrWhiteSpace(page.ImagePath) || !File.Exists(page.ImagePath))
            {
                PreviewImage.Source = null;
                CropRectangle.Visibility = Visibility.Collapsed;
                CropBtnText.Text = "Crop Box";
                SetPageActionButtons(false);
                MetaInfoLabel.Text = "Ready";
                EmptyScanState.Visibility = _pages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(page.ImagePath);
                var bmp = new BitmapImage();
                using (var ms = new MemoryStream(bytes))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                }
                bmp.Freeze();

                PreviewImage.Source = bmp;
                EmptyScanState.Visibility = Visibility.Collapsed;
                ClearCropSelection();
                SetPageActionButtons(true);

                long kb = bytes.LongLength / 1024;
                MetaInfoLabel.Text = $"{bmp.PixelWidth} × {bmp.PixelHeight} px · {kb} KB  (Drag on image or click Crop Box)";
            }
            catch { }
        }

        private void SetPageActionButtons(bool enabled)
        {
            RotateBtn.IsEnabled = enabled;
            CleanDocBtn.IsEnabled = enabled;
            AiCropBtn.IsEnabled = enabled;
            AutoCropBtn.IsEnabled = enabled;
            EnhanceBtn.IsEnabled = enabled;
            CropBtn.IsEnabled = enabled;
            TileCopiesBtn.IsEnabled = enabled;

            bool hasPages = _pages.Count > 0;
            ClearPagesBtn.IsEnabled = hasPages;
            SaveImgBtn.IsEnabled = hasPages;
            SavePdfBtn.IsEnabled = hasPages;
            SaveWordBtn.IsEnabled = hasPages;
            SendPrintBtn.IsEnabled = hasPages;
        }

        private void ClearCropSelection()
        {
            CropRectangle.Visibility = Visibility.Collapsed;
            CropRectangle.Width = 0;
            CropRectangle.Height = 0;
            CropBtnText.Text = "Crop Box";
            CropCanvas.Cursor = Cursors.Cross;
        }

        private void RenumberPages()
        {
            for (int i = 0; i < _pages.Count; i++)
                _pages[i].PageName = $"Page {i + 1}";
        }

        private void MovePage(object sender, int delta)
        {
            if (sender is not FrameworkElement { Tag: ScannedPage page }) return;
            int idx = _pages.IndexOf(page);
            int target = idx + delta;
            if (idx < 0 || target < 0 || target >= _pages.Count) return;
            _pages.Move(idx, target);
            RenumberPages();
            PagesListBox.SelectedIndex = target;
        }

        private void MovePageUpBtn_Click(object sender, RoutedEventArgs e) => MovePage(sender, -1);
        private void MovePageDownBtn_Click(object sender, RoutedEventArgs e) => MovePage(sender, +1);

        private void RemovePageBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: ScannedPage page })
            {
                _pages.Remove(page);
                RenumberPages();
                if (_pages.Count == 0)
                {
                    EmptyScanState.Visibility = Visibility.Visible;
                    DisplayPagePreview(null);
                }
            }
        }

        private void ClearPagesBtn_Click(object sender, RoutedEventArgs e)
        {
            _pages.Clear();
            DisplayPagePreview(null);
        }

        private void RefreshSelectedPage(string newPath, ScannedPage page)
        {
            page.ImagePath = newPath; // Updates Thumbnail cleanly via PropertyChanged without resetting ListBox containers
            DisplayPagePreview(page);
        }

        private void RotateBtn_Click(object sender, RoutedEventArgs e)
        {
            if (PagesListBox.SelectedItem is ScannedPage page && PreviewImage.Source is BitmapSource src)
                RefreshSelectedPage(ScannerImageHelper.Rotate90Clockwise(src), page);
        }

        private async void AiCropBtn_Click(object sender, RoutedEventArgs e)
        {
            if (PagesListBox.SelectedItem is not ScannedPage page) return;

            if (string.IsNullOrWhiteSpace(_settingsData.GeminiApiKey))
            {
                _appState.ShowToast("API Key Needed", "Configure your free Gemini API key in Settings to use AI Photo Crop.", ControlAppearance.Caution);
                _appState.NavigateTo("Settings");
                return;
            }

            AiCropBtn.IsEnabled = false;
            Mouse.OverrideCursor = Cursors.Wait;
            MetaInfoLabel.Text = "AI detecting photo & orientation...";
            try
            {
                var detected = await GeminiPhotoService.DetectPassportPhotoAsync(
                    page.ImagePath, _settingsData.GeminiApiKey, _settingsData.GeminiModel);

                if (!detected.Found)
                {
                    _appState.ShowToast("No Photo Detected", "AI could not locate a portrait photo—try dragging a crop box manually.", ControlAppearance.Caution);
                    return;
                }

                string croppedPath = await System.Threading.Tasks.Task.Run(() =>
                    ScannerImageHelper.CropAndRotateFromNormalizedBox(
                        page.ImagePath,
                        detected.YMin,
                        detected.XMin,
                        detected.YMax,
                        detected.XMax,
                        detected.ClockwiseRotationNeeded));

                RefreshSelectedPage(croppedPath, page);
                string rotNote = detected.ClockwiseRotationNeeded != 0
                    ? $" & rotated {detected.ClockwiseRotationNeeded}°"
                    : string.Empty;
                _appState.ShowToast("AI Photo Crop Complete", $"Cropped photo cleanly{rotNote}.", ControlAppearance.Success);
            }
            catch (Exception ex)
            {
                _appState.ShowToast("AI Crop Failed", ex.Message, ControlAppearance.Danger);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                AiCropBtn.IsEnabled = PagesListBox.SelectedItem != null;
            }
        }

        private void AutoCropBtn_Click(object sender, RoutedEventArgs e)
        {
            if (PagesListBox.SelectedItem is not ScannedPage page) return;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                string? cropped = ScannerImageHelper.AutoCropBorders(page.ImagePath);
                if (cropped != null) RefreshSelectedPage(cropped, page);
                else _appState.ShowToast("Already Tightly Cropped", "No extra white border was detected.", ControlAppearance.Info);
            }
            catch (Exception ex)
            {
                _appState.ShowToast("Auto Crop Failed", ex.Message, ControlAppearance.Danger);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private async void CleanDocBtn_Click(object sender, RoutedEventArgs e)
            => await RunPageImageProcessAsync(CleanDocBtn, ScannerImageHelper.CleanDocumentPage,
                "Document Cleaned", "Whitened paper background and sharpened text/stamps.", "Doc Clean Failed");

        private async void EnhanceBtn_Click(object sender, RoutedEventArgs e)
            => await RunPageImageProcessAsync(EnhanceBtn, ScannerImageHelper.EnhanceScannedPhoto,
                "Photo Enhanced", "Applied auto-levels & brightness polish.", "Enhance Failed");

        private async System.Threading.Tasks.Task RunPageImageProcessAsync(
            System.Windows.Controls.Button triggerBtn,
            Func<string, string> processor,
            string successTitle,
            string successMessage,
            string errorTitle)
        {
            if (PagesListBox.SelectedItem is not ScannedPage page) return;
            Mouse.OverrideCursor = Cursors.Wait;
            triggerBtn.IsEnabled = false;
            try
            {
                string outPath = await System.Threading.Tasks.Task.Run(() => processor(page.ImagePath));
                RefreshSelectedPage(outPath, page);
                _appState.ShowToast(successTitle, successMessage, ControlAppearance.Success);
            }
            catch (Exception ex)
            {
                _appState.ShowToast(errorTitle, ex.Message, ControlAppearance.Danger);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                triggerBtn.IsEnabled = PagesListBox.SelectedItem != null;
            }
        }

        private (double W, double H) GetPreviewDipSize()
        {
            if (PreviewImage.ActualWidth > 0 && PreviewImage.ActualHeight > 0)
                return (PreviewImage.ActualWidth, PreviewImage.ActualHeight);
            if (PreviewImage.Source is BitmapSource src)
                return (src.Width, src.Height);
            return (0, 0);
        }

        private void CropBtn_Click(object sender, RoutedEventArgs e)
        {
            if (PagesListBox.SelectedItem is not ScannedPage page || PreviewImage.Source is not BitmapSource src) return;

            bool hasValidBox = CropRectangle.Visibility == Visibility.Visible &&
                               CropRectangle.Width > 10 &&
                               CropRectangle.Height > 10;

            if (!hasValidBox)
            {
                var (imgW, imgH) = GetPreviewDipSize();
                if (imgW <= 0 || imgH <= 0) return;

                double w = Math.Max(20, imgW * 0.5);
                double h = Math.Max(20, imgH * 0.5);
                Canvas.SetLeft(CropRectangle, (imgW - w) / 2.0);
                Canvas.SetTop(CropRectangle, (imgH - h) / 2.0);
                CropRectangle.Width = w;
                CropRectangle.Height = h;
                CropRectangle.Visibility = Visibility.Visible;
                CropBtnText.Text = "Apply Crop";
                MetaInfoLabel.Text = "Drag box or corners to adjust, right-click to cancel, or click Apply Crop";
                return;
            }

            double dipW = PreviewImage.ActualWidth > 0 ? PreviewImage.ActualWidth : src.Width;
            double dipH = PreviewImage.ActualHeight > 0 ? PreviewImage.ActualHeight : src.Height;
            double scaleX = src.PixelWidth / dipW;
            double scaleY = src.PixelHeight / dipH;
            int px = Math.Max(0, (int)(Canvas.GetLeft(CropRectangle) * scaleX));
            int py = Math.Max(0, (int)(Canvas.GetTop(CropRectangle) * scaleY));
            int pw = (int)(CropRectangle.Width * scaleX);
            int ph = (int)(CropRectangle.Height * scaleY);

            if (pw > 0 && ph > 0)
            {
                RefreshSelectedPage(ScannerImageHelper.CropRegion(src, px, py, pw, ph), page);
                _appState.ShowToast("Cropped", $"Cropped selection ({pw} × {ph} px).", ControlAppearance.Success);
            }
        }

        private void TileCopiesBtn_Click(object sender, RoutedEventArgs e)
        {
            if (PagesListBox.SelectedItem is not ScannedPage page) return;
            if (!int.TryParse(TileCopiesBox.Text, out int copies) || copies < 1 || copies > 200)
            {
                _appState.ShowToast("Invalid Copies", "Enter a number between 1 and 200.", ControlAppearance.Caution);
                return;
            }

            string presetTag = (TilePresetComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Passport35x45";
            PassportTilePreset preset = Enum.TryParse(presetTag, out PassportTilePreset parsed)
                ? parsed
                : PassportTilePreset.Passport35x45;
            bool cutBorders = CutBordersCheckBox.IsChecked == true;

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                var (tilePath, placedCount) = ScannerImageHelper.CreateA4TileSheet(page.ImagePath, copies, preset, cutBorders);
                int origIdx = PagesListBox.SelectedIndex;
                AddPage(tilePath);
                PagesListBox.SelectedIndex = origIdx;

                string msg = placedCount < copies
                    ? $"Placed {placedCount} of {copies} (max per A4 sheet) as Page {_pages.Count}."
                    : $"Created A4 sheet with {placedCount} exact-size photos as Page {_pages.Count}.";
                _appState.ShowToast("A4 Tile Sheet Ready", msg, ControlAppearance.Success);
            }
            catch (Exception ex)
            {
                _appState.ShowToast("Tile Failed", ex.Message, ControlAppearance.Danger);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void SaveImgBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_pages.Count == 0) return;
            using var fbd = new System.Windows.Forms.FolderBrowserDialog();
            if (fbd.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

            for (int i = 0; i < _pages.Count; i++)
            {
                string ext = Path.GetExtension(_pages[i].ImagePath);
                File.Copy(_pages[i].ImagePath, Path.Combine(fbd.SelectedPath, $"ScannedPage_{i + 1}{ext}"), true);
            }
            _appState.ShowToast("Images Saved", $"Exported {_pages.Count} image(s).", ControlAppearance.Success);
        }

        private void SavePdfBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_pages.Count == 0) return;
            var sfd = new SaveFileDialog { Filter = "PDF Files (*.pdf)|*.pdf", FileName = "ScannedDocument.pdf" };
            if (sfd.ShowDialog() != true) return;

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                ScannerImageHelper.ExportScannedPdf(_pages.Select(p => p.ImagePath).ToList(), sfd.FileName, GetSelectedScanSize());
                _appState.ShowToast("PDF Saved", $"Saved {Path.GetFileName(sfd.FileName)} ({_pages.Count} page(s)).", ControlAppearance.Success);
            }
            catch (Exception ex)
            {
                _appState.ShowToast("Save PDF Failed", ex.Message, ControlAppearance.Danger);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void SaveWordBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_pages.Count == 0) return;
            _appState.AddFiles(_pages.Select(p => p.ImagePath));
            _appState.NavigateTo("Word");
        }

        private void AddToPrintBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_pages.Count == 0) return;
            _appState.AddFiles(_pages.Select(p => p.ImagePath));
            _appState.NavigateTo("Print");
        }

        private void ZoomInBtn_Click(object sender, RoutedEventArgs e) => ApplyZoom(_zoomLevel * 1.25);
        private void ZoomOutBtn_Click(object sender, RoutedEventArgs e) => ApplyZoom(_zoomLevel * 0.8);
        private void ZoomFitBtn_Click(object sender, RoutedEventArgs e) => ApplyZoom(1.0);

        private void PreviewScroller_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                ApplyZoom(e.Delta > 0 ? _zoomLevel * 1.15 : _zoomLevel / 1.15);
            }
        }

        private void ApplyZoom(double newZoom)
        {
            _zoomLevel = Math.Clamp(newZoom, 0.1, 8.0);
            PreviewZoom.ScaleX = _zoomLevel;
            PreviewZoom.ScaleY = _zoomLevel;
            ZoomLabel.Text = $"{(int)Math.Round(_zoomLevel * 100)}%";
        }

        private CropDragMode HitTestCropHandle(System.Windows.Point pos)
        {
            if (CropRectangle.Visibility != Visibility.Visible || CropRectangle.Width <= 10 || CropRectangle.Height <= 10)
                return CropDragMode.DrawNew;

            double left = Canvas.GetLeft(CropRectangle);
            double top = Canvas.GetTop(CropRectangle);
            double right = left + CropRectangle.Width;
            double bottom = top + CropRectangle.Height;
            double tol = Math.Max(10.0, 14.0 / _zoomLevel);

            if (Math.Abs(pos.X - left) <= tol && Math.Abs(pos.Y - top) <= tol) return CropDragMode.ResizeNW;
            if (Math.Abs(pos.X - right) <= tol && Math.Abs(pos.Y - top) <= tol) return CropDragMode.ResizeNE;
            if (Math.Abs(pos.X - left) <= tol && Math.Abs(pos.Y - bottom) <= tol) return CropDragMode.ResizeSW;
            if (Math.Abs(pos.X - right) <= tol && Math.Abs(pos.Y - bottom) <= tol) return CropDragMode.ResizeSE;
            if (pos.X >= left && pos.X <= right && pos.Y >= top && pos.Y <= bottom) return CropDragMode.Move;

            return CropDragMode.DrawNew;
        }

        private void PreviewImage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (PreviewImage.Source == null) return;
            System.Windows.Point pos = e.GetPosition(CropCanvas);
            _dragMode = HitTestCropHandle(pos);

            double left = Canvas.GetLeft(CropRectangle);
            double top = Canvas.GetTop(CropRectangle);
            double right = left + CropRectangle.Width;
            double bottom = top + CropRectangle.Height;

            if (_dragMode == CropDragMode.Move)
            {
                _moveOffset = new System.Windows.Vector(pos.X - left, pos.Y - top);
                _moveBoxSize = new System.Windows.Size(CropRectangle.Width, CropRectangle.Height);
            }
            else if (_dragMode is CropDragMode.ResizeNW or CropDragMode.ResizeNE or CropDragMode.ResizeSW or CropDragMode.ResizeSE)
            {
                _anchorPoint = _dragMode switch
                {
                    CropDragMode.ResizeNW => new System.Windows.Point(right, bottom),
                    CropDragMode.ResizeNE => new System.Windows.Point(left, bottom),
                    CropDragMode.ResizeSW => new System.Windows.Point(right, top),
                    _ => new System.Windows.Point(left, top)
                };
            }
            else
            {
                _startPoint = pos;
                Canvas.SetLeft(CropRectangle, _startPoint.X);
                Canvas.SetTop(CropRectangle, _startPoint.Y);
                CropRectangle.Width = 0;
                CropRectangle.Height = 0;
                CropRectangle.Visibility = Visibility.Visible;
                CropBtnText.Text = "Crop Box";
            }

            CropCanvas.CaptureMouse();
        }

        private void PreviewImage_MouseMove(object sender, MouseEventArgs e)
        {
            if (PreviewImage.Source == null) return;
            System.Windows.Point pos = e.GetPosition(CropCanvas);

            if (_dragMode == CropDragMode.None)
            {
                CropDragMode hover = HitTestCropHandle(pos);
                CropCanvas.Cursor = hover switch
                {
                    CropDragMode.ResizeNW or CropDragMode.ResizeSE => Cursors.SizeNWSE,
                    CropDragMode.ResizeNE or CropDragMode.ResizeSW => Cursors.SizeNESW,
                    CropDragMode.Move => Cursors.SizeAll,
                    _ => Cursors.Cross
                };
                return;
            }

            var (imgW, imgH) = GetPreviewDipSize();
            if (imgW <= 0 || imgH <= 0) return;

            if (_dragMode == CropDragMode.Move)
            {
                double nx = Math.Clamp(pos.X - _moveOffset.X, 0, Math.Max(0, imgW - _moveBoxSize.Width));
                double ny = Math.Clamp(pos.Y - _moveOffset.Y, 0, Math.Max(0, imgH - _moveBoxSize.Height));
                Canvas.SetLeft(CropRectangle, nx);
                Canvas.SetTop(CropRectangle, ny);
                return;
            }

            System.Windows.Point origin = _dragMode == CropDragMode.DrawNew ? _startPoint : _anchorPoint;
            double cx = Math.Clamp(pos.X, 0, imgW);
            double cy = Math.Clamp(pos.Y, 0, imgH);
            double x = Math.Min(cx, origin.X);
            double y = Math.Min(cy, origin.Y);
            double w = Math.Max(0, Math.Abs(cx - origin.X));
            double h = Math.Max(0, Math.Abs(cy - origin.Y));

            Canvas.SetLeft(CropRectangle, x);
            Canvas.SetTop(CropRectangle, y);
            CropRectangle.Width = w;
            CropRectangle.Height = h;
        }

        private void PreviewImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragMode == CropDragMode.None) return;
            _dragMode = CropDragMode.None;
            CropCanvas.ReleaseMouseCapture();

            if (CropRectangle.Width > 10 && CropRectangle.Height > 10)
            {
                CropRectangle.Visibility = Visibility.Visible;
                CropBtnText.Text = "Apply Crop";
            }
            else
            {
                ClearCropSelection();
            }
        }

        private void CropCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
            => ClearCropSelection();
    }
}
