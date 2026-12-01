using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using PdfPrintUtility.Models;
using Wpf.Ui.Controls;

namespace PdfPrintUtility.Services
{
    public sealed class AppStateService
    {
        private static readonly string[] AllSupportedExtensions =
        {
            ".pdf", ".doc", ".docx", ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".tif", ".gif"
        };

        public ObservableCollection<PrintFileItem> SharedFiles { get; } = new ObservableCollection<PrintFileItem>();
        public string SharedPageRange { get; set; } = string.Empty;

        public event Action<string>? NavigationRequested;
        public event Action<string, string, ControlAppearance>? ToastRequested;

        public int AddFiles(IEnumerable<string> paths)
        {
            int added = 0;
            foreach (string path in paths)
            {
                if (!File.Exists(path)) continue;
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (!Array.Exists(AllSupportedExtensions, x => x == ext)) continue;
                if (SharedFiles.Any(f => f.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;

                SharedFiles.Add(new PrintFileItem { FilePath = path });
                added++;
            }
            return added;
        }

        public void NavigateTo(string tabKey) => NavigationRequested?.Invoke(tabKey);

        public void ShowToast(string title, string message, ControlAppearance appearance = ControlAppearance.Info)
            => ToastRequested?.Invoke(title, message, appearance);
    }
}
