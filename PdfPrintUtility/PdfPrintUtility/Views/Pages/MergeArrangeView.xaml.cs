using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PdfiumViewer;
using PdfPrintUtility.Models;
using PdfPrintUtility.Services;
using Wpf.Ui.Controls;
using Point = System.Windows.Point;

namespace PdfPrintUtility.Views.Pages
{
    public partial class MergeArrangeView : UserControl
    {
        private const string PageDragFormat = "DocuFlow_PdfPageItem";

        private readonly AppStateService _appState;
        private readonly ObservableCollection<PdfPageItem> _pages = new ObservableCollection<PdfPageItem>();

        private PdfPageItem? _dragCandidate;
        private Point _dragStartPoint;
        private bool _didStartDrag;

        private PdfPageItem? _activeDraggedItem;
        private PdfPageItem? _currentDropTarget;
        private bool _currentInsertBefore;

        public MergeArrangeView(AppStateService appState)
        {
            InitializeComponent();
            _appState = appState;
            PagesListBox.ItemsSource = _pages;
            RefreshPageState();
        }

        private async void AddPdfsBtn_Click(object sender, RoutedEventArgs e)
        {
            string[]? selected = FileDialogHelper.OpenMultipleFiles(
                this, "Select PDF Files to Merge & Arrange", "PDF Files (*.pdf)|*.pdf");
            if (selected == null || selected.Length == 0) return;

            var items = selected
                .Where(f => File.Exists(f) && Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                .Select(f => new PrintFileItem { FilePath = f })
                .ToList();

            await AppendPdfPagesAsync(items);
        }

        private async Task AppendPdfPagesAsync(IReadOnlyList<PrintFileItem> pdfFiles)
        {
            if (pdfFiles.Count == 0)
            {
                RefreshPageState();
                return;
            }

            EmptyMergeState.Visibility = Visibility.Collapsed;
            LoadingOverlay.Visibility = Visibility.Visible;
            SaveBtn.IsEnabled = false;
            int addedPages = 0;

            await Task.Run(() =>
            {
                for (int i = 0; i < pdfFiles.Count; i++)
                {
                    var item = pdfFiles[i];
                    var accent = PdfRenderHelper.GetDocumentBrush(item.FilePath);
                    try
                    {
                        using var doc = PdfDocument.Load(item.FilePath);
                        for (int p = 0; p < doc.PageCount; p++)
                        {
                            int fIdx = i, pIdx = p, count = doc.PageCount;
                            Dispatcher.Invoke(() =>
                            {
                                LoadingText.Text = $"Loading file {fIdx + 1} of {pdfFiles.Count}...";
                                LoadingProgress.Value = ((double)pIdx / count) * 100;
                            });

                            var thumb = PdfRenderHelper.RenderPage(doc, p, item.Rotation, dpi: 54f);
                            var pageItem = new PdfPageItem
                            {
                                SourceFilePath = item.FilePath,
                                SourcePageIndex = p,
                                Rotation = item.Rotation,
                                Thumbnail = thumb,
                                AccentBrush = accent,
                                DisplayName = $"{Path.GetFileName(item.FilePath)} · p{p + 1}"
                            };

                            Dispatcher.Invoke(() =>
                            {
                                pageItem.OrderIndex = _pages.Count + 1;
                                _pages.Add(pageItem);
                                addedPages++;
                            });
                        }
                    }
                    catch { }
                }
            });

            LoadingOverlay.Visibility = Visibility.Collapsed;
            RefreshPageState();

            if (addedPages > 0)
                _appState.ShowToast("Pages Loaded", $"Added {addedPages} page(s) from {pdfFiles.Count} PDF(s).", ControlAppearance.Success);
        }

        private void RefreshPageState()
        {
            for (int i = 0; i < _pages.Count; i++)
                _pages[i].OrderIndex = i + 1;

            EmptyMergeState.Visibility = _pages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SaveBtn.IsEnabled = _pages.Count > 0;

            if (_pages.Count == 0)
            {
                StatusText.Text = "Add or drop PDF files here to arrange & merge.";
            }
            else
            {
                int docCount = _pages.Select(p => p.SourceFilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                StatusText.Text = $"{_pages.Count} page(s) from {docCount} PDF(s) ready · Click page for full screen or drag to reorder.";
            }
        }

        #region Drag & Drop Reorder + Click-to-Preview

        private void PagesListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragCandidate = null;
            _didStartDrag = false;

            if (e.OriginalSource is not DependencyObject dep) return;
            // Let card action buttons (Preview, Rotate, Delete) handle their own clicks without starting a drag
            if (FindVisualAncestor<System.Windows.Controls.Button>(dep) != null) return;

            var container = FindVisualAncestor<ListBoxItem>(dep);
            if (container?.DataContext is PdfPageItem item)
            {
                _dragCandidate = item;
                _dragStartPoint = e.GetPosition(PagesListBox);
            }
        }

        private void PagesListBox_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragCandidate == null || e.LeftButton != MouseButtonState.Pressed || _didStartDrag)
                return;

