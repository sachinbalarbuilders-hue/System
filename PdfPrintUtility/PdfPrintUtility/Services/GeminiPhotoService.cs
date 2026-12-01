using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace PdfPrintUtility.Services
{
    public class SmartPhotoDetectionResult
    {
        [JsonPropertyName("found")]
        public bool Found { get; set; }

        [JsonPropertyName("ymin")]
        public int YMin { get; set; }

        [JsonPropertyName("xmin")]
        public int XMin { get; set; }

        [JsonPropertyName("ymax")]
        public int YMax { get; set; }

        [JsonPropertyName("xmax")]
        public int XMax { get; set; }

        [JsonPropertyName("clockwise_rotation_needed")]
        public string ClockwiseRotationRaw { get; set; } = "0";

        [JsonIgnore]
        public int ClockwiseRotationNeeded
        {
            get
            {
                if (int.TryParse(ClockwiseRotationRaw?.Trim(), out int deg) && deg is (0 or 90 or 180 or 270))
                    return deg;
                return 0;
            }
        }

        [JsonPropertyName("notes")]
        public string? Notes { get; set; }
    }

    public static class GeminiPhotoService
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly object DetectionSchema = new
        {
            type = "OBJECT",
            required = new[] { "found", "ymin", "xmin", "ymax", "xmax", "clockwise_rotation_needed" },
            properties = new
            {
                found = new { type = "BOOLEAN" },
                ymin = new { type = "INTEGER" },
                xmin = new { type = "INTEGER" },
                ymax = new { type = "INTEGER" },
                xmax = new { type = "INTEGER" },
                clockwise_rotation_needed = new
                {
                    type = "STRING",
                    @enum = new[] { "0", "90", "180", "270" }
                },
                notes = new { type = "STRING" }
            }
        };

        public static async Task<SmartPhotoDetectionResult> DetectPassportPhotoAsync(
            string imagePath,
            string apiKey,
            string model,
            CancellationToken ct = default)
        {
            byte[] previewBytes = await Task.Run(() => EncodeResizedJpeg(imagePath, 1280), ct);

            const string prompt =
                "You are inspecting a flatbed scanner image containing a passport-size or ID photograph placed on the white scanner bed.\n" +
                "Locate the exact outer boundary of the printed photograph (ignoring any dust specks or marks on the empty white scanner bed around it).\n" +
                "IMPORTANT:\n" +
                "- Include the entire printed photograph (including any printed photo border/frame and the person's full shoulders/shirt down to the bottom edge of the photo).\n" +
                "- Return normalized integer coordinates on a 0 to 1000 scale: ymin, xmin, ymax, xmax.\n" +
                "- Set clockwise_rotation_needed to \"0\", \"90\", \"180\", or \"270\" so the person's head is upright.\n" +
                "- If no photo is visible, set found=false.";

            string raw = await GeminiClient.GenerateFromImageAsync(
                previewBytes, "image/jpeg", prompt, DetectionSchema, apiKey, model, 512, ct, GeminiUseCase.PassportCrop);

            string cleaned = GeminiClient.StripMarkdownFences(raw);
            var result = JsonSerializer.Deserialize<SmartPhotoDetectionResult>(cleaned, JsonOpts)
                ?? throw new InvalidOperationException("Could not parse AI photo detection response.");

            result.YMin = Math.Clamp(result.YMin, 0, 990);
            result.XMin = Math.Clamp(result.XMin, 0, 990);
            result.YMax = Math.Clamp(result.YMax, result.YMin + 10, 1000);
            result.XMax = Math.Clamp(result.XMax, result.XMin + 10, 1000);

            return result;
        }

        private static byte[] EncodeResizedJpeg(string imagePath, int maxEdge)
        {
            using var raw = new Bitmap(imagePath);
            int w = raw.Width;
            int h = raw.Height;

            if (Math.Max(w, h) > maxEdge)
            {
                double scale = (double)maxEdge / Math.Max(w, h);
                w = Math.Max(100, (int)Math.Round(w * scale));
                h = Math.Max(100, (int)Math.Round(h * scale));
            }

            using var resized = new Bitmap(w, h);
            using (var g = Graphics.FromImage(resized))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(raw, 0, 0, w, h);
            }

            using var ms = new MemoryStream();
            resized.Save(ms, ImageFormat.Jpeg);
            return ms.ToArray();
        }
    }
}
