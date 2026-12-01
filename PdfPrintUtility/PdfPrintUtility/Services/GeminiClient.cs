using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PdfPrintUtility.Services
{
    public enum GeminiUseCase
    {
        General,
        PassportCrop,
        WordOcrDense,
        PdfAiRegionEdit,
        PdfAiCopilot
    }

    /// <summary>
    /// Shared HTTP client for Google Gemini API requests with header-based auth,
    /// use-case-based Auto model routing, per-attempt timeouts, live status reporting, and fast fallbacks.
    /// </summary>
    public static class GeminiClient
    {
        public const string AutoModelId = "auto";
        public const string AutoModelDisplay = "Auto (Smart per task)";

        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan // Managed per-attempt via linked CancellationTokenSource
        };

        private static readonly string[] DefaultFallbackCatalog =
        {
            "gemini-3.5-flash-lite",
            "gemini-3.1-flash-lite",
            "gemini-3.6-flash",
            "gemini-3.8-flash",
            "gemini-3-flash"
        };

        private static List<string> _cachedLiveModels = new List<string>();
        private static readonly object CacheLock = new object();
        private static readonly ConcurrentDictionary<string, DateTime> CooldownUntilUtc = new(StringComparer.OrdinalIgnoreCase);

        public static void ClearCooldowns() => CooldownUntilUtc.Clear();

        public static bool IsAutoModel(string? configuredModel)
        {
            if (string.IsNullOrWhiteSpace(configuredModel)) return true;
            string s = configuredModel.Trim();
            return s.Equals(AutoModelId, StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("auto", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsUsableFreeTierVisionModel(string shortName)
        {
            string m = shortName.ToLowerInvariant();
            if (!m.Contains("gemini")) return false;

            // Exclude 0/0 free-tier, audio/TTS, video/image-gen, live, research, robotics, and deprecated legacy families
            string[] excludedTokens =
            {
                "embedding", "tts", "audio", "robotics", "live", "image", "nano",
                "lyria", "genie", "omni", "transcribe", "translate", "computer",
                "research", "customtools", "thinking", "latest",
                "neon", "carbon", "argon", "pro",
                "gemini-1.", "gemini-2.", "gemini-2-"
            };
            foreach (string token in excludedTokens)
            {
                if (m.Contains(token)) return false;
            }
            return true;
        }

        public static async Task<List<string>> FetchAvailableModelsAsync(string apiKey, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new ArgumentException("API key is required.", nameof(apiKey));

            using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models");
            req.Headers.Add("x-goog-api-key", apiKey.Trim());

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

            using var resp = await Http.SendAsync(req, timeoutCts.Token);
            string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);

            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException(ExtractApiError(resp.StatusCode, body));

            var result = new List<string>();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in modelsEl.EnumerateArray())
                {
                    if (!m.TryGetProperty("name", out var nameEl)) continue;
                    string fullName = nameEl.GetString() ?? string.Empty;
                    string shortName = fullName.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                        ? fullName.Substring("models/".Length)
                        : fullName;

                    if (!IsUsableFreeTierVisionModel(shortName)) continue;

                    bool supportsGenerate = false;
                    if (m.TryGetProperty("supportedGenerationMethods", out var methodsEl) && methodsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var method in methodsEl.EnumerateArray())
                        {
                            if (string.Equals(method.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                            {
                                supportsGenerate = true;
                                break;
                            }
                        }
                    }

                    if (supportsGenerate && !result.Contains(shortName))
                        result.Add(shortName);
                }
            }

            var ordered = result
                .OrderByDescending(m => m.Contains("lite", StringComparison.OrdinalIgnoreCase)) // Show 500-RPD Lite models cleanly too
                .ThenByDescending(ExtractVersionScore)
                .ThenBy(m => m, StringComparer.OrdinalIgnoreCase)
                .ToList();

            lock (CacheLock)
            {
                if (ordered.Count > 0)
                    _cachedLiveModels = ordered;
            }

            return ordered;
        }

        public static List<string> ResolveModelCandidates(
            string? configuredModel,
            GeminiUseCase useCase,
            IReadOnlyList<string>? availableCatalog = null)
        {
            if (!IsAutoModel(configuredModel))
            {
                string clean = configuredModel!.Trim();
                if (clean.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                    clean = clean.Substring("models/".Length);
                return new List<string> { clean };
            }

            IReadOnlyList<string> catalog;
            if (availableCatalog != null && availableCatalog.Count > 0)
            {
                catalog = availableCatalog;
            }
            else
            {
                lock (CacheLock)
                {
                    catalog = _cachedLiveModels.Count > 0
                        ? _cachedLiveModels
                        : DefaultFallbackCatalog;
                }
            }

            var stable = catalog
                .Where(IsUsableFreeTierVisionModel)
                .ToList();
            if (stable.Count == 0) stable = catalog.ToList();

            var ranked = stable
                .OrderByDescending(m => ScoreModelForUseCase(m, useCase))
                .ThenByDescending(ExtractVersionScore)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .ToList();

            DateTime now = DateTime.UtcNow;
            var healthy = ranked.Where(m => !CooldownUntilUtc.TryGetValue(m, out var until) || until <= now).ToList();
            return healthy.Count > 0 ? healthy : ranked;
        }

        private static int ScoreModelForUseCase(string modelName, GeminiUseCase useCase)
        {
            string m = modelName.ToLowerInvariant();
            bool isLite = m.Contains("lite") || m.Contains("8b");
            bool isFlash = m.Contains("flash");
            bool isPro = m.Contains("pro");
            bool isExpOrPreview = m.Contains("-exp") || m.Contains("preview") || Regex.IsMatch(m, @"-\d{3}$");

            int tierScore = useCase switch
            {
                // 500 RPD / 15 RPM Lite models for fast photo crop & multi-page OCR reliability
                GeminiUseCase.PassportCrop => isLite ? 360 : (isFlash ? 200 : 80),

                // Word OCR: prefer full Flash for crisp layout (fallback to 500-RPD Lite when 20-RPD Flash is busy/exhausted)
                GeminiUseCase.WordOcrDense => (isFlash && !isLite) ? 320 : (isLite ? 260 : 80),

                // Edit PDF single-click AI Copilot & Smart Replace: Full Flash first, 500-RPD Lite fallback
                GeminiUseCase.PdfAiRegionEdit or GeminiUseCase.PdfAiCopilot => (isFlash && !isLite) ? 330 : (isLite ? 240 : 80),

                _ => (isFlash && !isLite) ? 280 : (isLite ? 250 : 120)
            };

            // Slightly prioritize 3.6-flash ahead of 3.8-flash when both exist so we hit fewer peak-demand 503s
            int minorPreference = m.Contains("3.6-flash") ? 5 : 0;
            int verBoost = ExtractVersionScore(m);
            int stabilityPenalty = isExpOrPreview ? -60 : 0;
            return tierScore + verBoost + minorPreference + stabilityPenalty;
        }

        private static int ExtractVersionScore(string modelName)
        {
            var match = Regex.Match(modelName, @"gemini-(\d+)(?:\.(\d+))?", RegexOptions.IgnoreCase);
            if (!match.Success) return 0;
            int major = int.TryParse(match.Groups[1].Value, out int maj) ? maj : 0;
            int minor = int.TryParse(match.Groups[2].Value, out int min) ? min : 0;
            return major * 10 + minor;
        }

        public static async Task<string> GenerateFromImageAsync(
            byte[] imageBytes,
            string mimeType,
            string prompt,
            object responseSchema,
            string apiKey,
            string model,
            int maxOutputTokens = 8192,
            CancellationToken ct = default,
            GeminiUseCase useCase = GeminiUseCase.General,
            Action<string>? onStatus = null)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("Gemini API key is not configured. Add your free key in Settings.");

            if (IsAutoModel(model))
            {
                bool needsDiscovery;
                lock (CacheLock) { needsDiscovery = _cachedLiveModels.Count == 0; }
                if (needsDiscovery)
                {
                    onStatus?.Invoke("Checking available Gemini models...");
                    try { await FetchAvailableModelsAsync(apiKey, ct); }
                    catch { /* Proceed cleanly with built-in catalog */ }
                }
            }

            List<string> candidates = ResolveModelCandidates(model, useCase);
            Exception? lastError = null;

            for (int cIdx = 0; cIdx < candidates.Count; cIdx++)
            {
                ct.ThrowIfCancellationRequested();
                string targetModel = candidates[cIdx];
                bool hasFallback = cIdx < candidates.Count - 1;
                onStatus?.Invoke($"Sending page ({imageBytes.Length / 1024} KB) to {targetModel}...");

                try
                {
                    string output = await SendGenerateWithRetriesAsync(
                        imageBytes, mimeType, prompt, responseSchema, apiKey, targetModel, maxOutputTokens,
                        hasFallback, onStatus, ct);
                    CooldownUntilUtc.TryRemove(targetModel, out _);
                    return output;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (hasFallback)
                {
                    lastError = ex;
                    int cooldownMinutes = ex.Message.Contains("404") || ex.Message.Contains("no longer available", StringComparison.OrdinalIgnoreCase)
                        ? 1440 // 24h skip for deprecated/unavailable models
                        : (ex.Message.Contains("429") || ex.Message.Contains("quota", StringComparison.OrdinalIgnoreCase) ? 60 : 5);
                    CooldownUntilUtc[targetModel] = DateTime.UtcNow.AddMinutes(cooldownMinutes);
                    string skipLabel = cooldownMinutes >= 60 ? "skipped (unavailable)" : $"cached skip {cooldownMinutes}m";
                    onStatus?.Invoke($"{targetModel} busy/unavailable — switching immediately to {candidates[cIdx + 1]} ({skipLabel})...");
                }
            }

            throw lastError ?? new InvalidOperationException("Gemini request failed.");
        }

        private static async Task<string> SendGenerateWithRetriesAsync(
            byte[] imageBytes,
            string mimeType,
            string prompt,
            object responseSchema,
            string apiKey,
            string cleanModel,
            int maxOutputTokens,
            bool hasFallback,
            Action<string>? onStatus,
            CancellationToken ct,
            bool suppressThinkingConfig = false)
        {
            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(cleanModel)}:generateContent";
            string base64Image = Convert.ToBase64String(imageBytes);

            var payload = new
            {
                contents = new[]
                {
                    new
                    {
                        parts = new object[]
                        {
                            new { text = prompt },
                            new { inline_data = new { mime_type = mimeType, data = base64Image } }
                        }
                    }
                },
                generationConfig = BuildGenerationConfig(cleanModel, maxOutputTokens, responseSchema, suppressThinkingConfig)
            };

            string jsonBody = JsonSerializer.Serialize(payload);
            // When fallback models exist, fail over immediately on 429/503 instead of sleeping
            int[] retryDelaysMs = hasFallback ? Array.Empty<int>() : new[] { 5000, 12000 };

            for (int attempt = 0; attempt <= retryDelaysMs.Length; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
                };
                request.Headers.Add("x-goog-api-key", apiKey.Trim());

                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(hasFallback ? TimeSpan.FromSeconds(45) : TimeSpan.FromSeconds(65));

                HttpResponseMessage response;
                string respText;
                try
                {
                    response = await Http.SendAsync(request, attemptCts.Token);
                    respText = await response.Content.ReadAsStringAsync(attemptCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException("No response within 45s");
                }

                using (response)
                {
                    if (response.IsSuccessStatusCode)
                        return ExtractCandidateText(respText);

                    if (!suppressThinkingConfig &&
                        response.StatusCode == HttpStatusCode.BadRequest &&
                        respText.Contains("thinking", StringComparison.OrdinalIgnoreCase))
                    {
                        return await SendGenerateWithRetriesAsync(
                            imageBytes, mimeType, prompt, responseSchema, apiKey, cleanModel,
                            maxOutputTokens, hasFallback, onStatus, ct, suppressThinkingConfig: true);
                    }

                    bool isRetryable = response.StatusCode == HttpStatusCode.TooManyRequests
                        || response.StatusCode == HttpStatusCode.ServiceUnavailable
                        || (int)response.StatusCode >= 500;

                    if (isRetryable && attempt < retryDelaysMs.Length)
                    {
                        int waitMs = retryDelaysMs[attempt];
                        if (response.Headers.RetryAfter?.Delta is TimeSpan delta && delta.TotalMilliseconds > 0)
                            waitMs = Math.Min(15000, Math.Max(waitMs, (int)delta.TotalMilliseconds + 400));

                        onStatus?.Invoke($"Rate-limited by {cleanModel}, retrying in {waitMs / 1000}s...");
                        await Task.Delay(waitMs, ct);
                        continue;
                    }

                    throw new InvalidOperationException(ExtractApiError(response.StatusCode, respText));
                }
            }

            throw new InvalidOperationException($"Gemini request failed for {cleanModel}.");
        }

        private static object BuildGenerationConfig(string modelName, int maxOutputTokens, object responseSchema, bool suppressThinkingConfig)
        {
            if (!suppressThinkingConfig &&
                modelName.Contains("flash", StringComparison.OrdinalIgnoreCase) &&
                !modelName.Contains("2.0", StringComparison.OrdinalIgnoreCase) &&
                !modelName.Contains("1.5", StringComparison.OrdinalIgnoreCase) &&
                !modelName.Contains("lite", StringComparison.OrdinalIgnoreCase))
            {
                return new
                {
                    temperature = 0.0,
                    maxOutputTokens,
                    responseMimeType = "application/json",
                    responseSchema,
                    thinkingConfig = new { thinkingBudget = 0 }
                };
            }

            return new
            {
                temperature = 0.0,
                maxOutputTokens,
                responseMimeType = "application/json",
                responseSchema
            };
        }

        public static string StripMarkdownFences(string rawText)
        {
            string cleaned = rawText.Trim();
            if (cleaned.StartsWith("```"))
            {
                int firstNewline = cleaned.IndexOf('\n');
                if (firstNewline >= 0) cleaned = cleaned.Substring(firstNewline + 1);
                if (cleaned.EndsWith("```")) cleaned = cleaned.Substring(0, cleaned.Length - 3);
                cleaned = cleaned.Trim();
            }
            return cleaned;
        }

        private static string ExtractCandidateText(string apiJson)
        {
            using var doc = JsonDocument.Parse(apiJson);
            if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
                throw new InvalidOperationException("Gemini returned no candidates.");

            var first = candidates[0];
            if (first.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            {
                var sb = new StringBuilder();
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var t))
                        sb.Append(t.GetString());
                }
                if (sb.Length > 0) return sb.ToString();
            }

            if (first.TryGetProperty("finishReason", out var reason))
                throw new InvalidOperationException($"Gemini could not process image (finishReason: {reason.GetString()}).");

            throw new InvalidOperationException("Gemini response did not contain any output.");
        }

        private static string ExtractApiError(HttpStatusCode statusCode, string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var err) && err.TryGetProperty("message", out var msg))
                    return $"Gemini API error ({(int)statusCode}): {msg.GetString()}";
            }
            catch { }

            return $"Gemini API error ({(int)statusCode} {statusCode}).";
        }
    }
}
