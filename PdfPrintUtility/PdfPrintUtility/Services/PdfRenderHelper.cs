using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfiumViewer;

namespace PdfPrintUtility.Services
{
    /// <summary>
    /// Shared helper for rendering individual PDF pages into frozen WPF BitmapSources
    /// and assigning consistent per-document accent brushes.
    /// </summary>
    public static class PdfRenderHelper
    {
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        private static readonly SolidColorBrush[] DocPalette = BuildPalette(
            "#2563EB", // Blue
            "#059669", // Emerald
            "#7C3AED", // Violet
            "#D97706", // Amber
            "#E11D48", // Rose
            "#0891B2"  // Cyan
        );

        private static SolidColorBrush[] BuildPalette(params string[] hexCodes)
        {
            var result = new SolidColorBrush[hexCodes.Length];
            for (int i = 0; i < hexCodes.Length; i++)
            {
                var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hexCodes[i])!;
                brush.Freeze();
                result[i] = brush;
            }
            return result;
        }

        public static System.Windows.Media.Brush GetDocumentBrush(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return DocPalette[0];
            uint hash = 2166136261;
            string key = Path.GetFullPath(filePath).ToLowerInvariant();
            foreach (char c in key)
            {
                hash ^= c;
                hash *= 16777619;
            }
            return DocPalette[hash % (uint)DocPalette.Length];
        }

        public static BitmapSource RenderPage(PdfDocument doc, int pageIndex, int rotation, float dpi = 72f)
        {
            SizeF size = doc.PageSizes[pageIndex];
            int w = Math.Max(1, (int)(size.Width * dpi / 72f));
            int h = Math.Max(1, (int)(size.Height * dpi / 72f));

            using var bmp = (Bitmap)doc.Render(pageIndex, w, h, dpi, dpi, false);
            if (rotation == 90) bmp.RotateFlip(RotateFlipType.Rotate90FlipNone);
            else if (rotation == 180) bmp.RotateFlip(RotateFlipType.Rotate180FlipNone);
            else if (rotation == 270) bmp.RotateFlip(RotateFlipType.Rotate270FlipNone);

            IntPtr hBmp = bmp.GetHbitmap();
            try
            {
                var bs = Imaging.CreateBitmapSourceFromHBitmap(
                    hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bs.Freeze();
                return bs;
            }
            finally
            {
                DeleteObject(hBmp);
            }
        }

        public static BitmapSource? RenderPageFromFile(string filePath, int pageIndex, int rotation, float dpi = 200f)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
            using var doc = PdfDocument.Load(filePath);
            if (pageIndex < 0 || pageIndex >= doc.PageCount) return null;
            return RenderPage(doc, pageIndex, rotation, dpi);
        }

        public static byte[] EncodeBitmapSourceToPng(BitmapSource source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }

        public static byte[] CropNormalizedRegionToPng(BitmapSource source, double nx, double ny, double nw, double nh)
        {
            int px = Math.Clamp((int)Math.Floor(nx * source.PixelWidth), 0, Math.Max(0, source.PixelWidth - 2));
            int py = Math.Clamp((int)Math.Floor(ny * source.PixelHeight), 0, Math.Max(0, source.PixelHeight - 2));
            int pw = Math.Clamp((int)Math.Ceiling(nw * source.PixelWidth), 2, source.PixelWidth - px);
            int ph = Math.Clamp((int)Math.Ceiling(nh * source.PixelHeight), 2, source.PixelHeight - py);

            var cropped = new CroppedBitmap(source, new Int32Rect(px, py, pw, ph));
            return EncodeBitmapSourceToPng(cropped);
        }

