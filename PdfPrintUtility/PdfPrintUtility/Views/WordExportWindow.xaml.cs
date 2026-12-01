using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PdfPrintUtility.Models;
using PdfPrintUtility.Services;

namespace PdfPrintUtility.Views
{
    public partial class WordExportWindow : Window
    {
        private readonly ObservableCollection<PrintFileItem> _files;
        private readonly SettingsData _settingsData;
        private CancellationTokenSource? _cts;
        private List<string> _lastOutputFiles = new List<string>();

        public WordExportWindow(IEnumerable<PrintFileItem> initialFiles, string initialPageRange = "")
        {
            InitializeComponent();
            _settingsData = SettingsManager.LoadData();

            var supported = initialFiles
                .Where(f => File.Exists(f.FilePath) && WordExportService.IsSupportedForWordOcr(f.FilePath))
                .Select(f => new PrintFileItem { FilePath = f.FilePath, Rotation = f.Rotation });

            _files = new ObservableCollection<PrintFileItem>(supported);
            FilesListBox.ItemsSource = _files;

            if (!string.IsNullOrWhiteSpace(initialPageRange))
                PageRangeTextBox.Text = initialPageRange;

            LoadSavedSettings();
            UpdateFileCount();
            Closing += WordExportWindow_Closing;
        }

        private void LoadSavedSettings()
        {
            ApiKeyPasswordBox.Password = string.Empty;
            UpdateApiKeyStatusUi();

            if (!string.IsNullOrWhiteSpace(_settingsData.GeminiModel))
                ModelComboBox.Text = _settingsData.GeminiModel;
            else
                ModelComboBox.Text = "gemini-3.5-flash-lite";

            if (!string.IsNullOrWhiteSpace(_settingsData.WordFont))
                FontComboBox.Text = _settingsData.WordFont;

            SelectComboByContent(LanguageComboBox, _settingsData.WordLanguageHint);
            SelectComboByTag(DpiComboBox, _settingsData.WordOcrDpi.ToString());
            SelectComboByTag(DelayComboBox, _settingsData.WordPageDelayMs.ToString());
            PageBreaksCheckBox.IsChecked = _settingsData.WordPageBreaks;
        }

        private void UpdateApiKeyStatusUi()
        {
            bool hasSavedKey = !string.IsNullOrWhiteSpace(_settingsData.GeminiApiKey);
            ApiKeyStatusLabel.Text = hasSavedKey
                ? "Gemini API Key: Saved & encrypted (leave blank to keep, or paste to replace)"
                : "Gemini API Key (paste once — masked & encrypted):";
            ClearKeyBtn.IsEnabled = hasSavedKey;
        }

