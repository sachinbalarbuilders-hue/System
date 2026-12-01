using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PdfPrintUtility.Converters
{
    /// <summary>
    /// Returns Visible when count == 0 (for empty states) or Visible when count > 0 when Invert=true.
    /// </summary>
    public sealed class CountToVisibilityConverter : IValueConverter
    {
        public bool ShowWhenNonEmpty { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int count = value is int i ? i : 0;
            bool visible = ShowWhenNonEmpty ? count > 0 : count == 0;
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