        /// <summary>
        /// Returns visual width &amp; height in PDF points accounting for page rotation.
        /// </summary>
        public static (double WidthPt, double HeightPt) GetPageVisualSizePt(string filePath, int pageIndex, int extraRotation)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return (595, 842);
            using var doc = PdfDocument.Load(filePath);
            if (pageIndex < 0 || pageIndex >= doc.PageCount) return (595, 842);
            SizeF sz = doc.PageSizes[pageIndex];
            bool swapped = ((extraRotation % 180) + 180) % 180 == 90;
            return swapped ? (sz.Height, sz.Width) : (sz.Width, sz.Height);
        }

        private static (int X, int Y, int W, int H, BitmapSource Bgra) ExtractBgraAndBounds(
            BitmapSource source, double nx, double ny, double nw, double nh)
        {
            int px = Math.Clamp((int)Math.Floor(nx * source.PixelWidth), 0, source.PixelWidth - 1);
            int py = Math.Clamp((int)Math.Floor(ny * source.PixelHeight), 0, source.PixelHeight - 1);
            int pw = Math.Clamp((int)Math.Ceiling(nw * source.PixelWidth), 1, source.PixelWidth - px);
            int ph = Math.Clamp((int)Math.Ceiling(nh * source.PixelHeight), 1, source.PixelHeight - py);
            var formatted = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            return (px, py, pw, ph, formatted);
        }

        /// <summary>
        /// Samples edge pixels around a bounding box to match white/off-white paper background color for clean whiteout.
        /// </summary>
        public static string SampleRegionEdgeBackgroundHex(BitmapSource source, double nx, double ny, double nw, double nh)
        {
            try
            {
                var (px, py, pw, ph, formatted) = ExtractBgraAndBounds(source, nx, ny, nw, nh);
                int stride = pw * 4;
                byte[] buf = new byte[stride * ph];
                formatted.CopyPixels(new Int32Rect(px, py, pw, ph), buf, stride, 0);

                var rs = new List<byte>();
                var gs = new List<byte>();
                var bs = new List<byte>();

                int stepX = Math.Max(1, pw / 16);
                for (int x = 0; x < pw; x += stepX)
                {
                    foreach (int y in new[] { 0, ph - 1 })
                    {
                        int idx = y * stride + x * 4;
                        if (buf[idx + 2] > 180 && buf[idx + 1] > 180 && buf[idx] > 180)
                        {
                            bs.Add(buf[idx]);
                            gs.Add(buf[idx + 1]);
                            rs.Add(buf[idx + 2]);
                        }
                    }
                }

                if (rs.Count == 0) return "#FFFFFF";
                rs.Sort(); gs.Sort(); bs.Sort();
                int mid = rs.Count / 2;
                return $"#{rs[mid]:X2}{gs[mid]:X2}{bs[mid]:X2}";
            }
            catch
            {
                return "#FFFFFF";
            }
        }

        /// <summary>
        /// Samples darkest ink pixels inside the region so replacement text matches the actual PDF ink darkness/tint.
        /// </summary>
        public static string SampleDominantInkHex(BitmapSource source, double nx, double ny, double nw, double nh)
        {
            try
            {
                var (px, py, pw, ph, formatted) = ExtractBgraAndBounds(source, nx, ny, nw, nh);
                int stride = pw * 4;
                byte[] buf = new byte[stride * ph];
                formatted.CopyPixels(new Int32Rect(px, py, pw, ph), buf, stride, 0);

                var darkPixels = new List<(int Lum, byte R, byte G, byte B)>();
                int stepY = Math.Max(1, ph / 32);
                int stepX = Math.Max(1, pw / 64);
                for (int y = 0; y < ph; y += stepY)
                {
                    for (int x = 0; x < pw; x += stepX)
                    {
                        int idx = y * stride + x * 4;
                        byte b = buf[idx], g = buf[idx + 1], r = buf[idx + 2];
                        int lum = (r * 3 + g * 6 + b) / 10;
                        if (lum < 145)
                            darkPixels.Add((lum, r, g, b));
                    }
                }

                if (darkPixels.Count < 3) return "#111827";
                darkPixels.Sort((a, b) => a.Lum.CompareTo(b.Lum));
                // Take median of darkest half (core glyph interiors rather than blurred gray anti-alias edges)
                int coreIdx = Math.Max(0, darkPixels.Count / 4);
                var p = darkPixels[coreIdx];
                return $"#{p.R:X2}{p.G:X2}{p.B:X2}";
            }
            catch
            {
                return "#111827";
            }
        }

        /// <summary>
        /// Creates a seamlessly interpolated paper-matched cover patch from perimeter pixels so edits on
        /// slightly tinted or scanned paper do not look like flat rectangular stickers.
        /// Returns null when perimeter is pure uniform white (#FFFFFF).
        /// </summary>
        public static byte[]? CreateMatchedPatchPng(BitmapSource source, double nx, double ny, double nw, double nh)
        {
            try
            {
                var (px, py, pw, ph, formatted) = ExtractBgraAndBounds(source, nx, ny, nw, nh);
                int stride = pw * 4;
                byte[] buf = new byte[stride * ph];
                formatted.CopyPixels(new Int32Rect(px, py, pw, ph), buf, stride, 0);

                // Check if pure flat white across top/bottom border
                bool allPureWhite = true;
                for (int x = 0; x < pw && allPureWhite; x += Math.Max(1, pw / 12))
                {
                    int top = x * 4;
                    int bot = (ph - 1) * stride + x * 4;
                    if (buf[top] < 252 || buf[top + 1] < 252 || buf[top + 2] < 252 ||
                        buf[bot] < 252 || buf[bot + 1] < 252 || buf[bot + 2] < 252)
                        allPureWhite = false;
                }
                if (allPureWhite) return null;

                using var patch = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                System.Drawing.Color fallback = System.Drawing.Color.White;

                var topRow = new System.Drawing.Color[pw];
                var botRow = new System.Drawing.Color[pw];
                var leftCol = new System.Drawing.Color[ph];
                var rightCol = new System.Drawing.Color[ph];
                for (int x = 0; x < pw; x++)
                {
                    topRow[x] = SampleLightPixel(buf, stride, pw, ph, x, 0, fallback);
                    botRow[x] = SampleLightPixel(buf, stride, pw, ph, x, ph - 1, topRow[x]);
                }
                for (int y = 0; y < ph; y++)
                {
                    leftCol[y] = SampleLightPixel(buf, stride, pw, ph, 0, y, topRow[0]);
                    rightCol[y] = SampleLightPixel(buf, stride, pw, ph, pw - 1, y, botRow[pw - 1]);
                }

                for (int y = 0; y < ph; y++)
                {
                    double vy = ph > 1 ? (double)y / (ph - 1) : 0.5;
                    var leftC = leftCol[y];
                    var rightC = rightCol[y];
                    for (int x = 0; x < pw; x++)
                    {
                        double ux = pw > 1 ? (double)x / (pw - 1) : 0.5;
                        var topC = topRow[x];
                        var botC = botRow[x];

                        double rV = topC.R * (1 - vy) + botC.R * vy;
                        double gV = topC.G * (1 - vy) + botC.G * vy;
                        double bV = topC.B * (1 - vy) + botC.B * vy;
                        double rH = leftC.R * (1 - ux) + rightC.R * ux;
                        double gH = leftC.G * (1 - ux) + rightC.G * ux;
                        double bH = leftC.B * (1 - ux) + rightC.B * ux;

                        int r = Math.Clamp((int)Math.Round((rV + rH) * 0.5), 0, 255);
                        int g = Math.Clamp((int)Math.Round((gV + gH) * 0.5), 0, 255);
                        int b = Math.Clamp((int)Math.Round((bV + bH) * 0.5), 0, 255);

                        int edgeDist = Math.Min(Math.Min(x, pw - 1 - x), Math.Min(y, ph - 1 - y));
                        int alpha = edgeDist == 0 ? 150 : edgeDist == 1 ? 220 : 255;
                        patch.SetPixel(x, y, System.Drawing.Color.FromArgb(alpha, r, g, b));
                    }
                }

                using var ms = new MemoryStream();
                patch.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                return ms.ToArray();
            }
            catch
            {
                return null;
            }
        }

        public static string GetPageEmbeddedFontHints(string filePath, int pageIndex)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return string.Empty;
                using var doc = PdfSharp.Pdf.IO.PdfReader.Open(filePath, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                if (pageIndex < 0 || pageIndex >= doc.PageCount) return string.Empty;

                var page = doc.Pages[pageIndex];
                var resources = page.Elements.GetDictionary("/Resources");
                var fontsDict = resources?.Elements.GetDictionary("/Font");
                if (fontsDict == null || fontsDict.Elements.Count == 0) return string.Empty;

                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string key in fontsDict.Elements.Keys)
                {
                    var f = fontsDict.Elements.GetDictionary(key);
                    string? baseFont = f?.Elements.GetName("/BaseFont");
                    if (string.IsNullOrWhiteSpace(baseFont)) continue;
                    string trimmed = baseFont.TrimStart('/');
                    int plusIdx = trimmed.IndexOf('+');
                    if (plusIdx >= 0 && plusIdx + 1 < trimmed.Length)
                        trimmed = trimmed.Substring(plusIdx + 1);
                    names.Add(trimmed);
                }
                return names.Count > 0 ? string.Join(", ", names) : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static System.Drawing.Color SampleLightPixel(byte[] buf, int stride, int pw, int ph, int x, int y, System.Drawing.Color fallback)
        {
            for (int d = 0; d <= 3; d++)
            {
                int sx = Math.Clamp(x + (d % 2 == 0 ? d : -d), 0, pw - 1);
                int sy = Math.Clamp(y, 0, ph - 1);
                int idx = sy * stride + sx * 4;
                if (buf[idx + 2] > 185 && buf[idx + 1] > 185 && buf[idx] > 185)
                    return System.Drawing.Color.FromArgb(255, buf[idx + 2], buf[idx + 1], buf[idx]);
            }
            return fallback;
        }
    }
}
