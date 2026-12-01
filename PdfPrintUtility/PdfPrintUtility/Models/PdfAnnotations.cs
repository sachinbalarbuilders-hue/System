using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;

namespace PdfPrintUtility.Models
{
    public enum PdfAnnotationKind
    {
        Text,
        Whiteout,
        Highlight,
        ShapeRect,
        Ink,
        Image
    }

    public readonly record struct NormalizedPoint(double X, double Y);

    /// <summary>
    /// Normalized [0..1] annotation overlay placed on a specific PDF page.
    /// Normalized coordinates ensure crisp scaling across zoom levels and PDF point sizes.
    /// </summary>
    public class PdfAnnotationItem : INotifyPropertyChanged
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public int PageIndex { get; set; }
        public PdfAnnotationKind Kind { get; set; }

        private double _x;
        public double X
        {
            get => _x;
            set { _x = Math.Clamp(value, 0, 1); OnPropertyChanged(); }
        }

        private double _y;
        public double Y
        {
            get => _y;
            set { _y = Math.Clamp(value, 0, 1); OnPropertyChanged(); }
        }

        private double _width;
        public double Width
        {
            get => _width;
            set { _width = Math.Clamp(value, 0.005, 1); OnPropertyChanged(); }
        }

        private double _height;
        public double Height
        {
            get => _height;
            set { _height = Math.Clamp(value, 0.005, 1); OnPropertyChanged(); }
        }

        private string _text = string.Empty;
        public string Text
        {
            get => _text;
            set { _text = value; OnPropertyChanged(); }
        }

        private double _fontSizePt = 12.0;
        public double FontSizePt
        {
            get => _fontSizePt;
            set { _fontSizePt = Math.Clamp(value, 6, 72); OnPropertyChanged(); }
        }

        private string _fontFamilyName = "Nirmala UI";
        public string FontFamilyName
        {
            get => _fontFamilyName;
            set { _fontFamilyName = value; OnPropertyChanged(); }
        }

        private string _colorHex = "#0F172A";
        public string ColorHex
        {
            get => _colorHex;
            set { _colorHex = value; OnPropertyChanged(); }
        }

        private string _backgroundHex = "#FFFFFF";
        public string BackgroundHex
        {
            get => _backgroundHex;
            set { _backgroundHex = value; OnPropertyChanged(); }
        }

        private bool _hasOpaqueBackground;
        public bool HasOpaqueBackground
        {
            get => _hasOpaqueBackground;
            set { _hasOpaqueBackground = value; OnPropertyChanged(); }
        }

        private bool _isBold;
        public bool IsBold
        {
            get => _isBold;
            set { _isBold = value; OnPropertyChanged(); }
        }

        private bool _isItalic;
        public bool IsItalic
        {
            get => _isItalic;
            set { _isItalic = value; OnPropertyChanged(); }
        }

        private TextAlignment _horizontalAlign = TextAlignment.Left;
        public TextAlignment HorizontalAlign
        {
            get => _horizontalAlign;
            set { _horizontalAlign = value; OnPropertyChanged(); }
        }

        private double _topPaddingPt = 1.0;
        public double TopPaddingPt
        {
            get => _topPaddingPt;
            set { _topPaddingPt = Math.Clamp(value, 0, 40); OnPropertyChanged(); }
        }

        private double _strokeWidthPt = 2.0;
        public double StrokeWidthPt
        {
            get => _strokeWidthPt;
            set { _strokeWidthPt = Math.Clamp(value, 0.5, 24); OnPropertyChanged(); }
        }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
        }

        public List<NormalizedPoint> Points { get; set; } = new List<NormalizedPoint>();
        public byte[]? ImageBytes { get; set; }
        public byte[]? MatchedPatchPngBytes { get; set; }

        public PdfAnnotationItem Clone()
        {
            return new PdfAnnotationItem
            {
                Id = Id,
                PageIndex = PageIndex,
                Kind = Kind,
                _x = _x,
                _y = _y,
                _width = _width,
                _height = _height,
                _text = _text,
                _fontSizePt = _fontSizePt,
                _fontFamilyName = _fontFamilyName,
                _colorHex = _colorHex,
                _backgroundHex = _backgroundHex,
                _hasOpaqueBackground = _hasOpaqueBackground,
                _isBold = _isBold,
                _isItalic = _isItalic,
                _horizontalAlign = _horizontalAlign,
                _topPaddingPt = _topPaddingPt,
                _strokeWidthPt = _strokeWidthPt,
                Points = Points.ToList(),
                ImageBytes = ImageBytes != null ? (byte[])ImageBytes.Clone() : null,
                MatchedPatchPngBytes = MatchedPatchPngBytes != null ? (byte[])MatchedPatchPngBytes.Clone() : null
            };
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public class EditablePdfPageState
    {
        public int OriginalPageIndex { get; set; }
        public int ExtraRotation { get; set; }
        public List<PdfAnnotationItem> Annotations { get; set; } = new List<PdfAnnotationItem>();
    }
}
