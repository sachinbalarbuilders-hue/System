using System;
using System.Collections.Specialized;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using PdfiumViewer;
using PdfPrintUtility.Models;
using PdfPrintUtility.Services;
using Wpf.Ui.Controls;

namespace PdfPrintUtility.Views.Pages
{
    public partial class PrintQueueView : UserControl
    {
        private readonly AppStateService _appState;
        private readonly SettingsData _settingsData;
        private readonly SemaphoreSlim _renderLock = new SemaphoreSlim(1, 1);

        private PdfDocument? _previewDoc;
        private int _previewPage;
        private int _previewPageCount;
        private string? _previewFilePath;
        private DispatcherTimer? _renderDebounce;
        private int _renderGeneration;

        public PrintQueueView(AppStateService appState, SettingsData settingsData)
        {
            InitializeComponent();
            _appState = appState;
            _settingsData = settingsData;

            FilesListBox.ItemsSource = _appState.SharedFiles;
            _appState.SharedFiles.CollectionChanged += SharedFiles_CollectionChanged;

            LoadPrinters();
            LoadProfiles();
            UpdateQueueCount();
        }

        public void SyncOnSelection()
        {
            if (FilesListBox.SelectedIndex == -1 && _appState.SharedFiles.Count > 0)
            {
                FilesListBox.SelectedIndex = 0;
            }
            UpdateQueueCount();
        }

        private void SharedFiles_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            UpdateQueueCount();
            if (_previewFilePath != null && !_appState.SharedFiles.Any(f => f.FilePath == _previewFilePath))
            {
                ClearInlinePreview();
            }
            if (FilesListBox.SelectedIndex == -1 && _appState.SharedFiles.Count > 0)
            {
                FilesListBox.SelectedIndex = 0;
            }
        }

        private void UpdateQueueCount()
        {
            int count = _appState.SharedFiles.Count;
            QueueCountText.Text = count.ToString();
            DropzonePanel.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FilesListBox.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void LoadPrinters()
        {
            PrinterComboBox.Items.Clear();
            foreach (string printer in PrinterSettings.InstalledPrinters)
            {
                PrinterComboBox.Items.Add(printer);
            }
        }

        private void LoadPaperTrays(string printerName)
        {
            PaperTrayComboBox.Items.Clear();
            PaperTrayComboBox.Items.Add("Auto (Printer Default)");
            try
            {
                foreach (PaperSource ps in new PrinterSettings { PrinterName = printerName }.PaperSources)
                {
                    if (!ps.SourceName.Equals("Auto Select", StringComparison.OrdinalIgnoreCase))
                        PaperTrayComboBox.Items.Add(ps.SourceName);
                }
            }
            catch { }
            PaperTrayComboBox.SelectedIndex = 0;
        }

        private void LoadProfiles()
        {
            ProfileComboBox.Items.Clear();
            foreach (PrintSettings p in _settingsData.Profiles)
            {
                ProfileComboBox.Items.Add(p.ProfileName);
            }
            ProfileComboBox.SelectedItem = _settingsData.LastUsedProfile;
            if (ProfileComboBox.SelectedIndex == -1 && ProfileComboBox.Items.Count > 0)
                ProfileComboBox.SelectedIndex = 0;

            LoadSettingsIntoUI(GetSelectedProfile());
        }

        private PrintSettings GetSelectedProfile()
        {
            string name = ProfileComboBox.Text;
            return _settingsData.Profiles.FirstOrDefault(p => p.ProfileName == name)
                ?? new PrintSettings { ProfileName = string.IsNullOrWhiteSpace(name) ? "Default" : name };
        }

        private void LoadSettingsIntoUI(PrintSettings settings)
        {
            if (PrinterComboBox.Items.Contains(settings.DefaultPrinter))
                PrinterComboBox.SelectedItem = settings.DefaultPrinter;
            else if (PrinterComboBox.Items.Count > 0)
                PrinterComboBox.SelectedIndex = 0;

            LoadPaperTrays(PrinterComboBox.SelectedItem?.ToString() ?? "");

            if (!string.IsNullOrEmpty(settings.PaperTray) && PaperTrayComboBox.Items.Contains(settings.PaperTray))
                PaperTrayComboBox.SelectedItem = settings.PaperTray;
            else
                PaperTrayComboBox.SelectedIndex = 0;

            CopiesTextBox.Text = "1";
            DuplexCheckBox.IsChecked = settings.Duplex;
            CollateCheckBox.IsChecked = settings.Collate;
            ColorComboBox.Text = settings.ColorMode;
            OrientationComboBox.Text = settings.Orientation;
            PaperSizeComboBox.Text = string.Equals(settings.PaperSize, "Legal", StringComparison.OrdinalIgnoreCase)
                ? "Legal India"
                : settings.PaperSize;
            WatermarkTextBox.Text = string.Empty;

            foreach (ComboBoxItem item in FitModeComboBox.Items)
            {
                if (item.Tag?.ToString() == settings.FitMode)
                {
                    item.IsSelected = true;
                    break;
                }
            }
        }

        private PrintSettings GetSettingsFromUI()
        {
            short.TryParse(CopiesTextBox.Text, out short copies);
            if (copies < 1) copies = 1;

            string fitMode = (FitModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "FitToPage";
            string tray = PaperTrayComboBox.SelectedItem?.ToString() ?? "";
            if (tray == "Auto (Printer Default)") tray = string.Empty;

            return new PrintSettings
            {
                ProfileName = string.IsNullOrWhiteSpace(ProfileComboBox.Text) ? "Default" : ProfileComboBox.Text.Trim(),
                DefaultPrinter = PrinterComboBox.SelectedItem?.ToString() ?? "",
                Copies = copies,
                Duplex = DuplexCheckBox.IsChecked == true,
                Collate = CollateCheckBox.IsChecked ?? true,
                ColorMode = ColorComboBox.Text,
                Orientation = OrientationComboBox.Text,
                PaperSize = PaperSizeComboBox.Text,
                WatermarkText = WatermarkTextBox.Text,
                FitMode = fitMode,
                PaperTray = tray
            };
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] dropped)
            {
                int added = _appState.AddFiles(dropped);
                if (added > 0) _appState.ShowToast("Files Added", $"Added {added} file(s) to queue.", ControlAppearance.Success);
            }
        }

