using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using PdfiumViewer;
using PdfPrintUtility.Models;
using PdfPrintUtility.Services;
using Wpf.Ui.Controls;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using Path = System.IO.Path;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace PdfPrintUtility.Views.Pages
{
    public enum EditorToolMode
    {
        Select,
        AiSmartEdit,
        Text,
        Whiteout,
        Highlight,
        Ink,
        ShapeRect
    }

    public partial class EditPdfView : UserControl
    {
        private readonly AppStateService _appState;
        private readonly SettingsData _settingsData;

        private string? _currentPdfPath;
        private readonly List<EditablePdfPageState> _pageStates = new List<EditablePdfPageState>();
        private int _currentPageListIndex;
        private BitmapSource? _currentPageBitmap;
        private double _zoom = 1.0;

        private EditorToolMode _toolMode = EditorToolMode.Select;
        private string _activeColorHex = "#0F172A";
        private string _activeFontFamily = "Times New Roman";
        private double _activeFontSizePt = 12.0;
        private bool _activeBold;
        private bool _activeItalic;
        private TextAlignment _activeAlign = TextAlignment.Left;
        private bool _activeOpaqueBg = true;
        private double _activeStrokePt = 2.5;
        private bool _isSyncingToolbar;

        private double _pageWidthPt = 595;
        private double _pageHeightPt = 842;
        private string _embeddedFontsHint = string.Empty;

        // Undo/Redo stacks per page index (snapshots of annotation lists)
        private readonly Dictionary<int, Stack<List<PdfAnnotationItem>>> _undoStacks = new();
        private readonly Dictionary<int, Stack<List<PdfAnnotationItem>>> _redoStacks = new();

        private PdfAnnotationItem? _selectedAnnotation;
        private PdfAnnotationItem? _editingTextAnnotation;

        // Mouse interaction state
        private bool _isDrawingShape;
        private bool _isDraggingAnnotation;
        private bool _isResizingAnnotation;
        private Point _canvasStartPt;
        private Point _dragLastPt;
        private PdfAnnotationItem? _activeInkItem;
        private Polyline? _activeInkVisual;

        // Pending AI region box
        private Rect _pendingAiNormRect;

        private readonly ObservableCollection<AiPageSuggestion> _aiSuggestions = new();

        public EditPdfView(AppStateService appState, SettingsData settingsData)
        {
            InitializeComponent();
            _appState = appState;
            _settingsData = settingsData;
            AiSuggestionsList.ItemsSource = _aiSuggestions;
        }

        private EditablePdfPageState? CurrentPageState =>
            (_currentPageListIndex >= 0 && _currentPageListIndex < _pageStates.Count)
                ? _pageStates[_currentPageListIndex]
                : null;

        #region PDF Loading & Page Rendering

        private async void OpenPdfBtn_Click(object sender, RoutedEventArgs e)
        {
            string? path = FileDialogHelper.OpenSingleFile(
                this, "Select PDF to Edit", "PDF Files (*.pdf)|*.pdf");
            if (!string.IsNullOrEmpty(path))
                await LoadPdfAsync(path);
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private async void OnDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;

            string? firstPdf = files.FirstOrDefault(f =>
                File.Exists(f) && Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase));
            if (firstPdf != null)
            {
                e.Handled = true;
                await LoadPdfAsync(firstPdf);
            }
        }

        public async Task LoadPdfAsync(string pdfPath)
        {
            if (!File.Exists(pdfPath)) return;

            CancelInlineTextEdit(commit: false);
            CancelAiRegionPopover();
            ShowBusy("Opening PDF...");

            try
            {
                int pageCount = await Task.Run(() =>
                {
                    using var doc = PdfDocument.Load(pdfPath);
                    return doc.PageCount;
                });

                _currentPdfPath = pdfPath;
                _pageStates.Clear();
                _undoStacks.Clear();
                _redoStacks.Clear();
                _selectedAnnotation = null;
                _aiSuggestions.Clear();
                UpdateSuggestionsHeader();

                for (int i = 0; i < pageCount; i++)
                {
                    _pageStates.Add(new EditablePdfPageState { OriginalPageIndex = i });
                    _undoStacks[i] = new Stack<List<PdfAnnotationItem>>();
                    _redoStacks[i] = new Stack<List<PdfAnnotationItem>>();
                }

                _currentPageListIndex = 0;
                EmptyEditorState.Visibility = Visibility.Collapsed;
                PagePaperBorder.Visibility = Visibility.Visible;
                SavePdfBtn.IsEnabled = true;
                SignatureBtn.IsEnabled = true;
                RotatePageBtn.IsEnabled = true;
                AnalyzePageBtn.IsEnabled = true;

                await RenderCurrentPageAsync();
            }
            catch (Exception ex)
            {
                _appState.ShowToast("Open Failed", ex.Message, ControlAppearance.Danger);
            }
            finally
            {
                HideBusy();
            }
        }

        private async Task RenderCurrentPageAsync()
        {
            var ps = CurrentPageState;
            if (ps == null || string.IsNullOrEmpty(_currentPdfPath)) return;

            int origIdx = ps.OriginalPageIndex;
            int rot = ps.ExtraRotation;
            string path = _currentPdfPath;

            var (rendered, wPt, hPt, fontHints) = await Task.Run(() =>
            {
                var bmp = PdfRenderHelper.RenderPageFromFile(path, origIdx, rot, dpi: 150f);
                var (w, h) = PdfRenderHelper.GetPageVisualSizePt(path, origIdx, rot);
                string hints = PdfRenderHelper.GetPageEmbeddedFontHints(path, origIdx);
                return (bmp, w, h, hints);
            });

            if (rendered == null) return;
            _currentPageBitmap = rendered;
            _pageWidthPt = wPt;
            _pageHeightPt = hPt;
            _embeddedFontsHint = fontHints;
            PageBackgroundImage.Source = rendered;

            UpdateCanvasDimensions();
            RedrawAnnotations();
            UpdateNavControls();
            UpdateUndoRedoButtons();
        }

        private void UpdateCanvasDimensions()
        {
            if (_currentPageBitmap == null) return;
            // Base logical size normalized at 96 DIP relative to 150 DPI render
            double baseW = _currentPageBitmap.PixelWidth * (96.0 / 150.0);
            double baseH = _currentPageBitmap.PixelHeight * (96.0 / 150.0);

            double w = Math.Max(100, baseW * _zoom);
            double h = Math.Max(100, baseH * _zoom);

            PageStageGrid.Width = w;
            PageStageGrid.Height = h;
            AnnotationCanvas.Width = w;
            AnnotationCanvas.Height = h;
            ZoomPercentText.Text = $"{Math.Round(_zoom * 100)}%";
        }

        private void UpdateNavControls()
        {
            int count = _pageStates.Count;
            PageCounterText.Text = count == 0 ? "Page 0 / 0" : $"Page {_currentPageListIndex + 1} / {count}";
            PrevPageBtn.IsEnabled = _currentPageListIndex > 0;
            NextPageBtn.IsEnabled = _currentPageListIndex < count - 1;
        }

        #endregion

        #region Annotation Rendering & Selection Handles

        private void RedrawAnnotations()
        {
            AnnotationCanvas.Children.Clear();
            var ps = CurrentPageState;
            if (ps == null) return;

            double cw = AnnotationCanvas.Width;
            double ch = AnnotationCanvas.Height;
            if (cw <= 0 || ch <= 0) return;

            foreach (var ann in ps.Annotations)
            {
                FrameworkElement? visual = CreateVisualForAnnotation(ann, cw, ch);
                if (visual == null) continue;
                AnnotationCanvas.Children.Add(visual);

                if (ReferenceEquals(ann, _selectedAnnotation))
                    AddSelectionAdornment(ann, cw, ch);
            }

            DeleteAnnBtn.IsEnabled = _selectedAnnotation != null;
        }

        private FrameworkElement? CreateVisualForAnnotation(PdfAnnotationItem ann, double cw, double ch)
        {
            double x = ann.X * cw;
            double y = ann.Y * ch;
            double w = Math.Max(8, ann.Width * cw);
            double h = Math.Max(8, ann.Height * ch);

            switch (ann.Kind)
            {
                case PdfAnnotationKind.Whiteout:
                {
                    if (ann.MatchedPatchPngBytes != null && ann.MatchedPatchPngBytes.Length > 0)
                    {
                        var img = new System.Windows.Controls.Image
                        {
                            Source = DecodePng(ann.MatchedPatchPngBytes),
                            Width = w,
                            Height = h,
                            Stretch = Stretch.Fill,
                            Tag = ann
                        };
                        Canvas.SetLeft(img, x);
                        Canvas.SetTop(img, y);
                        return img;
                    }
                    var border = new Border
                    {
                        Width = w,
                        Height = h,
                        Background = CreateBrush(ann.ColorHex, Brushes.White),
                        Tag = ann
                    };
                    Canvas.SetLeft(border, x);
                    Canvas.SetTop(border, y);
                    return border;
                }
                case PdfAnnotationKind.Highlight:
                {
                    var baseBrush = CreateBrush(ann.ColorHex, Brushes.Yellow);
                    var border = new Border
                    {
                        Width = w,
                        Height = h,
                        Background = new SolidColorBrush(Color.FromArgb(105, baseBrush.Color.R, baseBrush.Color.G, baseBrush.Color.B)),
                        Tag = ann
                    };
                    Canvas.SetLeft(border, x);
                    Canvas.SetTop(border, y);
                    return border;
                }
                case PdfAnnotationKind.ShapeRect:
                {
                    var border = new Border
                    {
                        Width = w,
                        Height = h,
                        BorderBrush = CreateBrush(ann.ColorHex, Brushes.RoyalBlue),
                        BorderThickness = new Thickness(ann.StrokeWidthPt * _zoom),
                        Background = Brushes.Transparent,
                        Tag = ann
                    };
                    Canvas.SetLeft(border, x);
                    Canvas.SetTop(border, y);
                    return border;
                }
                case PdfAnnotationKind.Ink:
                {
                    var poly = new Polyline
                    {
                        Stroke = CreateBrush(ann.ColorHex, Brushes.Black),
                        StrokeThickness = ann.StrokeWidthPt * _zoom,
                        StrokeLineJoin = PenLineJoin.Round,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        Tag = ann
                    };
                    foreach (var pt in ann.Points)
                        poly.Points.Add(new Point(pt.X * cw, pt.Y * ch));
                    return poly;
                }
                case PdfAnnotationKind.Image:
                {
                    if (ann.ImageBytes == null || ann.ImageBytes.Length == 0) return null;
                    var imgSrc = DecodePng(ann.ImageBytes);
                    var img = new System.Windows.Controls.Image
                    {
                        Source = imgSrc,
                        Width = w,
                        Height = h,
                        Stretch = Stretch.Fill,
                        Tag = ann
                    };
                    Canvas.SetLeft(img, x);
                    Canvas.SetTop(img, y);
                    return img;
                }
                case PdfAnnotationKind.Text:
                {
                    var container = new Border
                    {
                        Width = w,
                        MinHeight = h,
                        Background = ann.HasOpaqueBackground ? CreateBrush(ann.BackgroundHex, Brushes.White) : Brushes.Transparent,
                        Padding = new Thickness(0, ann.TopPaddingPt * (96.0 / 72.0) * _zoom, 0, 0),
                        Tag = ann
                    };
                    var tb = new System.Windows.Controls.TextBlock
                    {
                        Text = string.IsNullOrEmpty(ann.Text) ? "Double-click to type" : ann.Text,
                        FontFamily = new FontFamily(ann.FontFamilyName),
                        FontSize = ann.FontSizePt * (96.0 / 72.0) * _zoom,
                        FontWeight = ann.IsBold ? FontWeights.Bold : FontWeights.Normal,
                        FontStyle = ann.IsItalic ? FontStyles.Italic : FontStyles.Normal,
                        TextAlignment = ann.HorizontalAlign,
                        Foreground = CreateBrush(ann.ColorHex, Brushes.Black),
                        Opacity = string.IsNullOrEmpty(ann.Text) ? 0.45 : 1.0,
                        TextWrapping = TextWrapping.Wrap
                    };
                    container.Child = tb;
                    Canvas.SetLeft(container, x);
                    Canvas.SetTop(container, y);
                    return container;
                }
                default:
                    return null;
            }
        }

        private void AddSelectionAdornment(PdfAnnotationItem ann, double cw, double ch)
        {
            double x = ann.X * cw;
            double y = ann.Y * ch;
            double w = Math.Max(14, ann.Width * cw);
            double h = Math.Max(14, ann.Height * ch);

            var frame = new Border
            {
                Width = w + 6,
                Height = h + 6,
                BorderBrush = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
                BorderThickness = new Thickness(1.5),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(frame, x - 3);
            Canvas.SetTop(frame, y - 3);
            AnnotationCanvas.Children.Add(frame);

            if (ann.Kind != PdfAnnotationKind.Ink)
            {
                var resizeHandle = new Border
                {
                    Width = 11,
                    Height = 11,
                    CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
                    BorderBrush = Brushes.White,
                    BorderThickness = new Thickness(1.5),
                    Cursor = Cursors.SizeNWSE,
                    Tag = "RESIZE_HANDLE"
                };
                Canvas.SetLeft(resizeHandle, x + w - 4);
                Canvas.SetTop(resizeHandle, y + h - 4);
                AnnotationCanvas.Children.Add(resizeHandle);
            }
        }

        #endregion

        #region Canvas Mouse Interaction (Draw, Select, Move, Resize, Inline Text, AI Region)

        private void AnnotationCanvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (CurrentPageState == null) return;
            CommitInlineTextIfOpen();
            Focus();

            Point pos = e.GetPosition(AnnotationCanvas);
            double cw = AnnotationCanvas.Width;
            double ch = AnnotationCanvas.Height;
            if (cw <= 0 || ch <= 0) return;

            if (_toolMode == EditorToolMode.Select)
            {
                if (e.OriginalSource is FrameworkElement fe && Equals(fe.Tag, "RESIZE_HANDLE") && _selectedAnnotation != null)
                {
                    PushUndoSnapshot();
                    _isResizingAnnotation = true;
                    _dragLastPt = pos;
                    AnnotationCanvas.CaptureMouse();
                    return;
                }

                var hitAnn = FindAnnotationAt(pos, cw, ch);
                _selectedAnnotation = hitAnn;
                SyncToolbarFromSelected();
                RedrawAnnotations();

                if (hitAnn != null)
                {
                    if (e.ClickCount == 2 && hitAnn.Kind == PdfAnnotationKind.Text)
                    {
                        BeginInlineTextEdit(hitAnn);
                        return;
                    }

                    PushUndoSnapshot();
                    _isDraggingAnnotation = true;
                    _dragLastPt = pos;
                    AnnotationCanvas.CaptureMouse();
                }
                return;
            }

            if (_toolMode == EditorToolMode.Text)
            {
                PushUndoSnapshot();
                var textAnn = new PdfAnnotationItem
                {
                    PageIndex = _currentPageListIndex,
                    Kind = PdfAnnotationKind.Text,
                    X = pos.X / cw,
                    Y = pos.Y / ch,
                    Width = 0.24,
                    Height = 0.045,
                    Text = "",
                    FontFamilyName = _activeFontFamily,
                    FontSizePt = _activeFontSizePt,
                    IsBold = _activeBold,
                    IsItalic = _activeItalic,
                    HorizontalAlign = _activeAlign,
                    TopPaddingPt = 0,
                    ColorHex = _activeColorHex == "#FFFFFF" ? "#0F172A" : _activeColorHex,
                    HasOpaqueBackground = _activeOpaqueBg,
                    BackgroundHex = "#FFFFFF"
                };
                CurrentPageState.Annotations.Add(textAnn);
                _selectedAnnotation = textAnn;
                RedrawAnnotations();
                BeginInlineTextEdit(textAnn);
                SwitchToSelectMode();
                return;
            }

            if (_toolMode == EditorToolMode.Ink)
            {
                PushUndoSnapshot();
                _activeInkItem = new PdfAnnotationItem
                {
                    PageIndex = _currentPageListIndex,
                    Kind = PdfAnnotationKind.Ink,
                    ColorHex = _activeColorHex,
                    StrokeWidthPt = _activeStrokePt,
                    Points = new List<NormalizedPoint> { new NormalizedPoint(pos.X / cw, pos.Y / ch) }
                };
                _activeInkVisual = new Polyline
                {
                    Stroke = CreateBrush(_activeColorHex, Brushes.Black),
                    StrokeThickness = _activeStrokePt * _zoom,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                };
                _activeInkVisual.Points.Add(pos);
                AnnotationCanvas.Children.Add(_activeInkVisual);
                AnnotationCanvas.CaptureMouse();
                return;
            }

            // Box-drawn tools: AiSmartEdit, Whiteout, Highlight, ShapeRect
            CancelAiRegionPopover();
            _isDrawingShape = true;
            _canvasStartPt = pos;
            ShowRubberBand(pos, pos);
            AnnotationCanvas.CaptureMouse();
        }

        private void AnnotationCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (CurrentPageState == null) return;
            Point pos = e.GetPosition(AnnotationCanvas);
            double cw = AnnotationCanvas.Width;
            double ch = AnnotationCanvas.Height;
            if (cw <= 0 || ch <= 0) return;

            pos = new Point(Math.Clamp(pos.X, 0, cw), Math.Clamp(pos.Y, 0, ch));

            if (_isDraggingAnnotation && _selectedAnnotation != null)
            {
                double dx = (pos.X - _dragLastPt.X) / cw;
                double dy = (pos.Y - _dragLastPt.Y) / ch;
                if (_selectedAnnotation.Kind == PdfAnnotationKind.Ink)
                {
                    for (int i = 0; i < _selectedAnnotation.Points.Count; i++)
                    {
                        var p = _selectedAnnotation.Points[i];
                        _selectedAnnotation.Points[i] = new NormalizedPoint(Math.Clamp(p.X + dx, 0, 1), Math.Clamp(p.Y + dy, 0, 1));
                    }
                }
                _selectedAnnotation.X = Math.Clamp(_selectedAnnotation.X + dx, 0, Math.Max(0, 1 - _selectedAnnotation.Width));
                _selectedAnnotation.Y = Math.Clamp(_selectedAnnotation.Y + dy, 0, Math.Max(0, 1 - _selectedAnnotation.Height));
                _dragLastPt = pos;
                RedrawAnnotations();
                return;
            }

            if (_isResizingAnnotation && _selectedAnnotation != null)
            {
                double dx = (pos.X - _dragLastPt.X) / cw;
                double dy = (pos.Y - _dragLastPt.Y) / ch;
                _selectedAnnotation.Width = Math.Clamp(_selectedAnnotation.Width + dx, 0.02, 1 - _selectedAnnotation.X);
                _selectedAnnotation.Height = Math.Clamp(_selectedAnnotation.Height + dy, 0.015, 1 - _selectedAnnotation.Y);
                _dragLastPt = pos;
                RedrawAnnotations();
                return;
            }

            if (_activeInkItem != null && _activeInkVisual != null)
            {
                _activeInkItem.Points.Add(new NormalizedPoint(pos.X / cw, pos.Y / ch));
                _activeInkVisual.Points.Add(pos);
                return;
            }

            if (_isDrawingShape)
            {
                ShowRubberBand(_canvasStartPt, pos);
            }
        }

        private void AnnotationCanvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (AnnotationCanvas.IsMouseCaptured) AnnotationCanvas.ReleaseMouseCapture();

            if (_isDraggingAnnotation || _isResizingAnnotation)
            {
                _isDraggingAnnotation = false;
                _isResizingAnnotation = false;
                return;
            }

            double cw = AnnotationCanvas.Width;
            double ch = AnnotationCanvas.Height;

            if (_activeInkItem != null)
            {
                if (_activeInkItem.Points.Count >= 2 && CurrentPageState != null)
                {
                    double minX = _activeInkItem.Points.Min(p => p.X);
                    double maxX = _activeInkItem.Points.Max(p => p.X);
                    double minY = _activeInkItem.Points.Min(p => p.Y);
                    double maxY = _activeInkItem.Points.Max(p => p.Y);
                    _activeInkItem.X = minX;
                    _activeInkItem.Y = minY;
                    _activeInkItem.Width = Math.Max(0.01, maxX - minX);
                    _activeInkItem.Height = Math.Max(0.01, maxY - minY);
                    CurrentPageState.Annotations.Add(_activeInkItem);
                    _selectedAnnotation = _activeInkItem;
                }
                _activeInkItem = null;
                _activeInkVisual = null;
                RedrawAnnotations();
                return;
            }

            if (_isDrawingShape && CurrentPageState != null && cw > 0 && ch > 0)
            {
                _isDrawingShape = false;
                RubberBandRect.Visibility = Visibility.Collapsed;

                Point endPt = e.GetPosition(AnnotationCanvas);
                endPt = new Point(Math.Clamp(endPt.X, 0, cw), Math.Clamp(endPt.Y, 0, ch));

                double rx = Math.Min(_canvasStartPt.X, endPt.X) / cw;
                double ry = Math.Min(_canvasStartPt.Y, endPt.Y) / ch;
                double rw = Math.Abs(endPt.X - _canvasStartPt.X) / cw;
                double rh = Math.Abs(endPt.Y - _canvasStartPt.Y) / ch;

                if (rw < 0.01 || rh < 0.008) return;

                if (_toolMode == EditorToolMode.AiSmartEdit)
                {
                    _pendingAiNormRect = new Rect(rx, ry, rw, rh);
                    ShowRubberBand(new Point(rx * cw, ry * ch), new Point((rx + rw) * cw, (ry + rh) * ch));
                    AiRegionInstructionBox.Text = string.Empty;
                    AiRegionPromptBar.Visibility = Visibility.Visible;
                    AiRegionInstructionBox.Focus();
                    return;
                }

                PushUndoSnapshot();
                var kind = _toolMode switch
                {
                    EditorToolMode.Whiteout => PdfAnnotationKind.Whiteout,
                    EditorToolMode.Highlight => PdfAnnotationKind.Highlight,
                    _ => PdfAnnotationKind.ShapeRect
                };
                string color = kind switch
                {
                    PdfAnnotationKind.Whiteout => _activeColorHex == "#0F172A" ? "#0F172A" : "#FFFFFF",
                    PdfAnnotationKind.Highlight => _activeColorHex == "#0F172A" ? "#FEF08A" : _activeColorHex,
                    _ => _activeColorHex
                };

                var item = new PdfAnnotationItem
                {
                    PageIndex = _currentPageListIndex,
                    Kind = kind,
                    X = rx,
                    Y = ry,
                    Width = rw,
                    Height = rh,
                    ColorHex = color,
                    StrokeWidthPt = _activeStrokePt
                };
                CurrentPageState.Annotations.Add(item);
                _selectedAnnotation = item;
                RedrawAnnotations();
            }
        }

        private void ShowRubberBand(Point p1, Point p2)
        {
            double x = Math.Min(p1.X, p2.X);
            double y = Math.Min(p1.Y, p2.Y);
            double w = Math.Max(4, Math.Abs(p2.X - p1.X));
            double h = Math.Max(4, Math.Abs(p2.Y - p1.Y));

            bool isAi = _toolMode == EditorToolMode.AiSmartEdit;
            RubberBandRect.BorderBrush = CreateBrush(isAi ? "#7C3AED" : "#2563EB", Brushes.Blue);
            RubberBandRect.Background = new SolidColorBrush(isAi ? Color.FromArgb(35, 124, 58, 237) : Color.FromArgb(30, 37, 99, 235));
            Canvas.SetLeft(RubberBandRect, x);
            Canvas.SetTop(RubberBandRect, y);
            RubberBandRect.Width = w;
            RubberBandRect.Height = h;
            RubberBandRect.Visibility = Visibility.Visible;
        }

        private PdfAnnotationItem? FindAnnotationAt(Point canvasPt, double cw, double ch)
        {
            var ps = CurrentPageState;
            if (ps == null) return null;

            double nx = canvasPt.X / cw;
            double ny = canvasPt.Y / ch;

            for (int i = ps.Annotations.Count - 1; i >= 0; i--)
            {
                var a = ps.Annotations[i];
                if (nx >= a.X - 0.01 && nx <= a.X + a.Width + 0.01 &&
                    ny >= a.Y - 0.01 && ny <= a.Y + a.Height + 0.01)
                    return a;
            }
            return null;
        }

        private void BeginInlineTextEdit(PdfAnnotationItem textAnn)
        {
            _editingTextAnnotation = textAnn;
            double cw = AnnotationCanvas.Width;
            double ch = AnnotationCanvas.Height;

            Point stageOrigin = PageStageGrid.TranslatePoint(new Point(textAnn.X * cw, textAnn.Y * ch), EditorStageRoot);
            InlineTextBox.Text = textAnn.Text;
            InlineTextBox.FontFamily = new FontFamily(textAnn.FontFamilyName);
            InlineTextBox.FontSize = textAnn.FontSizePt * (96.0 / 72.0) * _zoom;
            InlineTextBox.FontWeight = textAnn.IsBold ? FontWeights.Bold : FontWeights.Normal;
            InlineTextBox.FontStyle = textAnn.IsItalic ? FontStyles.Italic : FontStyles.Normal;
            InlineTextBox.TextAlignment = textAnn.HorizontalAlign;
            InlineTextBox.Foreground = CreateBrush(textAnn.ColorHex, Brushes.Black);
            InlineTextBox.Width = Math.Max(140, textAnn.Width * cw);

            InlineTextOverlay.Margin = new Thickness(
                Math.Max(8, stageOrigin.X),
                Math.Max(8, stageOrigin.Y),
                0, 0);
            InlineTextOverlay.Visibility = Visibility.Visible;
            InlineTextBox.Focus();
            InlineTextBox.SelectAll();
        }

        private void CommitInlineText_Click(object sender, RoutedEventArgs e) => CommitInlineTextIfOpen();

        private void InlineTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CancelInlineTextEdit(commit: false);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                CommitInlineTextIfOpen();
                e.Handled = true;
            }
        }

        private void CommitInlineTextIfOpen()
        {
            if (InlineTextOverlay.Visibility != Visibility.Visible || _editingTextAnnotation == null) return;
            _editingTextAnnotation.Text = InlineTextBox.Text;
            _editingTextAnnotation = null;
            InlineTextOverlay.Visibility = Visibility.Collapsed;
            RedrawAnnotations();
        }

        private void CancelInlineTextEdit(bool commit)
        {
            if (commit) { CommitInlineTextIfOpen(); return; }
            _editingTextAnnotation = null;
            InlineTextOverlay.Visibility = Visibility.Collapsed;
        }

        #endregion

        #region AI Smart Edit (Selected Box) & AI Copilot (Whole Page)

        private void CancelAiRegion_Click(object sender, RoutedEventArgs e) => CancelAiRegionPopover();

        private void CancelAiRegionPopover()
        {
            AiRegionPromptBar.Visibility = Visibility.Collapsed;
            RubberBandRect.Visibility = Visibility.Collapsed;
        }

        private async void AiRegionInstructionBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await ExecuteAiRegionReplaceAsync();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelAiRegionPopover();
            }
        }

        private async void RunAiRegion_Click(object sender, RoutedEventArgs e)
            => await ExecuteAiRegionReplaceAsync();

        private async Task ExecuteAiRegionReplaceAsync()
        {
            if (_currentPageBitmap == null || CurrentPageState == null || string.IsNullOrEmpty(_currentPdfPath)) return;
            if (!EnsureGeminiKeyConfigured()) return;

            string instruction = AiRegionInstructionBox.Text;
            var rect = _pendingAiNormRect;
            CancelAiRegionPopover();

            ShowBusy("Gemini AI is reading & matching document font...");
            try
            {
                string path = _currentPdfPath;
                int origIdx = CurrentPageState.OriginalPageIndex;
                int rot = CurrentPageState.ExtraRotation;
                BitmapSource hdPage = await Task.Run(() =>
                    PdfRenderHelper.RenderPageFromFile(path, origIdx, rot, dpi: 240f)) ?? _currentPageBitmap;

                byte[] cropPng = PdfRenderHelper.CropNormalizedRegionToPng(
                    hdPage, rect.X, rect.Y, rect.Width, rect.Height);

                double regionW = rect.Width * _pageWidthPt;
                double regionH = rect.Height * _pageHeightPt;

                var res = await GeminiPdfEditService.InspectRegionAsync(
                    cropPng, _settingsData.GeminiApiKey, _settingsData.GeminiModel,
                    instruction, regionW, regionH, _embeddedFontsHint);

                PushUndoSnapshot();
                string finalText = !string.IsNullOrWhiteSpace(res.ReplacementText) ? res.ReplacementText : res.DetectedText;

                var placedText = PlaceSeamlessTextReplacement(
                    hdPage,
                    rect.X,
                    rect.Y,
                    rect.Width,
                    Math.Max(rect.Height, 0.024),
                    finalText,
                    res.FontFamilyName,
                    res.EstimatedFontPt,
                    res.IsBold,
                    res.IsItalic,
                    res.Alignment,
                    explicitTextColorHex: res.TextColorHex,
                    addCoverPatch: true);

                _selectedAnnotation = placedText;
                SyncToolbarFromSelected();
                RedrawAnnotations();
                SwitchToSelectMode();

                if (string.IsNullOrWhiteSpace(instruction))
                    BeginInlineTextEdit(placedText);

                _appState.ShowToast("AI Edit Applied",
                    string.IsNullOrWhiteSpace(res.Summary)
                        ? $"Matched {res.FontFamilyName} {res.EstimatedFontPt:F1}pt. Double-click text anytime to tweak."
                        : res.Summary,
                    ControlAppearance.Success);
            }
            catch (Exception ex)
            {
                _appState.ShowToast("AI Region Edit Failed", ex.Message, ControlAppearance.Danger);
            }
            finally
            {
                HideBusy();
            }
        }

        private void AiPresetChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string prompt })
            {
                AiGoalTextBox.Text = prompt;
                if (AnalyzePageBtn.IsEnabled)
                    AnalyzePageBtn_Click(sender, e);
            }
        }

        private async void AnalyzePageBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPageBitmap == null) return;
            if (!EnsureGeminiKeyConfigured()) return;

            ShowBusy("Gemini AI is analyzing page typography & edits...");
            try
            {
                byte[] pagePng = PdfRenderHelper.EncodeBitmapSourceToPng(_currentPageBitmap);
                var items = await GeminiPdfEditService.AnalyzePageAsync(
                    pagePng, _settingsData.GeminiApiKey, _settingsData.GeminiModel,
                    AiGoalTextBox.Text, _pageWidthPt, _pageHeightPt, _embeddedFontsHint);

                _aiSuggestions.Clear();
                foreach (var it in items) _aiSuggestions.Add(it);
                UpdateSuggestionsHeader();

                if (items.Count == 0)
                    _appState.ShowToast("AI Copilot", "No matching items were found for this instruction on the current page.", ControlAppearance.Info);
            }
            catch (Exception ex)
            {
                _appState.ShowToast("AI Analysis Failed", ex.Message, ControlAppearance.Danger);
            }
            finally
            {
                HideBusy();
            }
        }

        private void ApplySingleSuggestion_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: AiPageSuggestion s } || CurrentPageState == null) return;
            PushUndoSnapshot();
            var placed = ApplySuggestionInternal(s);
            if (placed != null)
            {
                _selectedAnnotation = placed;
                SyncToolbarFromSelected();
            }
            _aiSuggestions.Remove(s);
            UpdateSuggestionsHeader();
            RedrawAnnotations();
        }

        private void ApplyAllAiBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_aiSuggestions.Count == 0 || CurrentPageState == null) return;
            PushUndoSnapshot();
            PdfAnnotationItem? lastPlaced = null;
            foreach (var s in _aiSuggestions.ToList())
                lastPlaced = ApplySuggestionInternal(s) ?? lastPlaced;

            if (lastPlaced != null)
            {
                _selectedAnnotation = lastPlaced;
                SyncToolbarFromSelected();
            }
            _aiSuggestions.Clear();
            UpdateSuggestionsHeader();
            RedrawAnnotations();
            _appState.ShowToast("AI Suggestions Applied", "Matched document font, size & color. Select any text to fine-tune.", ControlAppearance.Success);
        }

        private PdfAnnotationItem? ApplySuggestionInternal(AiPageSuggestion s)
        {
            if (CurrentPageState == null || _currentPageBitmap == null) return null;

            double x = Math.Clamp(s.XMin, 0, 0.98);
            double y = Math.Clamp(s.YMin, 0, 0.98);
            double w = Math.Clamp(s.XMax - s.XMin, 0.03, 1 - x);
            double h = Math.Clamp(s.YMax - s.YMin, 0.018, 1 - y);

            if (s.Action == "highlight")
            {
                var hl = new PdfAnnotationItem
                {
                    PageIndex = _currentPageListIndex,
                    Kind = PdfAnnotationKind.Highlight,
                    X = x,
                    Y = y,
                    Width = w,
                    Height = h,
                    ColorHex = "#FEF08A"
                };
                CurrentPageState.Annotations.Add(hl);
                return hl;
            }
            if (s.Action == "redact")
            {
                var rd = new PdfAnnotationItem
                {
                    PageIndex = _currentPageListIndex,
                    Kind = PdfAnnotationKind.Whiteout,
                    X = Math.Max(0, x - 0.003),
                    Y = Math.Max(0, y - 0.002),
                    Width = Math.Min(1 - Math.Max(0, x - 0.003), w + 0.01),
                    Height = Math.Min(1 - Math.Max(0, y - 0.002), h + 0.004),
                    ColorHex = "#0F172A"
                };
                CurrentPageState.Annotations.Add(rd);
                return rd;
            }

            string text = string.IsNullOrWhiteSpace(s.NewText) ? s.OriginalText : s.NewText;
            return PlaceSeamlessTextReplacement(
                _currentPageBitmap,
                x, y, w, h,
                text,
                s.FontFamilyName,
                s.EstimatedFontPt,
                s.IsBold,
                s.IsItalic,
                s.Alignment,
                explicitTextColorHex: null,
                addCoverPatch: s.Action == "replace");
        }

        /// <summary>
        /// Places a paper-blended cover box (expanded cleanly to prevent trailing ink slivers)
        /// beneath a crisp font- and color-matched editable text overlay.
        /// </summary>
        private PdfAnnotationItem PlaceSeamlessTextReplacement(
            BitmapSource referenceBitmap,
            double x,
            double y,
            double w,
            double h,
            string text,
            string fontFamilyName,
            double fontSizePt,
            bool isBold,
            bool isItalic,
            TextAlignment align,
            string? explicitTextColorHex,
            bool addCoverPatch)
        {
            string sampledInk = PdfRenderHelper.SampleDominantInkHex(referenceBitmap, x, y, w, h);
            string inkColor = !string.IsNullOrWhiteSpace(explicitTextColorHex) && sampledInk == "#111827"
                ? explicitTextColorHex
                : sampledInk;

            if (addCoverPatch)
            {
                double coverX = Math.Max(0, x - 0.004);
                double coverY = Math.Max(0, y - 0.002);
                double coverW = Math.Min(1.0 - coverX, w + 0.022);
                double coverH = Math.Min(1.0 - coverY, h + 0.006);

                string bgHex = PdfRenderHelper.SampleRegionEdgeBackgroundHex(referenceBitmap, coverX, coverY, coverW, coverH);
                byte[]? blendedPatch = PdfRenderHelper.CreateMatchedPatchPng(referenceBitmap, coverX, coverY, coverW, coverH);

                CurrentPageState!.Annotations.Add(new PdfAnnotationItem
                {
                    PageIndex = _currentPageListIndex,
                    Kind = PdfAnnotationKind.Whiteout,
                    X = coverX,
                    Y = coverY,
                    Width = coverW,
                    Height = coverH,
                    ColorHex = bgHex,
                    MatchedPatchPngBytes = blendedPatch
                });
            }

            // Give single-line left-aligned replacements breathing room on the right so longer words don't wrap unexpectedly
            bool singleLine = !text.Contains('\n');
            double textWidth = (singleLine && align == TextAlignment.Left)
                ? Math.Min(1.0 - x, Math.Max(w + 0.04, 0.35))
                : Math.Max(w, 0.12);

            var textItem = new PdfAnnotationItem
            {
                PageIndex = _currentPageListIndex,
                Kind = PdfAnnotationKind.Text,
                X = x,
                Y = y,
                Width = textWidth,
                Height = Math.Max(h, 0.022),
                Text = text,
                FontFamilyName = fontFamilyName,
                FontSizePt = Math.Clamp(fontSizePt, 7.5, 42),
                IsBold = isBold,
                IsItalic = isItalic,
                HorizontalAlign = align,
                TopPaddingPt = 0,
                ColorHex = inkColor,
                HasOpaqueBackground = false
            };

            CurrentPageState!.Annotations.Add(textItem);
            return textItem;
        }

        private void UpdateSuggestionsHeader()
        {
            SuggestionsCountText.Text = $"AI Suggestions ({_aiSuggestions.Count})";
            ApplyAllAiBtn.Visibility = _aiSuggestions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool EnsureGeminiKeyConfigured()
        {
            if (!string.IsNullOrWhiteSpace(_settingsData.GeminiApiKey)) return true;
            _appState.ShowToast("Gemini API Key Required", "Please save your free Gemini API key in Settings to use AI PDF features.", ControlAppearance.Caution);
            _appState.NavigateTo("Settings");
            return false;
        }

        #endregion

        #region Signatures, Undo/Redo, Toolbar & Save

        private void SignatureBtn_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentPageState == null) return;
            var pad = new SignaturePadWindow { Owner = Window.GetWindow(this) };
            if (pad.ShowDialog() != true || pad.ResultingPngBytes == null) return;

            var bmp = DecodePng(pad.ResultingPngBytes);
            double aspect = bmp != null && bmp.PixelHeight > 0 ? (double)bmp.PixelWidth / bmp.PixelHeight : 2.5;
            double wNorm = 0.24;
            double pageAspect = PageStageGrid.ActualHeight > 0 ? PageStageGrid.ActualWidth / PageStageGrid.ActualHeight : 0.7;
            double hNorm = Math.Clamp((wNorm / aspect) * pageAspect, 0.04, 0.35);

            PushUndoSnapshot();
            var sigItem = new PdfAnnotationItem
            {
                PageIndex = _currentPageListIndex,
                Kind = PdfAnnotationKind.Image,
                X = 0.38,
                Y = 0.72,
                Width = wNorm,
                Height = hNorm,
                ImageBytes = pad.ResultingPngBytes
            };
            CurrentPageState.Annotations.Add(sigItem);
            _selectedAnnotation = sigItem;
            SwitchToSelectMode();
            RedrawAnnotations();
        }

        private void PushUndoSnapshot()
        {
            var ps = CurrentPageState;
            if (ps == null) return;
            _undoStacks[_currentPageListIndex].Push(ps.Annotations.Select(a => a.Clone()).ToList());
            _redoStacks[_currentPageListIndex].Clear();
            UpdateUndoRedoButtons();
        }

        private void UndoBtn_Click(object sender, RoutedEventArgs e)
        {
            var ps = CurrentPageState;
            if (ps == null || _undoStacks[_currentPageListIndex].Count == 0) return;
            CancelInlineTextEdit(commit: false);

            _redoStacks[_currentPageListIndex].Push(ps.Annotations.Select(a => a.Clone()).ToList());
            ps.Annotations = _undoStacks[_currentPageListIndex].Pop();
            _selectedAnnotation = null;
            RedrawAnnotations();
            UpdateUndoRedoButtons();
        }

        private void RedoBtn_Click(object sender, RoutedEventArgs e)
        {
            var ps = CurrentPageState;
            if (ps == null || _redoStacks[_currentPageListIndex].Count == 0) return;
            CancelInlineTextEdit(commit: false);

            _undoStacks[_currentPageListIndex].Push(ps.Annotations.Select(a => a.Clone()).ToList());
            ps.Annotations = _redoStacks[_currentPageListIndex].Pop();
            _selectedAnnotation = null;
            RedrawAnnotations();
            UpdateUndoRedoButtons();
        }

        private void UpdateUndoRedoButtons()
        {
            UndoBtn.IsEnabled = CurrentPageState != null && _undoStacks[_currentPageListIndex].Count > 0;
            RedoBtn.IsEnabled = CurrentPageState != null && _redoStacks[_currentPageListIndex].Count > 0;
        }

        private void DeleteSelectedBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedAnnotation == null || CurrentPageState == null) return;
            PushUndoSnapshot();
            CurrentPageState.Annotations.Remove(_selectedAnnotation);
            _selectedAnnotation = null;
            RedrawAnnotations();
        }

        private void ToolMode_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse(tag, out EditorToolMode mode))
            {
                _toolMode = mode;
                AnnotationCanvas.Cursor = mode switch
                {
                    EditorToolMode.Select => Cursors.Arrow,
                    EditorToolMode.Text => Cursors.IBeam,
                    _ => Cursors.Cross
                };
            }
        }

        private void SwitchToSelectMode()
        {
            ToolSelectRadio.IsChecked = true;
            _toolMode = EditorToolMode.Select;
            AnnotationCanvas.Cursor = Cursors.Arrow;
        }

        private void ColorSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string hex }) return;
            _activeColorHex = hex;
            if (_selectedAnnotation != null)
            {
                PushUndoSnapshot();
                _selectedAnnotation.ColorHex = hex;
                RedrawAnnotations();
            }
        }

        private void FontFamilyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingToolbar) return;
            if (FontFamilyCombo?.SelectedItem is ComboBoxItem cbi && cbi.Content?.ToString() is string fam)
            {
                _activeFontFamily = fam;
                if (_selectedAnnotation?.Kind == PdfAnnotationKind.Text)
                {
                    PushUndoSnapshot();
                    _selectedAnnotation.FontFamilyName = fam;
                    RedrawAnnotations();
                }
            }
        }

        private void FontSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingToolbar) return;
            if (FontSizeCombo?.SelectedItem is ComboBoxItem cbi)
                ApplyFontSizeText(cbi.Content?.ToString());
        }

        private void FontSizeCombo_LostFocus(object sender, RoutedEventArgs e)
            => ApplyFontSizeText(FontSizeCombo?.Text);

        private void FontSizeCombo_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyFontSizeText(FontSizeCombo?.Text);
                e.Handled = true;
            }
        }

        private void ApplyFontSizeText(string? raw)
        {
            if (_isSyncingToolbar || string.IsNullOrWhiteSpace(raw)) return;
            if (double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sz) &&
                sz >= 6 && sz <= 72)
            {
                _activeFontSizePt = sz;
                if (_selectedAnnotation?.Kind == PdfAnnotationKind.Text)
                {
                    PushUndoSnapshot();
                    _selectedAnnotation.FontSizePt = sz;
                    RedrawAnnotations();
                }
            }
        }

        private void BoldToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isSyncingToolbar || BoldToggleBtn == null) return;
            _activeBold = BoldToggleBtn.IsChecked == true;
            if (_selectedAnnotation?.Kind == PdfAnnotationKind.Text)
            {
                PushUndoSnapshot();
                _selectedAnnotation.IsBold = _activeBold;
                RedrawAnnotations();
            }
        }

        private void ItalicToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_isSyncingToolbar || ItalicToggleBtn == null) return;
            _activeItalic = ItalicToggleBtn.IsChecked == true;
            if (_selectedAnnotation?.Kind == PdfAnnotationKind.Text)
            {
                PushUndoSnapshot();
                _selectedAnnotation.IsItalic = _activeItalic;
                RedrawAnnotations();
            }
        }

        private void AlignBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse(tag, out TextAlignment align))
            {
                _activeAlign = align;
                if (_selectedAnnotation?.Kind == PdfAnnotationKind.Text)
                {
                    PushUndoSnapshot();
                    _selectedAnnotation.HorizontalAlign = align;
                    RedrawAnnotations();
                }
            }
        }

        private void OpaqueBgCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_isSyncingToolbar || OpaqueBgCheck == null) return;
            _activeOpaqueBg = OpaqueBgCheck.IsChecked == true;
            if (_selectedAnnotation?.Kind == PdfAnnotationKind.Text)
            {
                PushUndoSnapshot();
                _selectedAnnotation.HasOpaqueBackground = _activeOpaqueBg;
                RedrawAnnotations();
            }
        }

        private void StrokeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingToolbar) return;
            if (StrokeCombo?.SelectedItem is ComboBoxItem cbi &&
                double.TryParse(cbi.Content?.ToString(), CultureInfo.InvariantCulture, out double st))
            {
                _activeStrokePt = st;
                if (_selectedAnnotation is { Kind: PdfAnnotationKind.Ink or PdfAnnotationKind.ShapeRect })
                {
                    PushUndoSnapshot();
                    _selectedAnnotation.StrokeWidthPt = st;
                    RedrawAnnotations();
                }
            }
        }

        private void SyncToolbarFromSelected()
        {
            if (_selectedAnnotation == null || _selectedAnnotation.Kind != PdfAnnotationKind.Text) return;
            _isSyncingToolbar = true;
            try
            {
                BoldToggleBtn.IsChecked = _selectedAnnotation.IsBold;
                ItalicToggleBtn.IsChecked = _selectedAnnotation.IsItalic;
                OpaqueBgCheck.IsChecked = _selectedAnnotation.HasOpaqueBackground;
                FontSizeCombo.Text = _selectedAnnotation.FontSizePt.ToString("0.#", CultureInfo.InvariantCulture);
                foreach (ComboBoxItem item in FontFamilyCombo.Items)
                {
                    if (string.Equals(item.Content?.ToString(), _selectedAnnotation.FontFamilyName, StringComparison.OrdinalIgnoreCase))
                    {
                        FontFamilyCombo.SelectedItem = item;
                        break;
                    }
                }
            }
            finally
            {
                _isSyncingToolbar = false;
            }
        }

        private void AiCopilotToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (AiCopilotPanel == null || CopilotCol == null || CopilotSpacerCol == null) return;
            bool visible = AiCopilotToggleBtn.IsChecked == true;
            AiCopilotPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            CopilotCol.Width = visible ? new GridLength(310) : new GridLength(0);
            CopilotSpacerCol.Width = visible ? new GridLength(12) : new GridLength(0);
        }

        private async void PrevPage_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPageListIndex <= 0) return;
            CancelInlineTextEdit(commit: true);
            CancelAiRegionPopover();
            _currentPageListIndex--;
            _selectedAnnotation = null;
            _aiSuggestions.Clear();
            UpdateSuggestionsHeader();
            await RenderCurrentPageAsync();
        }

        private async void NextPage_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPageListIndex >= _pageStates.Count - 1) return;
            CancelInlineTextEdit(commit: true);
            CancelAiRegionPopover();
            _currentPageListIndex++;
            _selectedAnnotation = null;
            _aiSuggestions.Clear();
            UpdateSuggestionsHeader();
            await RenderCurrentPageAsync();
        }

        private async void RotatePage_Click(object sender, RoutedEventArgs e)
        {
            var ps = CurrentPageState;
            if (ps == null) return;
            ps.ExtraRotation = (ps.ExtraRotation + 90) % 360;
            await RenderCurrentPageAsync();
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e)
        {
            _zoom = Math.Min(2.4, _zoom + 0.15);
            UpdateCanvasDimensions();
            RedrawAnnotations();
        }

        private void ZoomOut_Click(object sender, RoutedEventArgs e)
        {
            _zoom = Math.Max(0.45, _zoom - 0.15);
            UpdateCanvasDimensions();
            RedrawAnnotations();
        }

        private async void SavePdfBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_currentPdfPath) || _pageStates.Count == 0) return;
            CommitInlineTextIfOpen();

            string defaultName = Path.GetFileNameWithoutExtension(_currentPdfPath) + "_edited.pdf";
            var dialog = new SaveFileDialog
            {
                Title = "Save Edited PDF",
                Filter = "PDF Files|*.pdf",
                DefaultExt = ".pdf",
                FileName = defaultName,
                InitialDirectory = Path.GetDirectoryName(_currentPdfPath) ?? ""
            };
            if (dialog.ShowDialog() != true) return;

            ShowBusy("Saving edited PDF...");
            var result = await PdfEditExportService.SaveEditedPdfAsync(_currentPdfPath, _pageStates, dialog.FileName);
            HideBusy();

            if (result.Success)
                _appState.ShowToast("Edited PDF Saved", $"Saved to {Path.GetFileName(dialog.FileName)}.", ControlAppearance.Success);
            else
                _appState.ShowToast("Save Failed", result.ErrorMessage, ControlAppearance.Danger);
        }

        private void EditPdfView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (InlineTextOverlay.Visibility == Visibility.Visible || AiGoalTextBox.IsFocused || AiRegionInstructionBox.IsFocused)
                return;

            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Z)
            {
                UndoBtn_Click(sender, e);
                e.Handled = true;
            }
            else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Y)
            {
                RedoBtn_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && _selectedAnnotation != null)
            {
                DeleteSelectedBtn_Click(sender, e);
                e.Handled = true;
            }
        }

        private void ShowBusy(string msg)
        {
            EditorBusyText.Text = msg;
            EditorBusyOverlay.Visibility = Visibility.Visible;
        }

        private void HideBusy() => EditorBusyOverlay.Visibility = Visibility.Collapsed;

        private static SolidColorBrush CreateBrush(string? hex, SolidColorBrush fallback)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(hex)) return fallback;
                var c = (Color)ColorConverter.ConvertFromString(hex.Trim());
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }
            catch
            {
                return fallback;
            }
        }

        private static BitmapImage? DecodePng(byte[] bytes)
        {
            try
            {
                var bi = new BitmapImage();
                using var ms = new MemoryStream(bytes);
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch
            {
                return null;
            }
        }

        #endregion
    }
}
