using System;
using System.Windows;
using Microsoft.Win32;

namespace PdfPrintUtility.Services
{
    public static class FileDialogHelper
    {
        public static string? OpenSingleFile(DependencyObject caller, string title, string filter)
        {
            string[]? files = ShowOpenDialog(caller, title, filter, multiselect: false);
            return files != null && files.Length > 0 ? files[0] : null;
        }

        public static string[]? OpenMultipleFiles(DependencyObject caller, string title, string filter)
            => ShowOpenDialog(caller, title, filter, multiselect: true);

        private static string[]? ShowOpenDialog(DependencyObject caller, string title, string filter, bool multiselect)
        {
            Window? owner = Window.GetWindow(caller);

            try
            {
                var ofd = new OpenFileDialog
                {
                    Title = title,
                    Multiselect = multiselect,
                    CheckFileExists = true,
                    Filter = filter
                };

                bool? ok = owner != null ? ofd.ShowDialog(owner) : ofd.ShowDialog();
                return ok == true ? ofd.FileNames : null;
            }
            catch
            {
                using var wfDialog = new System.Windows.Forms.OpenFileDialog
                {
                    Title = title,
                    Multiselect = multiselect,
                    CheckFileExists = true,
                    Filter = filter
                };
                return wfDialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                    ? wfDialog.FileNames
                    : null;
            }
        }
    }
}