        private void SaveWordSettings()
        {
            string resolvedKey = GetApiKeyInput();
            _settingsData.GeminiApiKey = resolvedKey;
            if (!string.IsNullOrWhiteSpace(ApiKeyPasswordBox.Password))
            {
                ApiKeyPasswordBox.Password = string.Empty;
            }
            UpdateApiKeyStatusUi();

            _settingsData.GeminiModel = string.IsNullOrWhiteSpace(ModelComboBox.Text)
                ? "gemini-3.5-flash-lite"
                : ModelComboBox.Text.Trim();
            _settingsData.WordFont = string.IsNullOrWhiteSpace(FontComboBox.Text)
                ? "Nirmala UI"
                : FontComboBox.Text.Trim();
            _settingsData.WordLanguageHint = (LanguageComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString()
                ?? "Gujarati + English";

            if (int.TryParse((DpiComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int dpi))
                _settingsData.WordOcrDpi = dpi;

            if (int.TryParse((DelayComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int delay))
                _settingsData.WordPageDelayMs = delay;

            _settingsData.WordPageBreaks = PageBreaksCheckBox.IsChecked == true;
            SettingsManager.SaveData(_settingsData);
        }

        private string GetApiKeyInput()
        {
            string typed = ApiKeyPasswordBox.Password.Trim();
            return string.IsNullOrEmpty(typed) ? (_settingsData.GeminiApiKey ?? string.Empty).Trim() : typed;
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

        private void WordExportWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            _cts?.Cancel();
            SaveWordSettings();
        }

        private void UpdateFileCount()
        {
            FileCountLabel.Text = $"Files: {_files.Count}";
        }

        private void AppendLog(string line)
        {
            LogTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
            LogTextBox.ScrollToEnd();
        }

        private void Window_DragEnter(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;

            AddPaths(dropped);
        }

        private void AddFilesBtn_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog
            {
                Title = "Select PDF or Image Files",
                Multiselect = true,
                Filter = "PDF & Images (*.pdf;*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff)|*.pdf;*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff|PDF Files (*.pdf)|*.pdf|Image Files (*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff)|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff"
            };

            if (ofd.ShowDialog() == true)
            {
                AddPaths(ofd.FileNames);
            }
        }

        private void AddPaths(IEnumerable<string> paths)
        {
            int added = 0;
            foreach (string path in paths)
            {
                if (!File.Exists(path) || !WordExportService.IsSupportedForWordOcr(path)) continue;
                if (_files.Any(f => f.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
                _files.Add(new PrintFileItem { FilePath = path });
                added++;
            }
            UpdateFileCount();
            if (added > 0) AppendLog($"Added {added} file(s).");
        }

        private void RemoveFile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: PrintFileItem item })
            {
                _files.Remove(item);
                UpdateFileCount();
            }
        }

        private void ClearFilesBtn_Click(object sender, RoutedEventArgs e)
        {
            _files.Clear();
            UpdateFileCount();
        }

        private void ClearKeyBtn_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Remove the saved Gemini API key from this PC?", "Clear API Key", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            _settingsData.GeminiApiKey = string.Empty;
            _settingsData.EncryptedGeminiApiKey = string.Empty;
            ApiKeyPasswordBox.Password = string.Empty;
            SettingsManager.SaveData(_settingsData);
            UpdateApiKeyStatusUi();
            AppendLog("Cleared saved Gemini API key.");
        }

