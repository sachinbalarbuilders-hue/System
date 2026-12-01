using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace PdfPrintUtility.Services
{
    public class AiRegionInspectResult
    {
        public string DetectedText { get; set; } = string.Empty;
        public string ReplacementText { get; set; } = string.Empty;
        public double EstimatedFontPt { get; set; } = 11.5;
        public string FontFamilyName { get; set; } = "Times New Roman";
        public bool IsBold { get; set; }
        public bool IsItalic { get; set; }
        public TextAlignment Alignment { get; set; } = TextAlignment.Left;
        public string TextColorHex { get; set; } = "#0F172A";
        public string Summary { get; set; } = string.Empty;
    }

    public class AiPageSuggestion
    {
        public string Action { get; set; } = "replace"; // replace | highlight | redact | add_text
        public string OriginalText { get; set; } = string.Empty;
        public string NewText { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public double YMin { get; set; }
        public double XMin { get; set; }
        public double YMax { get; set; }
        public double XMax { get; set; }
        public double EstimatedFontPt { get; set; } = 11.0;
        public string FontFamilyName { get; set; } = "Times New Roman";
        public bool IsBold { get; set; }
        public bool IsItalic { get; set; }
        public TextAlignment Alignment { get; set; } = TextAlignment.Left;
        public bool IsApplied { get; set; }

        public string DisplayTitle => Action.ToUpperInvariant() switch
        {
            "HIGHLIGHT" => "Highlight",
            "REDACT" => "Redact / Mask",
            "ADD_TEXT" => "Add Note / Text",
            _ => "Replace Text"
        };
    }

    /// <summary>
    /// AI assistant powered by Gemini Vision for reading cropped regions or full PDF pages
    /// with typography, alignment, weight, and font-family matching across Gujarati &amp; English docs.
    /// </summary>
    public static class GeminiPdfEditService
    {
        private static readonly object RegionSchema = new
        {
            type = "OBJECT",
            properties = new
            {
                detectedText = new { type = "STRING" },
                replacementText = new { type = "STRING" },
                fontStyle = new
                {
                    type = "STRING",
                    @enum = new[] { "serif", "sans", "arial", "mono", "gujarati" }
                },
                estimatedFontPt = new { type = "NUMBER" },
                isBold = new { type = "BOOLEAN" },
                isItalic = new { type = "BOOLEAN" },
                alignment = new
                {
                    type = "STRING",
                    @enum = new[] { "left", "center", "right" }
                },
                textColorHex = new { type = "STRING" },
                summary = new { type = "STRING" }
            },
            required = new[] { "detectedText", "replacementText", "fontStyle", "estimatedFontPt", "isBold", "isItalic", "alignment", "textColorHex" }
        };

        private static readonly object PageSuggestionsSchema = new
        {
            type = "OBJECT",
            properties = new
            {
                suggestions = new
                {
                    type = "ARRAY",
                    items = new
                    {
                        type = "OBJECT",
                        properties = new
                        {
                            action = new
                            {
                                type = "STRING",
                                @enum = new[] { "replace", "highlight", "redact", "add_text" }
                            },
                            originalText = new { type = "STRING" },
                            newText = new { type = "STRING" },
                            reason = new { type = "STRING" },
                            ymin = new { type = "NUMBER" },
                            xmin = new { type = "NUMBER" },
                            ymax = new { type = "NUMBER" },
                            xmax = new { type = "NUMBER" },
                            fontStyle = new
                            {
                                type = "STRING",
                                @enum = new[] { "serif", "sans", "arial", "mono", "gujarati" }
                            },
                            estimatedFontPt = new { type = "NUMBER" },
                            isBold = new { type = "BOOLEAN" },
                            isItalic = new { type = "BOOLEAN" },
                            alignment = new
                            {
                                type = "STRING",
                                @enum = new[] { "left", "center", "right" }
                            }
                        },
                        required = new[] { "action", "originalText", "newText", "reason", "ymin", "xmin", "ymax", "xmax", "fontStyle", "estimatedFontPt", "isBold", "isItalic", "alignment" }
                    }
                }
            },
            required = new[] { "suggestions" }
        };

        public static async Task<AiRegionInspectResult> InspectRegionAsync(
            byte[] regionPng,
            string apiKey,
            string model,
            string? userInstruction,
            double regionWidthPt = 160,
            double regionHeightPt = 24,
            string? embeddedFontsHint = null,
            CancellationToken ct = default)
        {
            string extra = string.IsNullOrWhiteSpace(userInstruction)
                ? "If no transformation is requested, set replacementText equal to detectedText cleanly formatted."
                : $"Apply this user edit instruction to produce replacementText: \"{userInstruction.Trim()}\"";
            string fontHint = string.IsNullOrWhiteSpace(embeddedFontsHint)
                ? string.Empty
                : $" EMBEDDED PDF FONTS ON THIS PAGE: {embeddedFontsHint}.";

            string prompt =
                $"You are assisting a user seamlessly editing a cropped region of a PDF document (physical size: {regionWidthPt:F0}pt wide × {regionHeightPt:F0}pt tall; 72pt = 1 inch).{fontHint} " +
                "1) Transcribe exact printed/scanned text into detectedText (preserving Gujarati Unicode and English accurately). " +
                $"2) {extra} " +
                "3) Match the original typography carefully so replacement blends seamlessly: " +
                "- fontStyle: 'serif' if letters have serifs (like Times New Roman / Georgia in legal docs/CVs), 'sans' for clean modern sans-serif (Calibri/Segoe), 'arial' for classic Helvetica/Arial, 'mono' for typewriter/code, or 'gujarati' for Gujarati script. " +
                $"- estimatedFontPt: calibrate against the box height ({regionHeightPt:F1}pt total) and line count! Typical body text is 10-12pt; a 15-18pt-tall single line box usually holds an 11-12pt font. " +
                "- isBold, isItalic, alignment ('left'|'center'|'right'), and textColorHex. " +
                "4) Provide a short 1-sentence summary. Return only JSON matching the schema.";

            string raw = await GeminiClient.GenerateFromImageAsync(
                regionPng, "image/png", prompt, RegionSchema, apiKey, model, maxOutputTokens: 2048, ct: ct, useCase: GeminiUseCase.PdfAiRegionEdit);

            return ParseRegionResult(raw);
        }

        public static async Task<List<AiPageSuggestion>> AnalyzePageAsync(
            byte[] pagePng,
            string apiKey,
            string model,
            string userGoal,
            double pageWidthPt = 595,
            double pageHeightPt = 842,
            string? embeddedFontsHint = null,
            CancellationToken ct = default)
        {
            string goal = string.IsNullOrWhiteSpace(userGoal)
                ? "Proofread spelling/grammar errors, outdated dates, or unclear placeholders on this page and suggest precise fixes."
                : userGoal.Trim();
            string fontHint = string.IsNullOrWhiteSpace(embeddedFontsHint)
                ? string.Empty
                : $" EMBEDDED PDF FONTS ON THIS PAGE: {embeddedFontsHint}.";

            string prompt =
                $"You are an AI PDF Copilot seamlessly editing this PDF page (page size: {pageWidthPt:F0}pt × {pageHeightPt:F0}pt; may contain English and Gujarati).{fontHint} " +
                $"USER GOAL: \"{goal}\" " +
                "Locate exact text spans matching the user goal. For each item return: " +
                "- action: 'replace' (cover old text + write newText seamlessly), 'highlight', 'redact', or 'add_text'. " +
                "- originalText: exact text snippet currently visible at that box. " +
                "- newText: revised/translated/corrected text (empty string for highlight/redact). " +
                "- reason: short explanation. " +
                "- ymin, xmin, ymax, xmax: VERY TIGHT normalized bounding box in [0..1000] scale enclosing ALL characters of originalText from first letter to last letter (so replacement covers it completely with no leftover letters, and aligns flush with the left/right text edge!). " +
                "- fontStyle: MUST match the surrounding document font ('serif' for Times New Roman / classic CV / legal print with serifs, 'arial' for Arial/Helvetica, 'sans' for Calibri/modern sans, 'mono' for monospace, or 'gujarati' for Gujarati script). " +
                "- estimatedFontPt: true typographic point size calibrated to the 72pt-per-inch page height (standard body text on A4/Letter is ~10-12pt; bold headings ~13-16pt). DO NOT overestimate font size. " +
                "- isBold, isItalic, alignment ('left'|'center'|'right'). " +
                "Return up to 20 items sorted top-to-bottom. Return only JSON matching the schema.";

            string raw = await GeminiClient.GenerateFromImageAsync(
                pagePng, "image/png", prompt, PageSuggestionsSchema, apiKey, model, maxOutputTokens: 8192, ct: ct, useCase: GeminiUseCase.PdfAiCopilot);

            return ParsePageSuggestions(raw);
        }

        public static AiRegionInspectResult ParseRegionResult(string rawJson)
        {
            string clean = GeminiClient.StripMarkdownFences(rawJson);
            using var doc = JsonDocument.Parse(clean);
            var root = doc.RootElement;

            string detected = root.TryGetProperty("detectedText", out var d) ? d.GetString() ?? "" : "";
            string replaced = root.TryGetProperty("replacementText", out var r) ? r.GetString() ?? "" : "";
            string fontStyle = root.TryGetProperty("fontStyle", out var fs) ? fs.GetString() ?? "" : "";

            return new AiRegionInspectResult
            {
                DetectedText = detected,
                ReplacementText = replaced,
                EstimatedFontPt = root.TryGetProperty("estimatedFontPt", out var f) ? Math.Clamp(f.GetDouble(), 7, 48) : 11.5,
                FontFamilyName = ResolveFontFamily(fontStyle, string.IsNullOrWhiteSpace(replaced) ? detected : replaced),
                IsBold = root.TryGetProperty("isBold", out var b) && b.GetBoolean(),
                IsItalic = root.TryGetProperty("isItalic", out var it) && it.GetBoolean(),
                Alignment = ParseAlignment(root.TryGetProperty("alignment", out var al) ? al.GetString() : null),
                TextColorHex = NormalizeHex(root.TryGetProperty("textColorHex", out var c) ? c.GetString() : null, "#0F172A"),
                Summary = root.TryGetProperty("summary", out var s) ? s.GetString() ?? "" : ""
            };
        }

        public static List<AiPageSuggestion> ParsePageSuggestions(string rawJson)
        {
            string clean = GeminiClient.StripMarkdownFences(rawJson);
            using var doc = JsonDocument.Parse(clean);
            var list = new List<AiPageSuggestion>();
            if (!doc.RootElement.TryGetProperty("suggestions", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var el in arr.EnumerateArray())
            {
                double ymin = el.TryGetProperty("ymin", out var y1) ? Math.Clamp(y1.GetDouble(), 0, 1000) : 0;
                double xmin = el.TryGetProperty("xmin", out var x1) ? Math.Clamp(x1.GetDouble(), 0, 1000) : 0;
                double ymax = el.TryGetProperty("ymax", out var y2) ? Math.Clamp(y2.GetDouble(), 0, 1000) : 0;
                double xmax = el.TryGetProperty("xmax", out var x2) ? Math.Clamp(x2.GetDouble(), 0, 1000) : 0;
                if (ymax <= ymin || xmax <= xmin) continue;

                string orig = el.TryGetProperty("originalText", out var ot) ? ot.GetString() ?? "" : "";
                string newTxt = el.TryGetProperty("newText", out var nt) ? nt.GetString() ?? "" : "";
                string fontStyle = el.TryGetProperty("fontStyle", out var fs) ? fs.GetString() ?? "" : "";

                list.Add(new AiPageSuggestion
                {
                    Action = el.TryGetProperty("action", out var a) ? (a.GetString() ?? "replace").ToLowerInvariant() : "replace",
                    OriginalText = orig,
                    NewText = newTxt,
                    Reason = el.TryGetProperty("reason", out var rs) ? rs.GetString() ?? "" : "",
                    YMin = ymin / 1000.0,
                    XMin = xmin / 1000.0,
                    YMax = ymax / 1000.0,
                    XMax = xmax / 1000.0,
                    FontFamilyName = ResolveFontFamily(fontStyle, string.IsNullOrWhiteSpace(newTxt) ? orig : newTxt),
                    EstimatedFontPt = el.TryGetProperty("estimatedFontPt", out var fp) ? Math.Clamp(fp.GetDouble(), 7, 48) : 11.0,
                    IsBold = el.TryGetProperty("isBold", out var ib) && ib.GetBoolean(),
                    IsItalic = el.TryGetProperty("isItalic", out var ii) && ii.GetBoolean(),
                    Alignment = ParseAlignment(el.TryGetProperty("alignment", out var al) ? al.GetString() : null)
                });
            }

            return list;
        }

        private static string ResolveFontFamily(string? fontStyle, string sampleText)
        {
            if (ContainsGujarati(sampleText))
                return "Nirmala UI";

            return (fontStyle ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "serif" => "Times New Roman",
                "arial" => "Arial",
                "mono" => "Consolas",
                "gujarati" => "Nirmala UI",
                _ => "Calibri"
            };
        }

        private static bool ContainsGujarati(string? text)
            => !string.IsNullOrEmpty(text) && text.Any(ch => ch >= '\u0A80' && ch <= '\u0AFF');

        private static TextAlignment ParseAlignment(string? alignment)
            => (alignment ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "center" => TextAlignment.Center,
                "right" => TextAlignment.Right,
                _ => TextAlignment.Left
            };

        private static string NormalizeHex(string? candidate, string fallback)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return fallback;
            string s = candidate.Trim();
            if (!s.StartsWith("#")) s = "#" + s;
            return (s.Length == 7 || s.Length == 9) ? s : fallback;
        }
    }
}
