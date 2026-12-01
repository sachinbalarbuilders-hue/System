using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PdfPrintUtility.Models;
using PdfPrintUtility.Services;
using Wpf.Ui.Controls;

namespace PdfPrintUtility.Views.Pages
{
    public partial class WordExportView : UserControl
    {
        private readonly AppStateService _appState;
        private readonly SettingsData _settingsData;
        private readonly ObservableCollection<PrintFileItem> _ocrFiles = new ObservableCollection<PrintFileItem>();
        private CancellationTokenSource? _cts;
        private List<string> _lastOutputFiles = new List<string>();

        public WordExportView(AppStateService appState, SettingsData settingsData)
        {
            InitializeComponent();
            _appState = appState;
            _settingsData = settingsData;

            OcrFilesListBox.ItemsSource = _ocrFiles;
            _appState.SharedFiles.CollectionChanged += (_, _) => SyncFromSharedFiles();
            LoadSavedOptions();
            SyncFromSharedFiles();
        }

        public void SyncOnActivated()
        {
            SyncFromSharedFiles();
            RefreshEngineStatusBanner();
            if (!string.IsNullOrWhiteSpace(_appState.SharedPageRange) && string.IsNullOrWhiteSpace(PageRangeTextBox.Text))
            {
                PageRangeTextBox.Text = _appState.SharedPageRange;
            }
        }

        private void SyncFromSharedFiles()
        {
            var validShared = _appState.SharedFiles
                .Where(f => File.Exists(f.FilePath) && WordExportService.IsSupportedForWordOcr(f.FilePath))
                .ToList();

            foreach (var item in validShared)
            {
                if (!_ocrFiles.Any(x => x.FilePath.Equals(item.FilePath, StringComparison.OrdinalIgnoreCase)))
                {
                    _ocrFiles.Add(new PrintFileItem { FilePath = item.FilePath, Rotation = item.Rotation });
                }
            }

            OcrCountText.Text = _ocrFiles.Count.ToString();
            OcrDropzonePanel.Visibility = _ocrFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            OcrFilesListBox.Visibility = _ocrFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        public void RefreshEngineStatusBanner()
        {
            bool hasKey = !string.IsNullOrWhiteSpace(_settingsData.GeminiApiKey);
            string model = GeminiClient.IsAutoModel(_settingsData.GeminiModel)
                ? "Auto (Smart Flash for Word OCR)"
                : _settingsData.GeminiModel;

            if (hasKey)
            {
                EngineStatusIcon.Symbol = SymbolRegular.ShieldCheckmark24;
                EngineIconBg.SetResourceReference(Border.BackgroundProperty, "BadgeImgBgBrush");
                EngineStatusIcon.SetResourceReference(Control.ForegroundProperty, "BadgeImgFgBrush");
                EngineTitleText.Text = "Gemini OCR Ready";
                EngineSubText.Text = $"API key encrypted on this PC · Model: {model}";
            }
            else
            {
                EngineStatusIcon.Symbol = SymbolRegular.Key24;
                EngineIconBg.SetResourceReference(Border.BackgroundProperty, "BadgePdfBgBrush");
                EngineStatusIcon.SetResourceReference(Control.ForegroundProperty, "BadgePdfFgBrush");
                EngineTitleText.Text = "Gemini API Key Needed";
                EngineSubText.Text = "Click 'API Settings' to paste your free Google AI Studio key";
            }
        }

        private void LoadSavedOptions()
        {
            if (!string.IsNullOrWhiteSpace(_settingsData.WordFont))
                FontComboBox.Text = _settingsData.WordFont;

            SelectComboByContent(LanguageComboBox, _settingsData.WordLanguageHint);
            SelectComboByTag(PageSizeComboBox, _settingsData.WordPageSize);
            SelectComboByTag(DpiComboBox, _settingsData.WordOcrDpi.ToString());
            PageBreaksCheckBox.IsChecked = _settingsData.WordPageBreaks;
            RefreshEngineStatusBanner();
        }

        private void SaveWordOptions()
        {
            _settingsData.WordFont = string.IsNullOrWhiteSpace(FontComboBox.Text) ? "Nirmala UI" : FontComboBox.Text.Trim();
            _settingsData.WordLanguageHint = (LanguageComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Gujarati + English";
            _settingsData.WordPageSize = (PageSizeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Auto";
            if (int.TryParse((DpiComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int dpi))
                _settingsData.WordOcrDpi = dpi;
            _settingsData.WordPageBreaks = PageBreaksCheckBox.IsChecked == true;
            SettingsManager.SaveData(_settingsData);
        }

        private static void SelectComboByContent(ComboBox combo, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase))
                {
                    item.IsSelected = true;
                    break;
                }
            }
        }

        private static void SelectComboByTag(ComboBox combo, string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return;
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    item.IsSelected = true;
                    break;
                }
            }
        }

