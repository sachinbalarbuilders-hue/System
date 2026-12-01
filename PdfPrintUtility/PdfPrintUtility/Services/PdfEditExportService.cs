using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfPrintUtility.Models;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;

namespace PdfPrintUtility.Services
{
    /// <summary>
    /// Exports edited PDF pages cleanly using PDFsharp for vector graphics,
    /// high-res images/signatures, and WPF DirectWrite-shaped transparent bitmaps for Unicode/Gujarati text.
    /// </summary>
    public static class PdfEditExportService
    {
        static PdfEditExportService()
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        }

        public static async Task<(bool Success, string ErrorMessage)> SaveEditedPdfAsync(
            string sourcePdfPath,
            IReadOnlyList<EditablePdfPageState> pageStates,
            string outputPath)
        {
            if (string.IsNullOrWhiteSpace(sourcePdfPath) || !File.Exists(sourcePdfPath))
                return (false, "Source PDF file could not be found.");

            if (pageStates == null || pageStates.Count == 0)
                return (false, "No pages to save.");

            try
            {
                // First peek page visual sizes so Text overlays render via WPF DirectWrite on STA thread at 300 DPI
                var pageSizesPt = new List<(double VisW, double VisH)>(pageStates.Count);
                using (var peekDoc = PdfReader.Open(sourcePdfPath, PdfDocumentOpenMode.Import))
                {
                    foreach (var ps in pageStates)
                    {
                        if (ps.OriginalPageIndex < 0 || ps.OriginalPageIndex >= peekDoc.PageCount)
                        {
                            pageSizesPt.Add((595, 842));
                            continue;
                        }
                        var pg = peekDoc.Pages[ps.OriginalPageIndex];
                        int totalRot = ((pg.Rotate + ps.ExtraRotation) % 360 + 360) % 360;
                        bool swapped = totalRot == 90 || totalRot == 270;
                        pageSizesPt.Add(swapped ? (pg.Height.Point, pg.Width.Point) : (pg.Width.Point, pg.Height.Point));
                    }
                }

                // Pre-render shaped Unicode (English + Gujarati) text boxes cleanly on UI thread
                var preRenderedTextPngs = new Dictionary<Guid, byte[]>();
                for (int i = 0; i < pageStates.Count; i++)
                {
                    var (visW, visH) = pageSizesPt[i];
                    foreach (var ann in pageStates[i].Annotations)
                    {
                        if (ann.Kind == PdfAnnotationKind.Text && !string.IsNullOrWhiteSpace(ann.Text))
                        {
                            double boxW = Math.Max(12, ann.Width * visW);
                            double boxH = Math.Max(12, ann.Height * visH);
                            preRenderedTextPngs[ann.Id] = RenderTextBoxToPng(ann, boxW, boxH, dpi: 300.0);
                        }
                    }
                }

                // Write vector + raster overlays asynchronously using PDFsharp
                await Task.Run(() =>
                {
                    using var inDoc = PdfReader.Open(sourcePdfPath, PdfDocumentOpenMode.Import);
                    using var outDoc = new PdfDocument();

                    for (int i = 0; i < pageStates.Count; i++)
                    {
                        var ps = pageStates[i];
                        if (ps.OriginalPageIndex < 0 || ps.OriginalPageIndex >= inDoc.PageCount)
                            continue;

                        PdfPage imported = inDoc.Pages[ps.OriginalPageIndex];
                        if (ps.ExtraRotation != 0)
                            imported.Rotate = ((imported.Rotate + ps.ExtraRotation) % 360 + 360) % 360;

                        PdfPage outPage = outDoc.AddPage(imported);
                        if (ps.Annotations.Count == 0) continue;

                        using var gfx = XGraphics.FromPdfPage(outPage, XGraphicsPdfPageOptions.Append);
                        double rawW = outPage.Width.Point;
                        double rawH = outPage.Height.Point;
                        int rot = ((outPage.Rotate % 360) + 360) % 360;

                        double visW = rawW;
                        double visH = rawH;

                        if (rot == 90)
                        {
                            gfx.TranslateTransform(0, rawH);
                            gfx.RotateTransform(-90);
                            visW = rawH;
                            visH = rawW;
                        }
                        else if (rot == 180)
                        {
                            gfx.TranslateTransform(rawW, rawH);
                            gfx.RotateTransform(180);
                        }
                        else if (rot == 270)
                        {
                            gfx.TranslateTransform(rawW, 0);
                            gfx.RotateTransform(90);
                            visW = rawH;
                            visH = rawW;
                        }

                        foreach (var ann in ps.Annotations)
                        {
                            DrawAnnotation(gfx, ann, visW, visH, preRenderedTextPngs);
                        }
                    }

                    string tempOut = outputPath + ".tmp";
                    outDoc.Save(tempOut);
                    File.Move(tempOut, outputPath, overwrite: true);
                });

                return (true, string.Empty);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        private static void DrawAnnotation(
            XGraphics gfx,
            PdfAnnotationItem ann,
            double visW,
            double visH,
            Dictionary<Guid, byte[]> textPngCache)
        {
            double x = ann.X * visW;
            double y = ann.Y * visH;
            double w = Math.Max(4, ann.Width * visW);
            double h = Math.Max(4, ann.Height * visH);

            switch (ann.Kind)
            {
                case PdfAnnotationKind.Whiteout:
                {
                    if (ann.MatchedPatchPngBytes != null && ann.MatchedPatchPngBytes.Length > 0)
                    {
                        using var ms = new MemoryStream(ann.MatchedPatchPngBytes);
                        using var xImg = XImage.FromStream(ms);
                        gfx.DrawImage(xImg, x, y, w, h);
                    }
                    else
                    {
                        var color = ParseXColor(ann.ColorHex, XColors.White);
                        gfx.DrawRectangle(new XSolidBrush(color), x, y, w, h);
                    }
                    break;
                }
                case PdfAnnotationKind.Highlight:
                {
                    var baseColor = ParseXColor(ann.ColorHex, XColor.FromArgb(255, 254, 240, 138));
                    var translucent = XColor.FromArgb(105, baseColor.R, baseColor.G, baseColor.B);
                    gfx.DrawRectangle(new XSolidBrush(translucent), x, y, w, h);
                    break;
                }
                case PdfAnnotationKind.ShapeRect:
                {
                    var color = ParseXColor(ann.ColorHex, XColors.RoyalBlue);
                    var pen = new XPen(color, ann.StrokeWidthPt) { LineJoin = XLineJoin.Round };
                    gfx.DrawRectangle(pen, x, y, w, h);
                    break;
                }
                case PdfAnnotationKind.Ink:
                {
                    if (ann.Points.Count < 2) break;
                    var color = ParseXColor(ann.ColorHex, XColors.Black);
                    var pen = new XPen(color, ann.StrokeWidthPt)
                    {
                        LineCap = XLineCap.Round,
                        LineJoin = XLineJoin.Round
                    };
                    var xPts = new XPoint[ann.Points.Count];
                    for (int k = 0; k < ann.Points.Count; k++)
                        xPts[k] = new XPoint(ann.Points[k].X * visW, ann.Points[k].Y * visH);
                    gfx.DrawLines(pen, xPts);
                    break;
                }
                case PdfAnnotationKind.Image:
                {
                    if (ann.ImageBytes == null || ann.ImageBytes.Length == 0) break;
                    using var ms = new MemoryStream(ann.ImageBytes);
                    using var xImg = XImage.FromStream(ms);
                    gfx.DrawImage(xImg, x, y, w, h);
                    break;
                }
                case PdfAnnotationKind.Text:
                {
                    if (ann.HasOpaqueBackground)
                    {
                        if (ann.MatchedPatchPngBytes != null && ann.MatchedPatchPngBytes.Length > 0)
                        {
                            using var patchMs = new MemoryStream(ann.MatchedPatchPngBytes);
                            using var patchImg = XImage.FromStream(patchMs);
                            gfx.DrawImage(patchImg, x, y, w, h);
                        }
                        else
                        {
                            var bgColor = ParseXColor(ann.BackgroundHex, XColors.White);
                            gfx.DrawRectangle(new XSolidBrush(bgColor), x, y, w, h);
                        }
                    }
                    if (textPngCache.TryGetValue(ann.Id, out var pngBytes) && pngBytes.Length > 0)
                    {
                        using var ms = new MemoryStream(pngBytes);
                        using var xImg = XImage.FromStream(ms);
                        gfx.DrawImage(xImg, x, y, w, h);
                    }
                    break;
                }
            }
        }

        private static byte[] RenderTextBoxToPng(PdfAnnotationItem ann, double boxWidthPt, double boxHeightPt, double dpi)
        {
            double pxW = Math.Max(4, Math.Ceiling(boxWidthPt * dpi / 72.0));
            double pxH = Math.Max(4, Math.Ceiling(boxHeightPt * dpi / 72.0));
            double dipFontSize = ann.FontSizePt * (96.0 / 72.0);
            double dipMaxWidth = Math.Max(10, boxWidthPt * (96.0 / 72.0));

            var mediaColor = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                string.IsNullOrWhiteSpace(ann.ColorHex) ? "#0F172A" : ann.ColorHex);
            var brush = new SolidColorBrush(mediaColor);
            brush.Freeze();

            var typeface = new Typeface(
                new FontFamily(string.IsNullOrWhiteSpace(ann.FontFamilyName) ? "Times New Roman" : ann.FontFamilyName),
                ann.IsItalic ? FontStyles.Italic : FontStyles.Normal,
                ann.IsBold ? FontWeights.Bold : FontWeights.Normal,
                FontStretches.Normal);

            var ft = new FormattedText(
                ann.Text ?? string.Empty,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                dipFontSize,
                brush,
                1.0)
            {
                MaxTextWidth = dipMaxWidth,
                TextAlignment = ann.HorizontalAlign,
                Trimming = TextTrimming.None
            };

            double topDip = ann.TopPaddingPt * (96.0 / 72.0);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(dpi / 96.0, dpi / 96.0));
                dc.DrawText(ft, new Point(0, topDip));
            }

            var rtb = new RenderTargetBitmap((int)pxW, (int)pxH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }

        private static XColor ParseXColor(string? hex, XColor fallback)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(hex)) return fallback;
                var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex.Trim());
                return XColor.FromArgb(c.A, c.R, c.G, c.B);
            }
            catch
            {
                return fallback;
            }
        }
    }
}
