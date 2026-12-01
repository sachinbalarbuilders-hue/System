using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace PdfPrintUtility.Services
{
    public class OcrPageResult
    {
        [JsonPropertyName("blocks")]
        public List<OcrBlock> Blocks { get; set; } = new List<OcrBlock>();

        [JsonIgnore]
        public double PageWidthPt { get; set; } = 595.0;

        [JsonIgnore]
        public double PageHeightPt { get; set; } = 842.0;
    }

    public class OcrBlock
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = "paragraph";

        [JsonPropertyName("alignment")]
        public string? Alignment { get; set; }

        [JsonPropertyName("bold")]
        public bool? Bold { get; set; }

        [JsonPropertyName("italic")]
        public bool? Italic { get; set; }

        [JsonPropertyName("underline")]
        public bool? Underline { get; set; }

        [JsonPropertyName("fontSizePt")]
        public double? FontSizePt { get; set; }

        [JsonPropertyName("indentLevel")]
        public int? IndentLevel { get; set; }

        [JsonPropertyName("spaceAfterPt")]
        public double? SpaceAfterPt { get; set; }

        [JsonPropertyName("text")]
        public string? Text { get; set; }

        [JsonPropertyName("rows")]
        public List<List<string>>? Rows { get; set; }

        [JsonPropertyName("tableHasBorders")]
        public bool? TableHasBorders { get; set; }

        [JsonPropertyName("firstRowIsHeader")]
        public bool? FirstRowIsHeader { get; set; }

        [JsonPropertyName("columnWidthsPct")]
        public List<int>? ColumnWidthsPct { get; set; }
    }

    public static class GeminiOcrService
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly object OcrResponseSchema = new
        {
            type = "OBJECT",
            required = new[] { "blocks" },
            properties = new
            {
                blocks = new
                {
                    type = "ARRAY",
                    items = new
                    {
                        type = "OBJECT",
                        required = new[] { "type" },
                        properties = new
                        {
                            type = new
                            {
                                type = "STRING",
                                @enum = new[] { "heading1", "heading2", "heading3", "paragraph", "bullet", "numbered", "table", "divider" }
                            },
                            alignment = new
                            {
                                type = "STRING",
                                @enum = new[] { "left", "center", "right", "justify" }
                            },
                            bold = new { type = "BOOLEAN" },
                            italic = new { type = "BOOLEAN" },
                            underline = new { type = "BOOLEAN" },
                            fontSizePt = new { type = "NUMBER" },
                            indentLevel = new { type = "INTEGER" },
                            spaceAfterPt = new { type = "NUMBER" },
                            text = new { type = "STRING" },
                            tableHasBorders = new { type = "BOOLEAN" },
                            firstRowIsHeader = new { type = "BOOLEAN" },
                            columnWidthsPct = new
                            {
                                type = "ARRAY",
                                items = new { type = "INTEGER" }
                            },
                            rows = new
                            {
                                type = "ARRAY",
                                items = new
                                {
                                    type = "ARRAY",
                                    items = new { type = "STRING" }
                                }
                            }
                        }
                    }
                }
            }
        };

        public static Task<List<string>> FetchAvailableModelsAsync(string apiKey, CancellationToken ct = default)
            => GeminiClient.FetchAvailableModelsAsync(apiKey, ct);

        public static async Task<OcrPageResult> ExtractPageAsync(
            byte[] imageBytes,
            string mimeType,
            string apiKey,
            string model,
            string languageHint,
            string paperDescription = "Standard document page",
            CancellationToken ct = default,
            Action<string>? onStatus = null)
        {
            string prompt = BuildOcrPrompt(languageHint, paperDescription);
            string output = await GeminiClient.GenerateFromImageAsync(
                imageBytes, mimeType, prompt, OcrResponseSchema, apiKey, model, 8192, ct, GeminiUseCase.WordOcrDense, onStatus);

            return ParseOcrPageResult(output);
        }

        private static string BuildOcrPrompt(string languageHint, string paperDescription)
        {
            string langNote = string.IsNullOrWhiteSpace(languageHint) ? "Gujarati and English" : languageHint;
            return
                $"You are an ultra-accurate layout-preserving document OCR engine for {langNote} office and legal documents ({paperDescription}).\n" +
                "Read the ENTIRE page from very top to very bottom and reproduce BOTH exact text AND exact Word layout into the JSON schema.\n\n" +
                "STRICT RULES:\n" +
                "1. Script Accuracy: Preserve exact Unicode Gujarati (ગુજરાતી) including all matras (માત્રા), anusvara (ં), halant, and conjuncts (જોડાક્ષર), plus English words, numbers, rupee signs, and dates verbatim. Never summarize or skip any line.\n" +
                "2. Mixed Formatting Inside Lines: Inside 'text' or table cells, wrap inline bold segments with **...** (e.g. '**Present Position:** Engineer' or '**નામ:** રમેશભાઈ') and underlined words/headings with __...__. Also set block-level bold, italic, underline, fontSizePt (typically 9..16pt matching original visual size), alignment (left/center/right/justify), indentLevel (0=flush, 1=sub-clause, 2=nested), and spaceAfterPt (e.g. 2..10pt).\n" +
                "3. Side-by-Side Columns, Key-Value Lists & Signature Blocks: Whenever text is aligned in 2+ visual columns horizontally (such as bordered tables, label : value alignment columns, two-column letterheads, or left/right party & witness signature blocks at the bottom), represent them as type='table'!\n" +
                "   - Set tableHasBorders=true for real grid tables with drawn lines.\n" +
                "   - Set tableHasBorders=false for borderless key-value alignments or side-by-side signature blocks!\n" +
                "   - Set firstRowIsHeader=true ONLY when row 0 is visibly a distinct header row.\n" +
                "   - Set columnWidthsPct summing to ~100 matching actual visual column widths (e.g. [32, 68] for label:value, [50, 50] for signatures).\n" +
                "4. Horizontal Rules: Use type='divider' for horizontal separator lines across the page.\n" +
                "5. Numbering & Clauses: Keep original Legal clause numbering verbatim ('(1)', '1.', '(અ)', etc.) in type='numbered' or 'paragraph' with appropriate indentLevel.\n" +
                "6. Stamps / Signatures: Transcribe readable stamp/seal text; use [Signature] only for handwritten squiggles.";
        }

        private static OcrPageResult ParseOcrPageResult(string rawText)
        {
            string cleaned = GeminiClient.StripMarkdownFences(rawText);
            try
            {
                var parsed = JsonSerializer.Deserialize<OcrPageResult>(cleaned, JsonOpts);
                if (parsed?.Blocks != null && parsed.Blocks.Count > 0)
                    return parsed;
            }
            catch { }

            var fallback = new OcrPageResult();
            foreach (var line in cleaned.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                fallback.Blocks.Add(new OcrBlock { Type = "paragraph", Text = line });
            }
            return fallback;
        }
    }
}
