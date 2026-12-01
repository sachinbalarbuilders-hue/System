using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using GdiColor = System.Drawing.Color;
using GdiPen = System.Drawing.Pen;

namespace PdfPrintUtility.Services
{
    public enum PassportTilePreset
    {
        Passport35x45,
        Square2x2In,
        Stamp25x30,
        ActualScannedSize
    }

    public static class ScannerImageHelper
    {
        public static string Rotate90Clockwise(BitmapSource source)
        {
            var rotated = new TransformedBitmap(source, new RotateTransform(90));
            return SaveJpegTemp(rotated, "Rotated", 96);
        }

        public static string CropRegion(BitmapSource source, int px, int py, int pw, int ph)
        {
            var cropped = new CroppedBitmap(source, new Int32Rect(px, py, pw, ph));
            return SaveJpegTemp(cropped, "Cropped", 96);
        }

        public static string CropAndRotateFromNormalizedBox(
            string imagePath,
            int ymin,
            int xmin,
            int ymax,
            int xmax,
            int clockwiseRotationDeg)
        {
            using var src = new Bitmap(imagePath);
            int x = Math.Clamp((int)Math.Round(xmin / 1000.0 * src.Width), 0, src.Width - 2);
            int y = Math.Clamp((int)Math.Round(ymin / 1000.0 * src.Height), 0, src.Height - 2);
            int right = Math.Clamp((int)Math.Round(xmax / 1000.0 * src.Width), x + 2, src.Width);
            int bottom = Math.Clamp((int)Math.Round(ymax / 1000.0 * src.Height), y + 2, src.Height);
            int w = right - x;
            int h = bottom - y;

            using var cropped = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            cropped.SetResolution(src.HorizontalResolution, src.VerticalResolution);
            using (var g = Graphics.FromImage(cropped))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, new Rectangle(0, 0, w, h), new Rectangle(x, y, w, h), GraphicsUnit.Pixel);
            }

            if (clockwiseRotationDeg == 90) cropped.RotateFlip(RotateFlipType.Rotate90FlipNone);
            else if (clockwiseRotationDeg == 180) cropped.RotateFlip(RotateFlipType.Rotate180FlipNone);
            else if (clockwiseRotationDeg == 270) cropped.RotateFlip(RotateFlipType.Rotate270FlipNone);