        private void GetKeyBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://aistudio.google.com/apikey",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open browser: {ex.Message}\n\nVisit https://aistudio.google.com/apikey", "Open Link", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private async void RefreshModelsBtn_Click(object sender, RoutedEventArgs e)
        {
            string apiKey = GetApiKeyInput();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                MessageBox.Show("Please enter your Gemini API Key first.", "API Key Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SaveWordSettings();

            RefreshModelsBtn.IsEnabled = false;
            StatusLabel.Text = "Fetching available Gemini models...";
            try
            {
                var models = await GeminiOcrService.FetchAvailableModelsAsync(apiKey);
                if (models.Count > 0)
                {
                    string current = ModelComboBox.Text;
                    ModelComboBox.Items.Clear();
                    foreach (string m in models)
                        ModelComboBox.Items.Add(m);

                    ModelComboBox.Text = models.Contains(current) ? current : models[0];
                    AppendLog($"Loaded {models.Count} Gemini models from API.");
                }
                else
                {
                    MessageBox.Show("No Gemini generateContent models were returned for this API key.", "Models", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"Model refresh failed: {ex.Message}");
                MessageBox.Show(ex.Message, "Refresh Models Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                RefreshModelsBtn.IsEnabled = true;
                StatusLabel.Text = "Ready";
            }
        }

        private async void ConvertBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_files.Count == 0)
            {
                MessageBox.Show("Please add at least one PDF or image file.", "No Files", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string apiKey = GetApiKeyInput();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                MessageBox.Show("Please enter your free Gemini API key (click 'Get Free Key' to create one at Google AI Studio).", "API Key Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SaveWordSettings();

            string outputMode = (OutputModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Combined";
            string? singleOutputPath = null;
            string? separateFolder = null;

            if (outputMode == "Combined" || _files.Count == 1)
            {
                string defaultName = Path.GetFileNameWithoutExtension(_files[0].FilePath) + ".docx";
                var sfd = new SaveFileDialog
                {
                    Title = "Save Word Document",
                    Filter = "Word Document (*.docx)|*.docx",
                    FileName = defaultName,
                    InitialDirectory = Path.GetDirectoryName(_files[0].FilePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                };
                if (sfd.ShowDialog() != true) return;
                singleOutputPath = sfd.FileName;
            }
            else
            {
                using var fbd = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "Select folder where separate Word (.docx) files will be saved",
                    SelectedPath = Path.GetDirectoryName(_files[0].FilePath) ?? string.Empty
                };
                if (fbd.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                separateFolder = fbd.SelectedPath;
            }

            var options = new WordExportOptions
            {
                ApiKey = apiKey,
                Model = _settingsData.GeminiModel,
                FontName = _settingsData.WordFont,
                LanguageHint = _settingsData.WordLanguageHint,
                PageRange = PageRangeTextBox.Text.Trim(),
                RenderDpi = _settingsData.WordOcrDpi,
                DelayBetweenPagesMs = _settingsData.WordPageDelayMs,
                InsertPageBreaks = _settingsData.WordPageBreaks
            };

            SetBusyState(true);
            _lastOutputFiles.Clear();
            OpenOutputBtn.Visibility = Visibility.Collapsed;
            OpenFolderBtn.Visibility = Visibility.Collapsed;
            ConversionProgressBar.Value = 0;

            _cts = new CancellationTokenSource();
            var progress = new Progress<WordConversionProgress>(p =>
            {
                double pct = p.TotalPages > 0 ? (double)p.CurrentPage / p.TotalPages * 100.0 : 0;
                ConversionProgressBar.Value = pct;
                ProgressDetailLabel.Text = p.StatusMessage;
                StatusLabel.Text = p.StatusMessage;
                AppendLog(p.StatusMessage);
            });

            try
            {
                AppendLog($"Starting conversion using model '{options.Model}' ({options.LanguageHint})...");

                WordConversionResult res = singleOutputPath != null
                    ? await WordExportService.ConvertCombinedAsync(_files.ToList(), singleOutputPath, options, progress, _cts.Token)
                    : await WordExportService.ConvertSeparateAsync(_files.ToList(), separateFolder!, options, progress, _cts.Token);

                _lastOutputFiles = res.OutputFiles;
                ConversionProgressBar.Value = 100;

                if (res.OutputFiles.Count > 0)
                {
                    OpenOutputBtn.Visibility = Visibility.Visible;
                    OpenFolderBtn.Visibility = Visibility.Visible;
                }

                string summary = $"Done! Converted {res.PagesProcessed} page(s) into {res.OutputFiles.Count} Word file(s).";
                if (res.Warnings.Count > 0)
                {
                    summary += $" ({res.Warnings.Count} page warning(s) — check log)";
                    foreach (string w in res.Warnings) AppendLog($"WARNING: {w}");
                }

                ProgressDetailLabel.Text = summary;
                StatusLabel.Text = "Conversion complete";
                AppendLog(summary);
                MessageBox.Show(summary, "Word Conversion Complete", MessageBoxButton.OK,
                    res.Warnings.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
            catch (OperationCanceledException)
            {
                ProgressDetailLabel.Text = "Conversion cancelled.";
                StatusLabel.Text = "Cancelled";
                AppendLog("Conversion cancelled by user.");
            }
            catch (Exception ex)
            {
                ProgressDetailLabel.Text = $"Error: {ex.Message}";
                StatusLabel.Text = "Failed";
                AppendLog($"ERROR: {ex.Message}");
                MessageBox.Show($"Word conversion failed:\n\n{ex.Message}", "Conversion Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _cts?.Dispose();
                _cts = null;
                SetBusyState(false);
            }
        }

        private void CancelConvertBtn_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            CancelConvertBtn.IsEnabled = false;
            StatusLabel.Text = "Stopping...";
        }

        private void SetBusyState(bool busy)
        {
            ConvertBtn.IsEnabled = !busy;
            AddFilesBtn.IsEnabled = !busy;
            ClearFilesBtn.IsEnabled = !busy;
            RefreshModelsBtn.IsEnabled = !busy;
            CancelConvertBtn.IsEnabled = busy;
        }

        private void OpenOutputBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_lastOutputFiles.Count == 0) return;
            string path = _lastOutputFiles[0];
            if (!File.Exists(path)) return;

            try
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open Word file: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_lastOutputFiles.Count == 0) return;
            string path = _lastOutputFiles[0];
            try
            {
                if (File.Exists(path))
                    Process.Start("explorer.exe", $"/select,\"{path}\"");
                else
                {
                    string? dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        Process.Start("explorer.exe", dir);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open folder: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