            Point pos = e.GetPosition(PagesListBox);
            if (Math.Abs(pos.X - _dragStartPoint.X) < 6 && Math.Abs(pos.Y - _dragStartPoint.Y) < 6)
                return;

            _didStartDrag = true;
            var itemToDrag = _dragCandidate;
            _dragCandidate = null;

            StartPageDrag(itemToDrag);
        }

        private void PagesListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragCandidate != null && !_didStartDrag)
            {
                var clickedItem = _dragCandidate;
                _dragCandidate = null;
                OpenLightboxForPage(clickedItem);
            }
            _dragCandidate = null;
            _didStartDrag = false;
        }

        private void StartPageDrag(PdfPageItem sourceItem)
        {
            _activeDraggedItem = sourceItem;
            sourceItem.IsBeingDragged = true;

            DragGhostImage.Source = sourceItem.Thumbnail;
            DragGhostTitle.Text = $"Moving #{sourceItem.OrderIndex}";
            DragGhostSub.Text = $"{sourceItem.SourcePageLabel} · {sourceItem.SourceFileName}";
            DragFeedbackText.Text = $"Dragging #{sourceItem.OrderIndex} ({sourceItem.SourcePageLabel}) — hover between cards to choose drop slot";
            DragFeedbackBanner.Visibility = Visibility.Visible;
            DragGhostPill.Visibility = Visibility.Visible;

            try
            {
                var data = new DataObject(PageDragFormat, sourceItem);
                DragDrop.DoDragDrop(PagesListBox, data, DragDropEffects.Move);
            }
            finally
            {
                ClearDragVisuals();
            }
        }

        private void PagesListBox_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                FileDropHighlight.Visibility = Visibility.Visible;
                e.Handled = true;
                return;
            }

            if (!e.Data.GetDataPresent(PageDragFormat) || e.Data.GetData(PageDragFormat) is not PdfPageItem draggedItem)
            {
                e.Effects = DragDropEffects.None;
                return;
            }

            e.Effects = DragDropEffects.Move;
            e.Handled = true;

            // Update floating mini preview position near cursor
            Point gridPos = e.GetPosition(PageGridRoot);
            DragGhostPill.Margin = new Thickness(
                Math.Clamp(gridPos.X + 16, 4, Math.Max(4, PageGridRoot.ActualWidth - 220)),
                Math.Clamp(gridPos.Y + 14, 4, Math.Max(4, PageGridRoot.ActualHeight - 70)),
                0, 0);

            // Auto-scroll gently near top/bottom edge while dragging
            Point scrollPos = e.GetPosition(PagesScrollViewer);
            if (scrollPos.Y < 40)
                PagesScrollViewer.ScrollToVerticalOffset(Math.Max(0, PagesScrollViewer.VerticalOffset - 18));
            else if (scrollPos.Y > PagesScrollViewer.ViewportHeight - 40)
                PagesScrollViewer.ScrollToVerticalOffset(PagesScrollViewer.VerticalOffset + 18);

            Point listPos = e.GetPosition(PagesListBox);
            var (targetItem, insertBefore) = FindDropTarget(listPos);
            UpdateDropIndicators(draggedItem, targetItem, insertBefore);
        }

        private void PagesListBox_DragLeave(object sender, DragEventArgs e)
        {
            FileDropHighlight.Visibility = Visibility.Collapsed;
        }

        private async void PagesListBox_Drop(object sender, DragEventArgs e)
        {
            FileDropHighlight.Visibility = Visibility.Collapsed;

            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] dropped)
            {
                e.Handled = true;
                var items = dropped
                    .Where(f => File.Exists(f) && Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    .Select(f => new PrintFileItem { FilePath = f })
                    .ToList();
                if (items.Count > 0)
                    await AppendPdfPagesAsync(items);
                return;
            }

            if (!e.Data.GetDataPresent(PageDragFormat) || e.Data.GetData(PageDragFormat) is not PdfPageItem draggedItem)
                return;

            e.Handled = true;
            var targetItem = _currentDropTarget;
            bool insertBefore = _currentInsertBefore;
            ClearDragVisuals();

            if (targetItem == null || ReferenceEquals(draggedItem, targetItem))
                return;

            int oldIndex = _pages.IndexOf(draggedItem);
            int targetIdx = _pages.IndexOf(targetItem);
            if (oldIndex < 0 || targetIdx < 0) return;

            int insertIndex = CalculateFinalInsertIndex(oldIndex, targetIdx, insertBefore);
            if (insertIndex == oldIndex) return;

            _pages.Move(oldIndex, insertIndex);
            PagesListBox.SelectedItem = draggedItem;
            RefreshPageState();
        }

        private (PdfPageItem? Item, bool InsertBefore) FindDropTarget(Point listPos)
        {
            if (PagesListBox.InputHitTest(listPos) is DependencyObject hit &&
                FindVisualAncestor<ListBoxItem>(hit) is ListBoxItem directContainer &&
                directContainer.DataContext is PdfPageItem directItem)
            {
                Point rel = MousePointRelativeTo(directContainer, listPos);
                return (directItem, rel.X < directContainer.ActualWidth / 2.0);
            }

            // Fallback to nearest card center when pointer is in WrapPanel gaps
            ListBoxItem? nearestContainer = null;
            PdfPageItem? nearestItem = null;
            double bestDistSq = double.MaxValue;

            foreach (var page in _pages)
            {
                if (PagesListBox.ItemContainerGenerator.ContainerFromItem(page) is not ListBoxItem container ||
                    container.ActualWidth <= 0) continue;

                Point topLeft = container.TranslatePoint(new Point(0, 0), PagesListBox);
                double cx = topLeft.X + container.ActualWidth / 2.0;
                double cy = topLeft.Y + container.ActualHeight / 2.0;
                double dx = listPos.X - cx;
                double dy = listPos.Y - cy;
                double distSq = dx * dx + dy * dy;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    nearestContainer = container;
                    nearestItem = page;
                }
            }

            if (nearestContainer != null && nearestItem != null)
            {
                Point rel = MousePointRelativeTo(nearestContainer, listPos);
                return (nearestItem, rel.X < nearestContainer.ActualWidth / 2.0);
            }

            return (null, false);
        }

        private Point MousePointRelativeTo(UIElement element, Point listPos)
        {
            Point offset = element.TranslatePoint(new Point(0, 0), PagesListBox);
            return new Point(listPos.X - offset.X, listPos.Y - offset.Y);
        }

        private void UpdateDropIndicators(PdfPageItem draggedItem, PdfPageItem? targetItem, bool insertBefore)
        {
            ClearDropMarkersOnly();

            _currentDropTarget = targetItem;
            _currentInsertBefore = insertBefore;

            if (targetItem == null || ReferenceEquals(draggedItem, targetItem))
            {
                DragFeedbackText.Text = $"Dragging #{draggedItem.OrderIndex} ({draggedItem.SourcePageLabel}) — keep at current slot";
                return;
            }

            targetItem.IsDropBefore = insertBefore;
            targetItem.IsDropAfter = !insertBefore;

            int oldIndex = _pages.IndexOf(draggedItem);
            int targetIdx = _pages.IndexOf(targetItem);
            int finalIndex = CalculateFinalInsertIndex(oldIndex, targetIdx, insertBefore);
            string side = insertBefore ? "BEFORE" : "AFTER";

            DragFeedbackText.Text =
                $"Moving #{draggedItem.OrderIndex} ({draggedItem.SourcePageLabel}) → {side} #{targetItem.OrderIndex} (New Position #{finalIndex + 1})";
        }

        private static int CalculateFinalInsertIndex(int oldIndex, int targetIndex, bool insertBefore)
        {
            int raw = insertBefore ? targetIndex : targetIndex + 1;
            if (oldIndex < raw) raw--;
            return Math.Max(0, raw);
        }

        private void ClearDropMarkersOnly()
        {
            foreach (var p in _pages)
            {
                p.IsDropBefore = false;
                p.IsDropAfter = false;
            }
        }

        private void ClearDragVisuals()
        {
            if (_activeDraggedItem != null)
            {
                _activeDraggedItem.IsBeingDragged = false;
                _activeDraggedItem = null;
            }
            ClearDropMarkersOnly();
            _currentDropTarget = null;
            DragFeedbackBanner.Visibility = Visibility.Collapsed;
            DragGhostPill.Visibility = Visibility.Collapsed;
            FileDropHighlight.Visibility = Visibility.Collapsed;
        }

        private static T? FindVisualAncestor<T>(DependencyObject? current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T match) return match;
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        #endregion

        #region Full-Screen Preview & External File Drops

        private void OpenLightboxForPage(PdfPageItem item)
        {
            int idx = _pages.IndexOf(item);
            if (idx < 0) return;

            var lightbox = new PageLightboxWindow(
                _pages,
                idx,
                RotateSinglePage,
                RemoveSinglePage)
            {
                Owner = Window.GetWindow(this)
            };
            lightbox.ShowDialog();
        }

        private void PreviewPage_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement { Tag: PdfPageItem item })
                OpenLightboxForPage(item);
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
            FileDropHighlight.Visibility = Visibility.Collapsed;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;

            e.Handled = true;
            var items = dropped
                .Where(f => File.Exists(f) && Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                .Select(f => new PrintFileItem { FilePath = f })
                .ToList();

            if (items.Count > 0)
                await AppendPdfPagesAsync(items);
        }

        #endregion

        #region Page Actions & Merge

        private void ClearAllBtn_Click(object sender, RoutedEventArgs e)
        {
            _pages.Clear();
            RefreshPageState();
        }

        private void RotatePage_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement { Tag: PdfPageItem item })
                RotateSinglePage(item);
        }

        private void RotateSinglePage(PdfPageItem item)
        {
            item.Rotation = (item.Rotation + 90) % 360;
            try
            {
                var thumb = PdfRenderHelper.RenderPageFromFile(item.SourceFilePath, item.SourcePageIndex, item.Rotation, dpi: 54f);
                if (thumb != null) item.Thumbnail = thumb;
            }
            catch { }
        }

        private void DeletePage_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement { Tag: PdfPageItem item })
                RemoveSinglePage(item);
        }

        private void RemoveSinglePage(PdfPageItem item)
        {
            _pages.Remove(item);
            RefreshPageState();
        }

        private async void RotateAllBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_pages.Count == 0) return;
            LoadingOverlay.Visibility = Visibility.Visible;
            LoadingText.Text = "Rotating all pages...";
            SaveBtn.IsEnabled = false;

            await Task.Run(() =>
            {
                for (int i = 0; i < _pages.Count; i++)
                {
                    var item = _pages[i];
                    int nextRot = (item.Rotation + 90) % 360;
                    try
                    {
                        var thumb = PdfRenderHelper.RenderPageFromFile(item.SourceFilePath, item.SourcePageIndex, nextRot, dpi: 54f);
                        Dispatcher.Invoke(() =>
                        {
                            item.Rotation = nextRot;
                            if (thumb != null) item.Thumbnail = thumb;
                        });
                    }
                    catch { }
                }
            });

            LoadingOverlay.Visibility = Visibility.Collapsed;
            SaveBtn.IsEnabled = _pages.Count > 0;
        }

        private async void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Save Merged PDF",
                Filter = "PDF Files|*.pdf",
                DefaultExt = ".pdf",
                FileName = "MergedDocument.pdf"
            };
            if (dialog.ShowDialog() != true) return;

            LoadingOverlay.Visibility = Visibility.Visible;
            LoadingText.Text = "Saving merged PDF...";
            SaveBtn.IsEnabled = false;

            var result = await MergeManager.MergePagesAsync(_pages.ToList(), dialog.FileName);

            LoadingOverlay.Visibility = Visibility.Collapsed;
            SaveBtn.IsEnabled = true;

            if (result.Success)
                _appState.ShowToast("Merged PDF Saved", $"Merged {result.PagesMerged} pages into {Path.GetFileName(dialog.FileName)}.", ControlAppearance.Success);
            else
                _appState.ShowToast("Merge Failed", result.ErrorMessage, ControlAppearance.Danger);
        }

        #endregion
    }
}