            string outPath = Path.Combine(Path.GetTempPath(), $"SmartCropped_{Guid.NewGuid():N}.jpg");
            SaveHighQualityJpeg(cropped, outPath, 96);
            return outPath;
        }

        /// <summary>
        /// Cleans scanned paper documents by whitening grey/yellowed backgrounds and sharpening text/ink contrast.
        /// </summary>
        public static string CleanDocumentPage(string imagePath)
            => ProcessScanPixels(imagePath, "DocClean", isDocumentClean: true);

        /// <summary>
        /// Enhances dull/flat scanner photos with gentle percentile auto-levels and subtle contrast lift.
        /// </summary>
        public static string EnhanceScannedPhoto(string imagePath)
            => ProcessScanPixels(imagePath, "Enhanced", isDocumentClean: false);

        private static string ProcessScanPixels(string imagePath, string prefix, bool isDocumentClean)
        {
            using var raw = new Bitmap(imagePath);
            using var bmp = new Bitmap(raw.Width, raw.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            bmp.SetResolution(raw.HorizontalResolution, raw.VerticalResolution);
            using (var g = Graphics.FromImage(bmp))
            {
                g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
            }

            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                int byteCount = Math.Abs(data.Stride) * bmp.Height;
                byte[] pixels = new byte[byteCount];
                Marshal.Copy(data.Scan0, pixels, 0, byteCount);

                int[] hist = new int[256];
                int totalPixels = bmp.Width * bmp.Height;
                for (int i = 0; i < byteCount; i += 4)
                {
                    int lum = (pixels[i] * 114 + pixels[i + 1] * 587 + pixels[i + 2] * 299) / 1000;
                    hist[Math.Clamp(lum, 0, 255)]++;
                }

                if (isDocumentClean)
                {
                    // Find typical paper white background (~75th percentile) and dark ink floor (~2nd percentile)
                    int lowTarget = totalPixels / 50;
                    int paperTarget = (int)(totalPixels * 0.72);
                    int cum = 0, darkPt = 25, paperPt = 225;
                    bool foundDark = false;
                    for (int v = 0; v < 256; v++)
                    {
                        cum += hist[v];
                        if (!foundDark && cum >= lowTarget) { darkPt = v; foundDark = true; }
                        if (cum >= paperTarget) { paperPt = v; break; }
                    }

                    int blackCut = Math.Clamp(darkPt, 12, 75);
                    int whiteCut = Math.Clamp(paperPt - 14, Math.Max(blackCut + 45, 135), 240);
                    double range = Math.Max(1, whiteCut - blackCut);

                    for (int i = 0; i < byteCount; i += 4)
                    {
                        double lum = (pixels[i] * 0.114 + pixels[i + 1] * 0.587 + pixels[i + 2] * 0.299);
                        if (lum >= whiteCut)
                        {
                            // Whiten paper background cleanly while preserving edge smoothness
                            double fade = Math.Clamp((lum - whiteCut) / 10.0, 0.75, 1.0);
                            for (int c = 0; c < 3; c++)
                            {
                                double val = pixels[i + c] + (255.0 - pixels[i + c]) * fade;
                                pixels[i + c] = (byte)Math.Clamp((int)Math.Round(val), 0, 255);
                            }
                            continue;
                        }

                        for (int c = 0; c < 3; c++)
                        {
                            double norm = Math.Clamp((pixels[i + c] - blackCut) / range, 0.0, 1.0);
                            // Gentle ink darkening curve (gamma 1.15) keeps Gujarati/English strokes crisp
                            double crisp = Math.Pow(norm, 1.15) * 255.0;
                            pixels[i + c] = (byte)Math.Clamp((int)Math.Round(crisp), 0, 255);
                        }
                    }
                }
                else
                {
                    int lowCut = totalPixels / 200; // 0.5% black point
                    int highCut = totalPixels - (totalPixels / 100); // 99% white point
                    int cum = 0, minL = 0, maxL = 255;
                    for (int v = 0; v < 256; v++)
                    {
                        cum += hist[v];
                        if (cum >= lowCut) { minL = v; break; }
                    }
                    cum = 0;
                    for (int v = 0; v < 256; v++)
                    {
                        cum += hist[v];
                        if (cum >= highCut) { maxL = v; break; }
                    }

                    minL = Math.Min(minL, 60);
                    maxL = Math.Max(maxL, 195);
                    double scale = 255.0 / Math.Max(1, maxL - minL);

                    for (int i = 0; i < byteCount; i += 4)
                    {
                        for (int c = 0; c < 3; c++)
                        {
                            double stretched = (pixels[i + c] - minL) * scale;
                            double norm = Math.Clamp(stretched / 255.0, 0.0, 1.0);
                            double lifted = Math.Pow(norm, 0.94) * 255.0;
                            pixels[i + c] = (byte)Math.Clamp((int)Math.Round(lifted), 0, 255);
                        }
                    }
                }

                Marshal.Copy(pixels, 0, data.Scan0, byteCount);
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            string outPath = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}.jpg");
            SaveHighQualityJpeg(bmp, outPath, 96);
            return outPath;
        }

        public static void ExportScannedPdf(IReadOnlyList<string> imagePaths, string outputPath, ScanPageSize pageSize = ScanPageSize.Auto)
        {
            using var doc = new PdfDocument();
            foreach (string path in imagePaths)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
                using var img = XImage.FromFile(path);
                PdfPage page = doc.AddPage();

                bool isLandscape = img.PointWidth > img.PointHeight;
                if (pageSize == ScanPageSize.A4 || pageSize == ScanPageSize.LegalIndia || pageSize == ScanPageSize.Letter)
                {
                    (double baseW, double baseH) = pageSize switch
                    {
                        ScanPageSize.LegalIndia => (609.45, 977.95), // 215 x 345 mm
                        ScanPageSize.Letter => (612.0, 792.0),       // 8.5 x 11 in
                        _ => (595.28, 841.89)                        // 210 x 297 mm
                    };
                    page.Width = XUnit.FromPoint(isLandscape ? baseH : baseW);
                    page.Height = XUnit.FromPoint(isLandscape ? baseW : baseH);

                    double pw = page.Width.Point;
                    double ph = page.Height.Point;
                    double scale = Math.Min(pw / img.PointWidth, ph / img.PointHeight);
                    double dw = img.PointWidth * scale;
                    double dh = img.PointHeight * scale;
                    using var gfx = XGraphics.FromPdfPage(page);
                    gfx.DrawImage(img, (pw - dw) / 2.0, (ph - dh) / 2.0, dw, dh);
                }
                else
                {
                    double w = img.PointWidth;
                    double h = img.PointHeight;
                    // Guard against 72-DPI phone camera photos creating 40-inch wide PDF pages
                    if (Math.Max(w, h) > 1050)
                    {
                        double capScale = 841.89 / Math.Max(w, h);
                        w *= capScale;
                        h *= capScale;
                    }
                    page.Width = XUnit.FromPoint(w);
                    page.Height = XUnit.FromPoint(h);
                    using var gfx = XGraphics.FromPdfPage(page);
                    gfx.DrawImage(img, 0, 0, w, h);
                }
            }
            doc.Save(outputPath);
        }

        public static string? AutoCropBorders(string imagePath)
        {
            var srcImg = new BitmapImage();
            srcImg.BeginInit();
            srcImg.CacheOption = BitmapCacheOption.OnLoad;
            srcImg.UriSource = new Uri(imagePath);
            srcImg.EndInit();

            var fcb = new FormatConvertedBitmap(srcImg, PixelFormats.Bgra32, null, 0);
            int width = fcb.PixelWidth;
            int height = fcb.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[height * stride];
            fcb.CopyPixels(pixels, stride, 0);

            int strip = Math.Max(5, Math.Min(15, Math.Min(width, height) / 30));
            var rList = new List<byte>(strip * (width + height) * 4);
            var gList = new List<byte>(rList.Capacity);
            var bList = new List<byte>(rList.Capacity);

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if (x >= strip && x < width - strip && y >= strip && y < height - strip) continue;
                    int i = y * stride + x * 4;
                    bList.Add(pixels[i]);
                    gList.Add(pixels[i + 1]);
                    rList.Add(pixels[i + 2]);
                }
            }

            rList.Sort();
            gList.Sort();
            bList.Sort();
            double medBgR = rList[rList.Count / 2];
            double medBgG = gList[gList.Count / 2];
            double medBgB = bList[bList.Count / 2];

            const double pixThreshold = 55.0;
            const double rowVoteRatio = 0.015;

            int top = 0, bottom = height - 1, left = 0, right = width - 1;

            for (int y = 0; y < height; y++)
            {
                if (CountContentInRow(pixels, stride, width, y, medBgR, medBgG, medBgB, pixThreshold) >= width * rowVoteRatio)
                { top = y; break; }
            }
            for (int y = height - 1; y >= 0; y--)
            {
                if (CountContentInRow(pixels, stride, width, y, medBgR, medBgG, medBgB, pixThreshold) >= width * rowVoteRatio)
                { bottom = y; break; }
            }
            for (int x = 0; x < width; x++)
            {
                if (CountContentInCol(pixels, stride, height, x, medBgR, medBgG, medBgB, pixThreshold) >= height * rowVoteRatio)
                { left = x; break; }
            }
            for (int x = width - 1; x >= 0; x--)
            {
                if (CountContentInCol(pixels, stride, height, x, medBgR, medBgG, medBgB, pixThreshold) >= height * rowVoteRatio)
                { right = x; break; }
            }

            const int padding = 18;
            top = Math.Max(0, top - padding);
            bottom = Math.Min(height - 1, bottom + padding);
            left = Math.Max(0, left - padding);
            right = Math.Min(width - 1, right + padding);

            int pw = right - left + 1;
            int ph = bottom - top + 1;
            if (pw <= 10 || ph <= 10 || (pw >= width * 0.95 && ph >= height * 0.95))
                return null;

            var cropped = new CroppedBitmap(srcImg, new Int32Rect(left, top, pw, ph));
            return SaveJpegTemp(cropped, "AutoCropped", 96);
        }

        public static (string FilePath, int PlacedCount) CreateA4TileSheet(
            string imagePath,
            int copies,
            PassportTilePreset preset = PassportTilePreset.Passport35x45,
            bool drawCutBorders = true)
        {
            const int a4W = 2480; // 210mm at 300 DPI
            const int a4H = 3508; // 297mm at 300 DPI
            const int margin = 75; // ~6.3mm safe printer margin
            const int gap = 36;    // ~3mm cutting gap between photos

            using var src = new Bitmap(imagePath);

            // Compute exact target tile dimensions in 300-DPI pixels
            (int tileW, int tileH) = GetTargetTilePixelsAt300Dpi(src, preset);

            int usableW = a4W - 2 * margin;
            int usableH = a4H - 2 * margin;

            if (tileW > usableW || tileH > usableH)
            {
                double shrink = Math.Min((double)usableW / tileW, (double)usableH / tileH);
                tileW = Math.Max(50, (int)Math.Round(tileW * shrink));
                tileH = Math.Max(50, (int)Math.Round(tileH * shrink));
            }

            int cols = Math.Max(1, (usableW + gap) / (tileW + gap));
            int maxRows = Math.Max(1, (usableH + gap) / (tileH + gap));
            int maxPerPage = cols * maxRows;
            int toPlace = Math.Min(copies, maxPerPage);
            int rows = (int)Math.Ceiling((double)toPlace / cols);

            // Aspect-fill (center-crop) source into exact tileW x tileH without stretching faces
            Rectangle srcCropRect = ComputeCenterAspectCrop(src.Width, src.Height, (double)tileW / tileH);

            using var canvas = new Bitmap(a4W, a4H, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            canvas.SetResolution(300f, 300f);

            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(GdiColor.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                int totalGridH = rows * tileH + (rows - 1) * gap;
                int startY = margin + Math.Max(0, (usableH - totalGridH) / 2);

                using var cutPen = new GdiPen(GdiColor.FromArgb(203, 213, 225), 2f);
                int placed = 0;

                for (int row = 0; row < rows && placed < toPlace; row++)
                {
                    int rowCopies = Math.Min(toPlace - placed, cols);
                    int totalRowW = rowCopies * tileW + (rowCopies - 1) * gap;
                    int rowStartX = margin + Math.Max(0, (usableW - totalRowW) / 2);

                    for (int col = 0; col < rowCopies; col++)
                    {
                        int destX = rowStartX + col * (tileW + gap);
                        int destY = startY + row * (tileH + gap);
                        var destRect = new Rectangle(destX, destY, tileW, tileH);

                        g.DrawImage(src, destRect, srcCropRect, GraphicsUnit.Pixel);

                        if (drawCutBorders)
                        {
                            g.DrawRectangle(cutPen, destX, destY, tileW - 1, tileH - 1);
                        }

                        placed++;
                    }
                }
            }

            string outPath = Path.Combine(Path.GetTempPath(), $"TileSheet_{Guid.NewGuid():N}.jpg");
            SaveHighQualityJpeg(canvas, outPath, 96);
            return (outPath, toPlace);
        }

        private static (int Width, int Height) GetTargetTilePixelsAt300Dpi(Bitmap src, PassportTilePreset preset)
        {
            switch (preset)
            {
                case PassportTilePreset.Passport35x45:
                    return (413, 531); // 35mm x 45mm @ 300 DPI
                case PassportTilePreset.Square2x2In:
                    return (600, 600); // 2in x 2in @ 300 DPI
                case PassportTilePreset.Stamp25x30:
                    return (295, 354); // 25mm x 30mm @ 300 DPI
                default:
                    float dpiX = src.HorizontalResolution > 10f ? src.HorizontalResolution : 300f;
                    float dpiY = src.VerticalResolution > 10f ? src.VerticalResolution : 300f;
                    int w = Math.Max(50, (int)Math.Round(src.Width * (300.0 / dpiX)));
                    int h = Math.Max(50, (int)Math.Round(src.Height * (300.0 / dpiY)));
                    return (w, h);
            }
        }

        private static Rectangle ComputeCenterAspectCrop(int srcW, int srcH, double targetAspect)
        {
            double srcAspect = (double)srcW / srcH;
            if (Math.Abs(srcAspect - targetAspect) < 0.01)
                return new Rectangle(0, 0, srcW, srcH);

            if (srcAspect > targetAspect)
            {
                int newW = Math.Max(1, (int)Math.Round(srcH * targetAspect));
                int x = (srcW - newW) / 2;
                return new Rectangle(x, 0, newW, srcH);
            }
            else
            {
                int newH = Math.Max(1, (int)Math.Round(srcW / targetAspect));
                // Keep slightly closer to top (35% top / 65% bottom bias) so heads are not cropped
                int y = (int)Math.Round((srcH - newH) * 0.35);
                return new Rectangle(0, Math.Max(0, y), srcW, newH);
            }
        }

        private static int CountContentInRow(byte[] pixels, int stride, int width, int y, double r, double g, double b, double thresh)
        {
            int cnt = 0;
            for (int x = 0; x < width; x++)
            {
                int i = y * stride + x * 4;
                if (Math.Abs(pixels[i + 2] - r) + Math.Abs(pixels[i + 1] - g) + Math.Abs(pixels[i] - b) > thresh)
                    cnt++;
            }
            return cnt;
        }

        private static int CountContentInCol(byte[] pixels, int stride, int height, int x, double r, double g, double b, double thresh)
        {
            int cnt = 0;
            for (int y = 0; y < height; y++)
            {
                int i = y * stride + x * 4;
                if (Math.Abs(pixels[i + 2] - r) + Math.Abs(pixels[i + 1] - g) + Math.Abs(pixels[i] - b) > thresh)
                    cnt++;
            }
            return cnt;
        }

        private static string SaveJpegTemp(BitmapSource bmp, string prefix, int quality)
        {
            string newPath = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}.jpg");
            using var fs = new FileStream(newPath, FileMode.Create);
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            encoder.Save(fs);
            return newPath;
        }

        private static void SaveHighQualityJpeg(Bitmap bmp, string outPath, long quality)
        {
            ImageCodecInfo? jpgEncoder = Array.Find(
                ImageCodecInfo.GetImageEncoders(),
                c => c.FormatID == ImageFormat.Jpeg.Guid);

            if (jpgEncoder == null)
            {
                bmp.Save(outPath, ImageFormat.Jpeg);
                return;
            }

            using var encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(Encoder.Quality, quality);
            bmp.Save(outPath, jpgEncoder, encParams);
        }
    }
}
