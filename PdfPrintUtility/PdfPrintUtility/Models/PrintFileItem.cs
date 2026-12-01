using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using PdfPrintUtility.Services;

namespace PdfPrintUtility.Models
{
    public class PrintFileItem : INotifyPropertyChanged
    {
        private string _filePath = string.Empty;
        public string FilePath
        {
            get => _filePath;
            set
            {
                _filePath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayText));
                OnPropertyChanged(nameof(FileName));
                OnPropertyChanged(nameof(DirectoryName));
                OnPropertyChanged(nameof(FileTypeBadge));
                OnPropertyChanged(nameof(IsPdf));
                OnPropertyChanged(nameof(IsWord));
            }
        }

        private int _rotation = 0;
        public int Rotation
        {
            get => _rotation;
            set
            {
                _rotation = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayText));
                OnPropertyChanged(nameof(RotationLabel));
                OnPropertyChanged(nameof(HasRotation));
            }
        }

        public string FileName => Path.GetFileName(FilePath);
        public string DirectoryName => Path.GetDirectoryName(FilePath) ?? string.Empty;
        public bool HasRotation => Rotation != 0;
        public string RotationLabel => Rotation != 0 ? $"{Rotation}°" : string.Empty;

        public string FileTypeBadge
        {
            get
            {
                string ext = Path.GetExtension(FilePath).ToLowerInvariant();
                if (ext == ".pdf") return "PDF";
                if (System.Array.Exists(PrintManager.WordExtensions, e => e == ext)) return "DOC";
                return "IMG";
            }
        }

        public bool IsPdf => Path.GetExtension(FilePath).Equals(".pdf", System.StringComparison.OrdinalIgnoreCase);
        public bool IsWord => System.Array.Exists(PrintManager.WordExtensions, e => e == Path.GetExtension(FilePath).ToLowerInvariant());

        public string DisplayText => Rotation != 0 ? $"{FileName}  ({Rotation}° CW)" : FileName;

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