        private void BrowseFilesBtn_Click(object sender, RoutedEventArgs e)
        {
            const string filter = "Supported Files (*.pdf;*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.doc;*.docx)|*.pdf;*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.doc;*.docx|All Files (*.*)|*.*";
            string[]? selected = FileDialogHelper.OpenMultipleFiles(this, "Select Documents or Images", filter);
            if (selected != null && selected.Length > 0)
            {
                int added = _appState.AddFiles(selected);
                if (added > 0) _appState.ShowToast("Files Added", $"Added {added} file(s) to queue.", ControlAppearance.Success);
            }
        }

        private void ClearQueueBtn_Click(object sender, RoutedEventArgs e)
        {
            _appState.SharedFiles.Clear();
            ClearInlinePreview();
        }

        private void QuickScanBtn_Click(object sender, RoutedEventArgs e) => _appState.NavigateTo("Scan");
        private void SendToWordBtn_Click(object sender, RoutedEventArgs e)
        {
            _appState.SharedPageRange = PageRangeTextBox.Text.Trim();
            _appState.NavigateTo("Word");
        }
        private void SendToArrangeBtn_Click(object sender, RoutedEventArgs e) => _appState.NavigateTo("Arrange");

        private void PrinterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PrinterComboBox.SelectedItem is string printer && !string.IsNullOrEmpty(printer))
                LoadPaperTrays(printer);
        }

        private void ProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.AddedItems.Count > 0 && e.AddedItems[0]?.ToString() is string name)
            {
                var found = _settingsData.Profiles.FirstOrDefault(p => p.ProfileName == name);
                if (found != null) LoadSettingsIntoUI(found);
            }
        }

        private void SaveProfileBtn_Click(object sender, RoutedEventArgs e)
        {
            string name = ProfileComboBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                _appState.ShowToast("Profile Name Required", "Enter a name before saving.", ControlAppearance.Caution);
                return;
            }

            var current = GetSettingsFromUI();
            var existing = _settingsData.Profiles.FirstOrDefault(p => p.ProfileName == name);
            if (existing != null) _settingsData.Profiles.Remove(existing);
            else ProfileComboBox.Items.Add(name);

            _settingsData.Profiles.Add(current);
            _settingsData.LastUsedProfile = name;
            SettingsManager.SaveData(_settingsData);
            _appState.ShowToast("Profile Saved", $"Saved preset '{name}'.", ControlAppearance.Success);
        }

        private void DeleteProfileBtn_Click(object sender, RoutedEventArgs e)
        {
            string name = ProfileComboBox.Text.Trim();
            if (name == "Default")
            {
                _appState.ShowToast("Cannot Delete", "The Default profile cannot be deleted.", ControlAppearance.Caution);
                return;
            }
            var existing = _settingsData.Profiles.FirstOrDefault(p => p.ProfileName == name);
            if (existing != null)
            {
                _settingsData.Profiles.Remove(existing);
                ProfileComboBox.Items.Remove(name);
                if (ProfileComboBox.Items.Count > 0) ProfileComboBox.SelectedIndex = 0;
                SettingsManager.SaveData(_settingsData);
                _appState.ShowToast("Profile Deleted", $"Removed '{name}'.", ControlAppearance.Info);
            }
        }

        private void RemoveFile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: PrintFileItem item })
                _appState.SharedFiles.Remove(item);
        }

        private void RotateItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: PrintFileItem item })
            {
                item.Rotation = (item.Rotation + 90) % 360;
                if (item.FilePath == _previewFilePath) SchedulePreviewRefresh();
            }
        }

        private void ViewPdf_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: PrintFileItem item } && item.IsPdf)
            {
                var viewer = new PdfViewerWindow(item.FilePath) { Owner = Window.GetWindow(this) };
                viewer.Show();
            }
        }

        private void FilesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (FilesListBox.SelectedItem is PrintFileItem item)
                LoadInlinePreview(item.FilePath);
        }

        private void PreviewSettings_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_previewFilePath != null) SchedulePreviewRefresh();
        }

        private void WatermarkTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_previewFilePath != null) SchedulePreviewRefresh();
        }

        private void PageRangeTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _appState.SharedPageRange = PageRangeTextBox.Text.Trim();
            if (_previewDoc == null) return;
            var valid = PageRangeParser.Parse(PageRangeTextBox.Text, _previewPageCount);
            RenderInlinePage(valid.Count > 0 && !valid.Contains(_previewPage) ? valid[0] : _previewPage);
        }

        private void SchedulePreviewRefresh()
        {
            _renderDebounce?.Stop();
            _renderDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _renderDebounce.Tick += (_, _) =>
            {
                _renderDebounce.Stop();
                if (_previewFilePath == null) return;
                string ext = Path.GetExtension(_previewFilePath).ToLowerInvariant();
                if (ext == ".pdf") RenderInlinePage(_previewPage);
                else if (Array.Exists(PrintManager.ImageExtensions, x => x == ext)) RenderImagePreview(_previewFilePath);
            };
            _renderDebounce.Start();
        }

        private void LoadInlinePreview(string filePath)
        {
            if (filePath == _previewFilePath) return;

            _previewDoc?.Dispose();
            _previewDoc = null;
            _previewFilePath = null;

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".pdf")
            {
                try
                {
                    _previewDoc = PdfDocument.Load(filePath);
                    _previewPageCount = _previewDoc.PageCount;
                    _previewFilePath = filePath;
                    _previewPage = 0;
                    PopOutBtn.IsEnabled = true;
                    EmptyPreviewState.Visibility = Visibility.Collapsed;
                    var valid = PageRangeParser.Parse(PageRangeTextBox.Text, _previewPageCount);
                    RenderInlinePage(valid.Count > 0 ? valid[0] : 0);
                }
                catch
                {
                    ClearInlinePreview();
                    InlinePageLabel.Text = "Unable to preview PDF";
                }
                return;
            }

            if (Array.Exists(PrintManager.ImageExtensions, x => x == ext))
            {
                _previewFilePath = filePath;
                _previewPageCount = 1;
                _previewPage = 0;
                InlinePageLabel.Text = "Image · 1 page";
                InlinePrevBtn.IsEnabled = false;
                InlineNextBtn.IsEnabled = false;
                PopOutBtn.IsEnabled = false;
                EmptyPreviewState.Visibility = Visibility.Collapsed;
                RenderImagePreview(filePath);
                return;
            }

            _previewFilePath = filePath;
            _previewPageCount = 1;
            InlinePreviewImage.Source = null;
            PaperInfoPill.Visibility = Visibility.Collapsed;
            InlinePageLabel.Text = "Word document (preview unavailable)";
            InlinePrevBtn.IsEnabled = false;
            InlineNextBtn.IsEnabled = false;
            PopOutBtn.IsEnabled = false;
            EmptyPreviewState.Visibility = Visibility.Visible;
        }

        private void ClearInlinePreview()
        {
            _previewDoc?.Dispose();
            _previewDoc = null;
            _previewFilePath = null;
            _previewPageCount = 0;
            _previewPage = 0;
            InlinePreviewImage.Source = null;
            PaperInfoPill.Visibility = Visibility.Collapsed;
            EmptyPreviewState.Visibility = Visibility.Visible;
            InlinePageLabel.Text = "No preview";
            InlinePrevBtn.IsEnabled = false;
            InlineNextBtn.IsEnabled = false;
            PopOutBtn.IsEnabled = false;
        }

        private PreviewRenderOptions BuildRenderOptions() => new PreviewRenderOptions
        {
            PaperSizeName = PaperSizeComboBox?.Text ?? "A4",
            Orientation = OrientationComboBox?.Text ?? "Auto",
            FitMode = (FitModeComboBox?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "FitToPage",
            Grayscale = ColorComboBox?.Text == "Grayscale",
            WatermarkText = WatermarkTextBox?.Text ?? string.Empty,
            AvailableWidth = Math.Max(140.0, InlineScrollViewer.ActualWidth - 64.0)
        };

        private async void RenderInlinePage(int pageIndex)
        {
            if (_previewDoc == null || pageIndex < 0 || pageIndex >= _previewPageCount) return;

            _previewPage = pageIndex;
            int gen = ++_renderGeneration;

            var valid = PageRangeParser.Parse(PageRangeTextBox.Text, _previewPageCount);
            int pos = valid.IndexOf(pageIndex);
            InlinePageLabel.Text = valid.Count < _previewPageCount && valid.Count > 0
                ? $"Page {pageIndex + 1} ({pos + 1}/{valid.Count} in range)"
                : $"Page {pageIndex + 1} of {_previewPageCount}";

            InlinePrevBtn.IsEnabled = pos > 0;
            InlineNextBtn.IsEnabled = pos >= 0 && pos < valid.Count - 1;

            var opts = BuildRenderOptions();
            PreviewRenderResult? res = null;

            await _renderLock.WaitAsync();
            try
            {
                res = await Task.Run(() =>
                {
                    if (gen != _renderGeneration || _previewDoc == null) return null;
                    return PreviewRenderService.RenderPdfPage(_previewDoc, pageIndex, opts);
                });
            }
            finally
            {
                _renderLock.Release();
            }

            if (gen == _renderGeneration && res != null)
            {
                InlinePreviewImage.Source = res.Image;
                PaperInfoLabel.Text = res.PaperSummary;
                PaperInfoPill.Visibility = Visibility.Visible;
            }
        }

        private async void RenderImagePreview(string filePath)
        {
            int gen = ++_renderGeneration;
            var opts = BuildRenderOptions();
            PreviewRenderResult? res = null;

            await _renderLock.WaitAsync();
            try
            {
                res = await Task.Run(() =>
                {
                    if (gen != _renderGeneration) return null;
                    return PreviewRenderService.RenderImageFile(filePath, opts);
                });
            }
            finally
            {
                _renderLock.Release();
            }

            if (gen == _renderGeneration && res != null)
            {
                InlinePreviewImage.Source = res.Image;
                PaperInfoLabel.Text = res.PaperSummary;
                PaperInfoPill.Visibility = Visibility.Visible;
            }
        }

        private void InlinePrevBtn_Click(object sender, RoutedEventArgs e)
        {
            var valid = PageRangeParser.Parse(PageRangeTextBox.Text, _previewPageCount);
            int idx = valid.IndexOf(_previewPage);
            if (idx > 0) RenderInlinePage(valid[idx - 1]);
        }

        private void InlineNextBtn_Click(object sender, RoutedEventArgs e)
        {
            var valid = PageRangeParser.Parse(PageRangeTextBox.Text, _previewPageCount);
            int idx = valid.IndexOf(_previewPage);
            if (idx >= 0 && idx < valid.Count - 1) RenderInlinePage(valid[idx + 1]);
        }

        private void InlineScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_previewDoc != null) RenderInlinePage(_previewPage);
            else if (_previewFilePath != null && Array.Exists(PrintManager.ImageExtensions, x => x == Path.GetExtension(_previewFilePath).ToLowerInvariant()))
                RenderImagePreview(_previewFilePath);
        }

        private void PopOutBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_previewFilePath != null)
            {
                new PdfViewerWindow(_previewFilePath) { Owner = Window.GetWindow(this) }.Show();
            }
        }

        private void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            if (_appState.SharedFiles.Count == 0)
            {
                _appState.ShowToast("No Files", "Add at least one file before printing.", ControlAppearance.Caution);
                return;
            }
            if (!short.TryParse(CopiesTextBox.Text, out short copies) || copies < 1)
            {
                _appState.ShowToast("Invalid Copies", "Enter a valid number of copies (1 or more).", ControlAppearance.Caution);
                return;
            }

            var current = GetSettingsFromUI();
            var existing = _settingsData.Profiles.FirstOrDefault(p => p.ProfileName == current.ProfileName);
            if (existing != null) _settingsData.Profiles.Remove(existing);
            _settingsData.Profiles.Add(current);
            _settingsData.LastUsedProfile = current.ProfileName;
            SettingsManager.SaveData(_settingsData);

            _previewDoc?.Dispose();
            _previewDoc = null;

            string range = PageRangeTextBox.Text.Trim();
            new ProgressWindow(_appState.SharedFiles.Select(f => f.FilePath).ToList(), current, range).Show();
            Window.GetWindow(this)?.Close();
        }
    }
}
