using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PdfPrintUtility.Models
{
    public class PdfPageItem : INotifyPropertyChanged
    {
        private string _sourceFilePath = string.Empty;
        public string SourceFilePath
        {
            get => _sourceFilePath;
            set
            {
                _sourceFilePath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SourceFileName));
                OnPropertyChanged(nameof(CardToolTip));
            }
        }

        private int _sourcePageIndex;
        public int SourcePageIndex
        {
            get => _sourcePageIndex;
            set
            {
                _sourcePageIndex = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SourcePageLabel));
                OnPropertyChanged(nameof(CardToolTip));
            }
        }

        private int _orderIndex = 1;
        public int OrderIndex
        {
            get => _orderIndex;
            set
            {
                if (_orderIndex == value) return;
                _orderIndex = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(OrderLabel));
                OnPropertyChanged(nameof(CardToolTip));
            }
        }

        private BitmapSource? _thumbnail;
        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set { _thumbnail = value; OnPropertyChanged(); }
        }

        private int _rotation;
        public int Rotation
        {
            get => _rotation;
            set
            {
                _rotation = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasRotation));
                OnPropertyChanged(nameof(RotationLabel));
                OnPropertyChanged(nameof(CardToolTip));
            }
        }

        private string _displayName = string.Empty;
        public string DisplayName
        {
            get => _displayName;
            set { _displayName = value; OnPropertyChanged(); }
        }

        private System.Windows.Media.Brush _accentBrush = System.Windows.Media.Brushes.RoyalBlue;
        public System.Windows.Media.Brush AccentBrush
        {
            get => _accentBrush;
            set { _accentBrush = value; OnPropertyChanged(); }
        }

        private bool _isBeingDragged;
        public bool IsBeingDragged
        {
            get => _isBeingDragged;
            set { if (_isBeingDragged != value) { _isBeingDragged = value; OnPropertyChanged(); } }
        }

        private bool _isDropBefore;
        public bool IsDropBefore
        {
            get => _isDropBefore;
            set { if (_isDropBefore != value) { _isDropBefore = value; OnPropertyChanged(); } }
        }

        private bool _isDropAfter;
        public bool IsDropAfter
        {
            get => _isDropAfter;
            set { if (_isDropAfter != value) { _isDropAfter = value; OnPropertyChanged(); } }
        }

        public string SourceFileName => string.IsNullOrEmpty(SourceFilePath) ? string.Empty : Path.GetFileName(SourceFilePath);
        public string SourcePageLabel => $"Orig p.{SourcePageIndex + 1}";
        public string OrderLabel => $"#{OrderIndex}";
        public bool HasRotation => Rotation != 0;
        public string RotationLabel => $"{Rotation}°";
        public string CardToolTip =>
            $"{SourceFileName}\nOriginal Page {SourcePageIndex + 1} · Output Position #{OrderIndex}" +
            (HasRotation ? $" · Rotated {Rotation}°" : string.Empty) +
            "\nClick card to view full screen · Drag card to reorder";

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
