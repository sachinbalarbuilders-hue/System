using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PdfPrintUtility.Models;
using PdfPrintUtility.Services;
using Wpf.Ui.Controls;

namespace PdfPrintUtility.Views.Pages
{
    public partial class SettingsView : UserControl
    {
        private readonly AppStateService _appState;
        private readonly SettingsData _settingsData;
        private readonly Action _onThemeChanged;
        private bool _isInitializing;

        public SettingsView(AppStateService appState, SettingsData settingsData, Action onThemeChanged)
        {
            InitializeComponent();
            _appState = appState;
            _settingsData = settingsData;
            _onThemeChanged = onThemeChanged;
            LoadSettings();
        }

        private void LoadSettings()
        {
            _isInitializing = true;
            try
            {
                SelectComboByTag(ThemeComboBox, _settingsData.AppTheme ?? "Light");
                if (GeminiClient.IsAutoModel(_settingsData.GeminiModel))
                {
                    SelectComboByTag(ModelComboBox, GeminiClient.AutoModelId);
                }
                else
                {
                    ModelComboBox.Text = _settingsData.GeminiModel;
                }
                UpdateRoutingHint();
                SelectComboByTag(DelayComboBox, _settingsData.WordPageDelayMs.ToString());
                UpdateKeyUi();
            }
            finally
            {
                _isInitializing = false;
            }
        }

        private void UpdateKeyUi()
        {
            bool hasKey = !string.IsNullOrWhiteSpace(_settingsData.GeminiApiKey);
            if (hasKey)
            {
                KeyStatusBadge.SetResourceReference(Border.BackgroundProperty, "BadgeImgBgBrush");
                ApiKeyStatusLabel.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BadgeImgFgBrush");
                ApiKeyStatusLabel.Text = "✓ Active & Encrypted";
                ApiKeyPlaceholder.Text = "••••••••••••••••••••••••  (Saved & encrypted — paste here to replace)";
            }
            else
            {
                KeyStatusBadge.SetResourceReference(Border.BackgroundProperty, "BadgePdfBgBrush");
                ApiKeyStatusLabel.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BadgePdfFgBrush");
                ApiKeyStatusLabel.Text = "Not Configured";
                ApiKeyPlaceholder.Text = "Paste your Google AI Studio key (starts with AIza...)";
            }

            ApiKeyPlaceholder.Visibility = string.IsNullOrEmpty(ApiKeyPasswordBox.Password)
                ? Visibility.Visible
                : Visibility.Collapsed;
            ClearKeyBtn.IsEnabled = hasKey;
        }

        private void ApiKeyPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            ApiKeyPlaceholder.Visibility = string.IsNullOrEmpty(ApiKeyPasswordBox.Password)
                ? Visibility.Visible
                : Visibility.Collapsed;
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

        private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            string mode = (ThemeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Light";
            _settingsData.AppTheme = mode;
            AppThemeManager.ApplyTheme(mode);
            SettingsManager.SaveData(_settingsData);
            _onThemeChanged();
        }

        private void SaveKeyBtn_Click(object sender, RoutedEventArgs e)
        {
            string key = ApiKeyPasswordBox.Password.Trim();
            if (string.IsNullOrWhiteSpace(key))
            {
                _appState.ShowToast("Enter Key", "Paste an API key first before saving.", ControlAppearance.Caution);
                return;
            }

            _settingsData.GeminiApiKey = key;
            GeminiClient.ClearCooldowns();
            ApiKeyPasswordBox.Password = string.Empty;
            SettingsManager.SaveData(_settingsData);
            UpdateKeyUi();
            _appState.ShowToast("Key Encrypted & Saved", "API key is now encrypted with Windows DPAPI and hidden.", ControlAppearance.Success);
        }

        private void ClearKeyBtn_Click(object sender, RoutedEventArgs e)
        {
            _settingsData.GeminiApiKey = string.Empty;
            _settingsData.EncryptedGeminiApiKey = string.Empty;
            ApiKeyPasswordBox.Password = string.Empty;
            SettingsManager.SaveData(_settingsData);
            UpdateKeyUi();
            _appState.ShowToast("Key Removed", "Saved Gemini API key was cleared from this PC.", ControlAppearance.Info);
        }

