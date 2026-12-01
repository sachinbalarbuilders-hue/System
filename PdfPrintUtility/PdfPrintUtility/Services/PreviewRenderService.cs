using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using PdfiumViewer;

namespace PdfPrintUtility.Services
{
    public class PreviewRenderOptions
    {
        public string PaperSizeName { get; set; } = "A4";
        public string Orientation { get; set; } = "Auto";
        public string FitMode { get; set; } = "FitToPage";
        public bool Grayscale { get; set; }
        public string WatermarkText { get; set; } = string.Empty;
        public double AvailableWidth { get; set; } = 500;
    }

    public class PreviewRenderResult
    {
        public BitmapSource? Image { get; set; }
        public string PaperSummary { get; set; } = string.Empty;
    }

    public static class PreviewRenderService
    {
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(nint hObject);

        public static SizeF GetPaperSizePoints(string paperName, string orientation, float nativeW, float nativeH)
        {
            if (paperName == "Auto (Match Document)")
            {
                float longSide = Math.Max(nativeW, nativeH);
                float shortSide = Math.Min(nativeW, nativeH);
                if (longSide > 1060f) paperName = "A3";
                else if (longSide > 920f && shortSide < 650f) paperName = "Legal India";
                else paperName = "A4";
            }

            SizeF baseSize = paperName switch
            {
                "A3" => new SizeF(842f, 1191f),
                "A4" => new SizeF(595f, 842f),
                "Letter" => new SizeF(612f, 792f),
                "Legal" or "Legal India" => new SizeF(609f, 978f), // 215 x 345 mm
                _ => new SizeF(595f, 842f)
            };

            bool portrait = orientation switch
            {
                "Landscape" => false,
                "Portrait" => true,
                _ => nativeH >= nativeW
            };

            return portrait
                ? new SizeF(Math.Min(baseSize.Width, baseSize.Height), Math.Max(baseSize.Width, baseSize.Height))
                : new SizeF(Math.Max(baseSize.Width, baseSize.Height), Math.Min(baseSize.Width, baseSize.Height));
        }

        public static PreviewRenderResult RenderPdfPage(PdfDocument document, int pageIndex, PreviewRenderOptions opts)
        {
            SizeF pageSize = document.PageSizes[pageIndex];
            SizeF paperPts = GetPaperSizePoints(opts.PaperSizeName, opts.Orientation, pageSize.Width, pageSize.Height);

            double avail = Math.Max(120.0, opts.AvailableWidth);
            float dpi = (float)(96.0 * (avail / ((double)(paperPts.Width * 96f) / 72.0)));
            dpi = Math.Clamp(dpi, 12f, 220f);

            int paperW = Math.Max(1, (int)(paperPts.Width * dpi / 72.0));
            int paperH = Math.Max(1, (int)(paperPts.Height * dpi / 72.0));

            using var canvasBmp = new Bitmap(paperW, paperH);
            using (var g = Graphics.FromImage(canvasBmp))
            {
                DrawSheetChrome(g, paperW, paperH, dpi);

                float scale = ComputeFitScale(opts.FitMode, paperPts, pageSize.Width, pageSize.Height);
                int drawW = Math.Max(1, (int)(pageSize.Width * scale * dpi / 72f));
                int drawH = Math.Max(1, (int)(pageSize.Height * scale * dpi / 72f));
                int x = (int)(((paperPts.Width - pageSize.Width * scale) / 2f) * dpi / 72f);
                int y = (int)(((paperPts.Height - pageSize.Height * scale) / 2f) * dpi / 72f);

                using var rendered = (Bitmap)document.Render(pageIndex, drawW, drawH, dpi, dpi, forPrinting: false);
                Bitmap sourceBmp = opts.Grayscale ? ToGrayscale(rendered) : rendered;
                try
                {
                    g.DrawImage(sourceBmp, x, y, drawW, drawH);
                }
                finally
                {
                    if (sourceBmp != rendered) sourceBmp.Dispose();
                }

                DrawWatermark(g, paperW, paperH, dpi, opts.WatermarkText);
            }

            return new PreviewRenderResult
            {
                Image = ToFrozenBitmapSource(canvasBmp),
                PaperSummary = FormatPaperSummary(opts.PaperSizeName, paperPts)
            };
        }

