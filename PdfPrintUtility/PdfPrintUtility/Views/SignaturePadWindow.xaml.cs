using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfPrintUtility.Services;
using Wpf.Ui.Controls;
using Color = System.Windows.Media.Color;

namespace PdfPrintUtility.Views
{
    public partial class SignaturePadWindow : FluentWindow
    {
        public static readonly string SavedSignaturePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PdfPrintUtility",
            "saved_signature.png");

        public byte[]? ResultingPngBytes { get; private set; }

        public SignaturePadWindow()
        {
            InitializeComponent();
            UpdateDrawingAttributes();
            if (File.Exists(SavedSignaturePath))
                UseSavedBtn.Visibility = Visibility.Visible;
        }

        private void InkColor_Changed(object sender, RoutedEventArgs e)
        {
            if (SigInkCanvas != null) UpdateDrawingAttributes();
        }

        private void ThicknessCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SigInkCanvas != null) UpdateDrawingAttributes();
        }

        private void UpdateDrawingAttributes()
        {
            Color inkColor = Colors.Black;
            if (InkBlueRadio.IsChecked == true) inkColor = Color.FromRgb(29, 78, 216);
            else if (InkRedRadio.IsChecked == true) inkColor = Color.FromRgb(220, 38, 38);

            double size = 3.6;
            if (ThicknessCombo.SelectedItem is ComboBoxItem cbi &&
                double.TryParse(cbi.Tag?.ToString(), out double parsed))
                size = parsed;

            SigInkCanvas.DefaultDrawingAttributes = new DrawingAttributes
            {
                Color = inkColor,
                Width = size,
                Height = size,
                FitToCurve = true,
                IgnorePressure = false
            };
        }

        private void SigInkCanvas_StrokeCollected(object sender, InkCanvasStrokeCollectedEventArgs e)
        {
            PadHint.Visibility = Visibility.Collapsed;
        }

        private void ClearBtn_Click(object sender, RoutedEventArgs e)
        {
            SigInkCanvas.Strokes.Clear();
            PadHint.Visibility = Visibility.Visible;
        }

        private void UseSavedBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!File.Exists(SavedSignaturePath)) return;
            ResultingPngBytes = File.ReadAllBytes(SavedSignaturePath);
            DialogResult = true;
            Close();
        }

        private void UploadStamp_Click(object sender, RoutedEventArgs e)
        {
            string? path = FileDialogHelper.OpenSingleFile(
                this,
                "Select Signature or Rubber Stamp Image",
                "Image Files (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp");
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            try
            {
                byte[] pngBytes = LoadAndPrepareStampImage(path, RemoveWhiteBgCheck.IsChecked == true);
                if (RememberSigCheck.IsChecked == true)
                    SaveReusableSignature(pngBytes);

                ResultingPngBytes = pngBytes;
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Could not load image: {ex.Message}", "Stamp Import Error",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }

        private void InsertBtn_Click(object sender, RoutedEventArgs e)
        {
            if (SigInkCanvas.Strokes.Count == 0)
            {
                System.Windows.MessageBox.Show("Please draw your signature first or upload a stamp image.", "Signature Empty",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                return;
            }

            Rect bounds = SigInkCanvas.Strokes.GetBounds();
            if (bounds.Width < 2 || bounds.Height < 2) return;

            double pad = 12;
            int w = Math.Max(16, (int)Math.Ceiling((bounds.Width + pad * 2) * 2));
            int h = Math.Max(16, (int)Math.Ceiling((bounds.Height + pad * 2) * 2));

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(2.0, 2.0));
                dc.PushTransform(new TranslateTransform(-bounds.Left + pad, -bounds.Top + pad));
                SigInkCanvas.Strokes.Draw(dc);
            }

            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);

            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var ms = new MemoryStream();
            enc.Save(ms);
            byte[] bytes = ms.ToArray();

            if (RememberSigCheck.IsChecked == true)
                SaveReusableSignature(bytes);

            ResultingPngBytes = bytes;
            DialogResult = true;
            Close();
        }

        private static byte[] LoadAndPrepareStampImage(string path, bool stripWhiteBackground)
        {
            using var src = new System.Drawing.Bitmap(path);
            using var bmp = new System.Drawing.Bitmap(src.Width, src.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
                g.DrawImage(src, 0, 0, src.Width, src.Height);

            if (stripWhiteBackground)
            {
                for (int y = 0; y < bmp.Height; y++)
                {
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        var px = bmp.GetPixel(x, y);
                        int minC = Math.Min(px.R, Math.Min(px.G, px.B));
                        if (minC > 228)
                            bmp.SetPixel(x, y, System.Drawing.Color.FromArgb(0, px.R, px.G, px.B));
                        else if (minC > 195)
                        {
                            int alpha = Math.Clamp((230 - minC) * 7, 0, px.A);
                            bmp.SetPixel(x, y, System.Drawing.Color.FromArgb(alpha, px.R, px.G, px.B));
                        }
                    }
                }
            }

            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }

        private static void SaveReusableSignature(byte[] pngBytes)
        {
            try
            {
                string? dir = Path.GetDirectoryName(SavedSignaturePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(SavedSignaturePath, pngBytes);
            }
            catch { }
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