        private void AppendLog(string line)
        {
            LogTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
            LogTextBox.ScrollToEnd();
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] dropped)
                AddOcrPaths(dropped);
        }

        private void AddFilesBtn_Click(object sender, RoutedEventArgs e)
        {
            const string filter = "PDF & Images (*.pdf;*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff)|*.pdf;*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff|PDF Files (*.pdf)|*.pdf|Image Files (*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff)|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff";
            string[]? selected = FileDialogHelper.OpenMultipleFiles(this, "Select PDF or Image Files", filter);
            if (selected != null && selected.Length > 0) AddOcrPaths(selected);
        }

        private void AddOcrPaths(IEnumerable<string> paths)
        {
            int added = 0;
            foreach (string path in paths)
            {
                if (!File.Exists(path) || !WordExportService.IsSupportedForWordOcr(path)) continue;
                if (_ocrFiles.Any(f => f.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
                _ocrFiles.Add(new PrintFileItem { FilePath = path });
                added++;
            }
            OcrCountText.Text = _ocrFiles.Count.ToString();
            OcrDropzonePanel.Visibility = _ocrFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            OcrFilesListBox.Visibility = _ocrFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (added > 0) AppendLog($"Added {added} file(s).");
        }

        private void RemoveFile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: PrintFileItem item })
            {
                _ocrFiles.Remove(item);
                OcrCountText.Text = _ocrFiles.Count.ToString();
                OcrDropzonePanel.Visibility = _ocrFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                OcrFilesListBox.Visibility = _ocrFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void ClearBtn_Click(object sender, RoutedEventArgs e)
        {
            _ocrFiles.Clear();
            OcrCountText.Text = "0";
            OcrDropzonePanel.Visibility = Visibility.Visible;
            OcrFilesListBox.Visibility = Visibility.Collapsed;
        }

        private void ConfigureKeyBtn_Click(object sender, RoutedEventArgs e) => _appState.NavigateTo("Settings");

        private async void ConvertBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_ocrFiles.Count == 0)
            {
                _appState.ShowToast("No Files", "Add at least one PDF or image file to convert.", ControlAppearance.Caution);
                return;
            }

            if (string.IsNullOrWhiteSpace(_settingsData.GeminiApiKey))
            {
                _appState.ShowToast("API Key Needed", "Configure your free Gemini API key in Settings first.", ControlAppearance.Caution);
                _appState.NavigateTo("Settings");
                return;
            }

            SaveWordOptions();

            string outputMode = (OutputModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Combined";
            string? singleOutputPath = null;
            string? separateFolder = null;

            if (outputMode == "Combined" || _ocrFiles.Count == 1)
            {
                var sfd = new SaveFileDialog
                {
                    Title = "Save Word Document",
                    Filter = "Word Document (*.docx)|*.docx",
                    FileName = Path.GetFileNameWithoutExtension(_ocrFiles[0].FilePath) + ".docx",
                    InitialDirectory = Path.GetDirectoryName(_ocrFiles[0].FilePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                };
                if (sfd.ShowDialog() != true) return;
                singleOutputPath = sfd.FileName;
            }
            else
            {
                using var fbd = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "Select folder where Word (.docx) files will be saved",
                    SelectedPath = Path.GetDirectoryName(_ocrFiles[0].FilePath) ?? string.Empty
                };
                if (fbd.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                separateFolder = fbd.SelectedPath;
            }

            var options = new WordExportOptions
            {
                ApiKey = _settingsData.GeminiApiKey,
                Model = _settingsData.GeminiModel,
                FontName = _settingsData.WordFont,
                LanguageHint = _settingsData.WordLanguageHint,
                PageSize = _settingsData.WordPageSize,
                PageRange = PageRangeTextBox.Text.Trim(),
                RenderDpi = _settingsData.WordOcrDpi,
                DelayBetweenPagesMs = _settingsData.WordPageDelayMs,
                InsertPageBreaks = _settingsData.WordPageBreaks
            };

            SetBusy(true);
            _lastOutputFiles.Clear();
            OpenOutputBtn.Visibility = Visibility.Collapsed;
            OpenFolderBtn.Visibility = Visibility.Collapsed;
            ConversionProgressBar.Value = 0;

            _cts = new CancellationTokenSource();
            var progress = new Progress<WordConversionProgress>(p =>
            {
                ConversionProgressBar.Value = p.TotalPages > 0 ? (double)p.CurrentPage / p.TotalPages * 100.0 : 0;
                ProgressDetailLabel.Text = p.StatusMessage;
                AppendLog(p.StatusMessage);
            });

            try
            {
                AppendLog($"Starting OCR ({options.Model}, {options.LanguageHint})...");
                WordConversionResult res = singleOutputPath != null
                    ? await WordExportService.ConvertCombinedAsync(_ocrFiles.ToList(), singleOutputPath, options, progress, _cts.Token)
                    : await WordExportService.ConvertSeparateAsync(_ocrFiles.ToList(), separateFolder!, options, progress, _cts.Token);

                _lastOutputFiles = res.OutputFiles;
                ConversionProgressBar.Value = 100;

                if (res.OutputFiles.Count > 0)
                {
                    OpenOutputBtn.Visibility = Visibility.Visible;
                    OpenFolderBtn.Visibility = Visibility.Visible;
                }

                string summary = $"Converted {res.PagesProcessed} page(s) into {res.OutputFiles.Count} Word file(s).";
                if (res.Warnings.Count > 0)
                {
                    summary += $" ({res.Warnings.Count} warning(s))";
                    foreach (string w in res.Warnings) AppendLog($"WARNING: {w}");
                }

                ProgressDetailLabel.Text = summary;
                AppendLog(summary);
                _appState.ShowToast("Word Conversion Complete", summary, res.Warnings.Count > 0 ? ControlAppearance.Caution : ControlAppearance.Success);
            }
            catch (OperationCanceledException)
            {
                ProgressDetailLabel.Text = "Conversion cancelled.";
                AppendLog("Cancelled by user.");
                _appState.ShowToast("Cancelled", "Word conversion stopped.", ControlAppearance.Info);
            }
            catch (Exception ex)
            {
                ProgressDetailLabel.Text = $"Error: {ex.Message}";
                AppendLog($"ERROR: {ex.Message}");
                _appState.ShowToast("Conversion Failed", ex.Message, ControlAppearance.Danger);
            }
            finally
            {
                _cts?.Dispose();
                _cts = null;
                SetBusy(false);
            }
        }

        private void CancelConvertBtn_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            CancelConvertBtn.IsEnabled = false;
        }

        private void SetBusy(bool busy)
        {
            ConvertBtn.IsEnabled = !busy;
            CancelConvertBtn.IsEnabled = busy;
        }

        private void OpenOutputBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_lastOutputFiles.Count == 0 || !File.Exists(_lastOutputFiles[0])) return;
            try
            {
                Process.Start(new ProcessStartInfo { FileName = _lastOutputFiles[0], UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _appState.ShowToast("Open Failed", ex.Message, ControlAppearance.Danger);
            }
        }

        private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_lastOutputFiles.Count == 0) return;
            string path = _lastOutputFiles[0];
            try
            {
                if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
                else if (Path.GetDirectoryName(path) is string dir && Directory.Exists(dir))
                    Process.Start("explorer.exe", dir);
            }
            catch { }
        }
    }
}