        public static PreviewRenderResult RenderImageFile(string filePath, PreviewRenderOptions opts)
        {
            using var raw = new Bitmap(filePath);
            float nativeW = raw.Width * 72f / raw.HorizontalResolution;
            float nativeH = raw.Height * 72f / raw.VerticalResolution;
            SizeF paperPts = GetPaperSizePoints(opts.PaperSizeName, opts.Orientation, nativeW, nativeH);

            double avail = Math.Max(120.0, opts.AvailableWidth);
            float dpi = (float)(96.0 * (avail / ((double)(paperPts.Width * 96f) / 72.0)));
            dpi = Math.Clamp(dpi, 12f, 220f);

            int paperW = Math.Max(1, (int)(paperPts.Width * dpi / 72.0));
            int paperH = Math.Max(1, (int)(paperPts.Height * dpi / 72.0));

            using var canvasBmp = new Bitmap(paperW, paperH);
            using (var g = Graphics.FromImage(canvasBmp))
            {
                DrawSheetChrome(g, paperW, paperH, dpi);

                float scale = ComputeFitScale(opts.FitMode, paperPts, nativeW, nativeH);
                int drawW = Math.Max(1, (int)(nativeW * scale * dpi / 72f));
                int drawH = Math.Max(1, (int)(nativeH * scale * dpi / 72f));
                int x = (int)(((paperPts.Width - nativeW * scale) / 2f) * dpi / 72f);
                int y = (int)(((paperPts.Height - nativeH * scale) / 2f) * dpi / 72f);

                Bitmap sourceBmp = opts.Grayscale ? ToGrayscale(raw) : raw;
                try
                {
                    g.DrawImage(sourceBmp, x, y, drawW, drawH);
                }
                finally
                {
                    if (sourceBmp != raw) sourceBmp.Dispose();
                }

                DrawWatermark(g, paperW, paperH, dpi, opts.WatermarkText);
            }

            return new PreviewRenderResult
            {
                Image = ToFrozenBitmapSource(canvasBmp),
                PaperSummary = FormatPaperSummary(opts.PaperSizeName, paperPts)
            };
        }

        private static float ComputeFitScale(string fitMode, SizeF paperPts, float docW, float docH)
        {
            if (fitMode == "FitToPage")
                return Math.Min(paperPts.Width / docW, paperPts.Height / docH);
            if (fitMode == "ShrinkToFit")
                return Math.Min(1f, Math.Min(paperPts.Width / docW, paperPts.Height / docH));
            return 1f;
        }

        private static void DrawSheetChrome(Graphics g, int paperW, int paperH, float dpi)
        {
            g.Clear(Color.White);
            float margin = 12f * dpi / 72f;
            using var pen = new Pen(Color.FromArgb(203, 213, 225), 1f) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(pen, margin, margin, paperW - 2f * margin, paperH - 2f * margin);
        }

        private static void DrawWatermark(Graphics g, int paperW, int paperH, float dpi, string watermark)
        {
            if (string.IsNullOrWhiteSpace(watermark)) return;
            GraphicsState state = g.Save();
            g.TranslateTransform(paperW / 2f, paperH / 2f);
            g.RotateTransform(-45f);
            using var font = new Font("Arial", dpi, System.Drawing.FontStyle.Bold);
            using var brush = new SolidBrush(Color.FromArgb(80, 239, 68, 68));
            SizeF size = g.MeasureString(watermark, font);
            g.DrawString(watermark, font, brush, -size.Width / 2f, -size.Height / 2f);
            g.Restore(state);
        }

        private static Bitmap ToGrayscale(Bitmap source)
        {
            var bmp = new Bitmap(source.Width, source.Height);
            var matrix = new ColorMatrix(new float[][]
            {
                new[] { 0.299f, 0.299f, 0.299f, 0f, 0f },
                new[] { 0.587f, 0.587f, 0.587f, 0f, 0f },
                new[] { 0.114f, 0.114f, 0.114f, 0f, 0f },
                new[] { 0f, 0f, 0f, 1f, 0f },
                new[] { 0f, 0f, 0f, 0f, 1f }
            });
            using var attrs = new ImageAttributes();
            attrs.SetColorMatrix(matrix);
            using var g = Graphics.FromImage(bmp);
            g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attrs);
            return bmp;
        }

        private static BitmapSource ToFrozenBitmapSource(Bitmap bmp)
        {
            nint hBitmap = bmp.GetHbitmap();
            try
            {
                var bs = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bs.Freeze();
                return bs;
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }

        private static string FormatPaperSummary(string paperSizeName, SizeF paperPts)
        {
            string orient = paperPts.Width > paperPts.Height ? "Landscape" : "Portrait";
            string label = paperSizeName == "Auto (Match Document)"
                ? (Math.Max(paperPts.Width, paperPts.Height) > 1000f ? "Auto (A3)" : "Auto (A4)")
                : paperSizeName;
            return $"{label} · {paperPts.Width / 72.0:F1}\" × {paperPts.Height / 72.0:F1}\" · {orient}";
        }
    }
}