        private void GetKeyBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = "https://aistudio.google.com/apikey", UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _appState.ShowToast("Browser Error", ex.Message, ControlAppearance.Danger);
            }
        }

        private async void RefreshModelsBtn_Click(object sender, RoutedEventArgs e)
        {
            string typed = ApiKeyPasswordBox.Password.Trim();
            string apiKey = string.IsNullOrEmpty(typed) ? (_settingsData.GeminiApiKey ?? string.Empty) : typed;
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                _appState.ShowToast("API Key Required", "Save or paste a Gemini API key first.", ControlAppearance.Caution);
                return;
            }

            if (!string.IsNullOrEmpty(typed))
            {
                _settingsData.GeminiApiKey = typed;
                ApiKeyPasswordBox.Password = string.Empty;
                SettingsManager.SaveData(_settingsData);
                UpdateKeyUi();
            }

            RefreshModelsBtn.IsEnabled = false;
            try
            {
                var models = await GeminiOcrService.FetchAvailableModelsAsync(apiKey);
                if (models.Count > 0)
                {
                    bool wasAuto = GeminiClient.IsAutoModel(_settingsData.GeminiModel);
                    string current = ModelComboBox.Text;
                    _isInitializing = true;
                    try
                    {
                        ModelComboBox.Items.Clear();
                        ModelComboBox.Items.Add(new ComboBoxItem { Content = GeminiClient.AutoModelDisplay, Tag = GeminiClient.AutoModelId });
                        foreach (string m in models) ModelComboBox.Items.Add(new ComboBoxItem { Content = m, Tag = m });
                        if (wasAuto)
                            SelectComboByTag(ModelComboBox, GeminiClient.AutoModelId);
                        else
                            ModelComboBox.Text = models.Contains(current) ? current : models[0];
                    }
                    finally { _isInitializing = false; }

                    _settingsData.GeminiModel = wasAuto ? GeminiClient.AutoModelId : ModelComboBox.Text;
                    SettingsManager.SaveData(_settingsData);
                    UpdateRoutingHint();
                    _appState.ShowToast("Models Refreshed", $"Loaded {models.Count} available Gemini models (Auto routing updated).", ControlAppearance.Success);
                }
            }
            catch (Exception ex)
            {
                _appState.ShowToast("Refresh Failed", ex.Message, ControlAppearance.Danger);
            }
            finally
            {
                RefreshModelsBtn.IsEnabled = true;
            }
        }

        private void ModelSetting_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            if (ModelComboBox.SelectedItem is ComboBoxItem cbi &&
                string.Equals(cbi.Tag?.ToString(), GeminiClient.AutoModelId, StringComparison.OrdinalIgnoreCase))
            {
                _settingsData.GeminiModel = GeminiClient.AutoModelId;
                _settingsData.HasCustomGeminiModel = false;
                SettingsManager.SaveData(_settingsData);
                UpdateRoutingHint();
                return;
            }

            string model = (ModelComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()
                ?? (ModelComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString()
                ?? ModelComboBox.Text?.Trim()
                ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(model))
            {
                bool isAuto = GeminiClient.IsAutoModel(model);
                _settingsData.GeminiModel = isAuto ? GeminiClient.AutoModelId : model;
                _settingsData.HasCustomGeminiModel = !isAuto;
                SettingsManager.SaveData(_settingsData);
                UpdateRoutingHint();
            }
        }

        private void UpdateRoutingHint()
        {
            if (ModelRoutingHint == null) return;
            bool isAuto = GeminiClient.IsAutoModel(_settingsData.GeminiModel);
            ModelRoutingHint.Text = isAuto
                ? "Smart Routing: Scanner Crop → Lite (fast)  ·  PDF → Word & AI Edit → Flash (best layout)"
                : $"Fixed model active ({_settingsData.GeminiModel}) for all AI tasks.";
        }

        private void DelayComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            if (int.TryParse((DelayComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int delay))
            {
                _settingsData.WordPageDelayMs = delay;
                SettingsManager.SaveData(_settingsData);
            }
        }

        public void SyncThemeSelector()
        {
            _isInitializing = true;
            try { SelectComboByTag(ThemeComboBox, _settingsData.AppTheme ?? "Light"); }
            finally { _isInitializing = false; }
        }
    }
}
