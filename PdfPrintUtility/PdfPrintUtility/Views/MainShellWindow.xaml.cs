using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using AutoUpdaterDotNET;
using PdfPrintUtility.Models;
using PdfPrintUtility.Services;
using PdfPrintUtility.Views.Pages;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace PdfPrintUtility.Views
{
    public partial class MainShellWindow : FluentWindow
    {
        private readonly AppStateService _appState = new AppStateService();
        private readonly SettingsData _settingsData;
        private readonly SnackbarService _snackbarService = new SnackbarService();

        private readonly PrintQueueView _printView;
        private readonly WordExportView _wordView;
        private readonly EditPdfView _editView;
        private readonly ScannerView _scanView;
        private readonly MergeArrangeView _arrangeView;
        private readonly HistoryView _historyView;
        private readonly SettingsView _settingsView;

        public MainShellWindow(List<string> initialFiles)
        {
            InitializeComponent();
            _settingsData = SettingsManager.LoadData();
            AppThemeManager.ApplyTheme(_settingsData.AppTheme);

            _snackbarService.SetSnackbarPresenter(SnackbarHost);
            _appState.AddFiles(initialFiles);
            _appState.NavigationRequested += NavigateTo;
            _appState.ToastRequested += ShowToast;
            _appState.SharedFiles.CollectionChanged += (_, _) => UpdateQueueBadge();

            _printView = new PrintQueueView(_appState, _settingsData);
            _wordView = new WordExportView(_appState, _settingsData);
            _editView = new EditPdfView(_appState, _settingsData);
            _scanView = new ScannerView(_appState, _settingsData);
            _arrangeView = new MergeArrangeView(_appState);
            _historyView = new HistoryView(_appState);
            _settingsView = new SettingsView(_appState, _settingsData, UpdateThemeButtonsUi);

            Loaded += MainShellWindow_Loaded;
            Closing += MainShellWindow_Closing;

            UpdateQueueBadge();
            UpdateThemeButtonsUi();
            NavigateTo("Print");
        }

        private void MainShellWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!double.IsNaN(_settingsData.WindowLeft) && !double.IsNaN(_settingsData.WindowTop))
            {
                Left = _settingsData.WindowLeft;
                Top = _settingsData.WindowTop;
            }
            Width = _settingsData.WindowWidth > 900 ? _settingsData.WindowWidth : 1220;
            Height = _settingsData.WindowHeight > 600 ? _settingsData.WindowHeight : 800;
            if (_settingsData.WindowState == "Maximized")
                WindowState = WindowState.Maximized;

            try
            {
                AutoUpdater.ReportErrors = false;
                AutoUpdater.RunUpdateAsAdmin = false;
                AutoUpdater.Start("Z:\\Software\\PdfPrintUtility\\update.xml");
            }
            catch { }
        }

        private void MainShellWindow_Closing(object? sender, CancelEventArgs e)
        {
            if (WindowState == WindowState.Maximized)
            {
                _settingsData.WindowState = "Maximized";
                _settingsData.WindowLeft = RestoreBounds.Left;
                _settingsData.WindowTop = RestoreBounds.Top;
                _settingsData.WindowWidth = RestoreBounds.Width;
                _settingsData.WindowHeight = RestoreBounds.Height;
            }
            else
            {
                _settingsData.WindowState = "Normal";
                _settingsData.WindowLeft = Left;
                _settingsData.WindowTop = Top;
                _settingsData.WindowWidth = Width;
                _settingsData.WindowHeight = Height;
            }
            SettingsManager.SaveData(_settingsData);
        }

        public void NavigateTo(string tabKey)
        {
            switch (tabKey)
            {
                case "Word":
                    NavWord.IsChecked = true;
                    PageHeaderTitle.Text = "PDF & Image → Word (.docx)";
                    PageHeaderSubtitle.Text = "High-accuracy Gujarati & English OCR powered by Gemini";
                    _wordView.SyncOnActivated();
                    PageHost.Content = _wordView;
                    break;

                case "Edit":
                    NavEdit.IsChecked = true;
                    PageHeaderTitle.Text = "Edit PDF (with AI Copilot)";
                    PageHeaderSubtitle.Text = "Smart AI text replace, Gujarati/English text, signatures, whiteout, & highlights";
                    PageHost.Content = _editView;
                    break;

                case "Scan":
                    NavScan.IsChecked = true;
                    PageHeaderTitle.Text = "Document Scanner";
                    PageHeaderSubtitle.Text = "Scan, crop, rotate, generate tile sheets, and export";
                    PageHost.Content = _scanView;
                    break;

                case "Arrange":
                    NavArrange.IsChecked = true;
                    PageHeaderTitle.Text = "Merge & Page Arranger";
                    PageHeaderSubtitle.Text = "Reorder, rotate, or remove PDF pages before saving";
                    PageHost.Content = _arrangeView;
                    break;

                case "History":
                    NavHistory.IsChecked = true;
                    PageHeaderTitle.Text = "Print History";
                    PageHeaderSubtitle.Text = "Search and review logged office print jobs";
                    _historyView.LoadHistory();
                    PageHost.Content = _historyView;
                    break;

                case "Settings":
                    NavSettings.IsChecked = true;
                    PageHeaderTitle.Text = "Settings & Security";
                    PageHeaderSubtitle.Text = "Appearance theme and encrypted Gemini OCR configuration";
                    _settingsView.SyncThemeSelector();
                    PageHost.Content = _settingsView;
                    break;

                default:
                    NavPrint.IsChecked = true;
                    PageHeaderTitle.Text = "Print";
                    PageHeaderSubtitle.Text = "Manage documents, preview print layout, and send batch jobs";
                    _printView.SyncOnSelection();
                    PageHost.Content = _printView;
                    break;
            }
        }

        private void NavBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton { Tag: string key })
                NavigateTo(key);
        }

        private void QuickThemeBtn_Click(object sender, RoutedEventArgs e)
        {
            _settingsData.AppTheme = AppThemeManager.ToggleLightDark(_settingsData.AppTheme);
            SettingsManager.SaveData(_settingsData);
            UpdateThemeButtonsUi();
            _settingsView.SyncThemeSelector();
        }

        private void UpdateThemeButtonsUi()
        {
            bool dark = AppThemeManager.IsDarkActive;
            QuickThemeIcon.Symbol = dark ? SymbolRegular.WeatherSunny24 : SymbolRegular.WeatherMoon24;
            SidebarThemeIcon.Symbol = dark ? SymbolRegular.WeatherSunny24 : SymbolRegular.WeatherMoon24;
            SidebarThemeLabel.Text = dark ? "Light Mode" : "Dark Mode";
        }

        private void UpdateQueueBadge()
        {
            int count = _appState.SharedFiles.Count;
            NavQueueBadgeText.Text = count.ToString();
            NavQueueBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowToast(string title, string message, ControlAppearance appearance)
        {
            SymbolRegular icon = appearance switch
            {
                ControlAppearance.Success => SymbolRegular.Check24,
                ControlAppearance.Danger => SymbolRegular.DismissCircle24,
                ControlAppearance.Caution => SymbolRegular.ShieldQuestion24,
                _ => SymbolRegular.Sparkle24
            };
            _snackbarService.Show(title, message, appearance, new SymbolIcon(icon), TimeSpan.FromSeconds(4));
        }

        private void Window_DragEnter(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] dropped)
            {
                int added = _appState.AddFiles(dropped);
                if (added > 0) ShowToast("Files Added", $"Added {added} file(s).", ControlAppearance.Success);
            }
        }
    }
}
