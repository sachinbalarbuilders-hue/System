using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using PdfPrintUtility.Services;
using Wpf.Ui.Controls;

namespace PdfPrintUtility.Views.Pages
{
    public partial class HistoryView : UserControl
    {
        private readonly AppStateService _appState;
        private List<LogEntry> _allEntries = new List<LogEntry>();

        public HistoryView(AppStateService appState)
        {
            InitializeComponent();
            _appState = appState;
            LoadHistory();
        }

        public void LoadHistory()
        {
            _allEntries = Logger.GetHistory();
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            string q = SearchBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(q))
            {
                HistoryDataGrid.ItemsSource = _allEntries;
                return;
            }

            HistoryDataGrid.ItemsSource = _allEntries.Where(e =>
                e.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Printer.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Status.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Username.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
        private void RefreshBtn_Click(object sender, RoutedEventArgs e) => LoadHistory();

        private void ClearBtn_Click(object sender, RoutedEventArgs e)
        {
            var res = System.Windows.MessageBox.Show(
                "Clear all print history logs?", "Confirm",
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
            if (res == System.Windows.MessageBoxResult.Yes)
            {
                Logger.ClearHistory();
                LoadHistory();
                _appState.ShowToast("History Cleared", "All print history entries were removed.", ControlAppearance.Info);
            }
        }
    }
}
