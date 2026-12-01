using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using PdfiumViewer;
using PdfPrintUtility.Models;
using WpBreak = DocumentFormat.OpenXml.Wordprocessing.Break;
using WpColor = DocumentFormat.OpenXml.Wordprocessing.Color;
using WpParagraph = DocumentFormat.OpenXml.Wordprocessing.Paragraph;
using WpParagraphProperties = DocumentFormat.OpenXml.Wordprocessing.ParagraphProperties;
using WpRun = DocumentFormat.OpenXml.Wordprocessing.Run;
using WpRunProperties = DocumentFormat.OpenXml.Wordprocessing.RunProperties;
using WpTable = DocumentFormat.OpenXml.Wordprocessing.Table;
using WpTableCell = DocumentFormat.OpenXml.Wordprocessing.TableCell;
using WpTableProperties = DocumentFormat.OpenXml.Wordprocessing.TableProperties;
using WpTableRow = DocumentFormat.OpenXml.Wordprocessing.TableRow;
using WpText = DocumentFormat.OpenXml.Wordprocessing.Text;
using WpUnderline = DocumentFormat.OpenXml.Wordprocessing.Underline;

namespace PdfPrintUtility.Services
{
    public class WordExportOptions
    {
        public string ApiKey { get; set; } = string.Empty;
        public string Model { get; set; } = "gemini-3.5-flash-lite";
        public string FontName { get; set; } = "Nirmala UI";
        public string LanguageHint { get; set; } = "Gujarati + English";
        public string PageSize { get; set; } = "Auto"; // Auto, Legal, A4, Letter
        public string PageRange { get; set; } = string.Empty;
        public int RenderDpi { get; set; } = 300;
        public int DelayBetweenPagesMs { get; set; } = 4500;
        public bool InsertPageBreaks { get; set; } = true;
    }

    public class WordConversionProgress
    {
        public int CurrentPage { get; set; }
        public int TotalPages { get; set; }
        public string StatusMessage { get; set; } = string.Empty;
    }

    public class WordConversionResult
    {
        public List<string> OutputFiles { get; set; } = new List<string>();
        public int PagesProcessed { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class WordExportService
    {
        private sealed class PageRenderJob
        {
            public string SourcePath { get; set; } = string.Empty;
            public int PageIndexZeroBased { get; set; }
            public int PageNumberOneBased { get; set; }
            public int RotationDegrees { get; set; }
            public bool IsPdf { get; set; }
            public double PageWidthPt { get; set; } = 595.0;
            public double PageHeightPt { get; set; } = 842.0;

            public string PaperDescription
            {
                get
                {
                    double wIn = PageWidthPt / 72.0;
                    double hIn = PageHeightPt / 72.0;
                    double longIn = Math.Max(wIn, hIn);
                    double shortIn = Math.Min(wIn, hIn);
                    if (longIn > 12.8 && shortIn < 9.0)
                        return $"Legal India ({Math.Round(shortIn * 25.4)} x {Math.Round(longIn * 25.4)} mm)";
                    if (Math.Abs(longIn - 11.0) < 0.35 && Math.Abs(shortIn - 8.5) < 0.35)
                        return $"US Letter ({wIn:F1} x {hIn:F1} in)";
                    return $"Page size {wIn:F1} x {hIn:F1} in";
                }
            }
        }

        public static bool IsSupportedForWordOcr(string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            return ext == ".pdf" || Array.Exists(PrintManager.ImageExtensions, e => e == ext);
        }

        public static Task<WordConversionResult> ConvertCombinedAsync(
            IReadOnlyList<PrintFileItem> files,
            string outputDocxPath,
            WordExportOptions options,
            IProgress<WordConversionProgress>? progress = null,
            CancellationToken ct = default)
        {
            var jobs = BuildPageJobs(files, options.PageRange);
            if (jobs.Count == 0)
                throw new InvalidOperationException("No supported PDF or image pages found to convert.");

            return RunJobsToSingleDocxAsync(jobs, outputDocxPath, options, progress, ct);
        }

        public static async Task<WordConversionResult> ConvertSeparateAsync(
            IReadOnlyList<PrintFileItem> files,
            string outputDirectory,
            WordExportOptions options,
            IProgress<WordConversionProgress>? progress = null,
            CancellationToken ct = default)
        {
            Directory.CreateDirectory(outputDirectory);
            var supported = files.Where(f => IsSupportedForWordOcr(f.FilePath)).ToList();
            if (supported.Count == 0)
                throw new InvalidOperationException("No supported PDF or image files found to convert.");

            var fileJobsList = supported.Select(f =>
                (File: f, Jobs: BuildPageJobs(new[] { f }, supported.Count == 1 ? options.PageRange : string.Empty))).ToList();
            int totalPages = fileJobsList.Sum(x => x.Jobs.Count);
            int globalOffset = 0;

            var combinedResult = new WordConversionResult();

            foreach (var entry in fileJobsList)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Jobs.Count == 0) continue;

                string baseName = Path.GetFileNameWithoutExtension(entry.File.FilePath);
                string outPath = GetUniqueFilePath(Path.Combine(outputDirectory, $"{baseName}.docx"));
                var singleRes = await ProcessPageBatchAsync(entry.Jobs, outPath, options, globalOffset, totalPages, progress, ct);
                globalOffset += entry.Jobs.Count;

                combinedResult.OutputFiles.AddRange(singleRes.OutputFiles);
                combinedResult.PagesProcessed += singleRes.PagesProcessed;
                combinedResult.Warnings.AddRange(singleRes.Warnings);
            }

            return combinedResult;
        }

        private static Task<WordConversionResult> RunJobsToSingleDocxAsync(
            List<PageRenderJob> jobs,
            string outputDocxPath,
            WordExportOptions options,
            IProgress<WordConversionProgress>? progress,
            CancellationToken ct)
            => ProcessPageBatchAsync(jobs, outputDocxPath, options, 0, jobs.Count, progress, ct);

        private static async Task<WordConversionResult> ProcessPageBatchAsync(
            List<PageRenderJob> jobs,
            string outputDocxPath,
            WordExportOptions options,
            int globalStartOffset,
            int globalTotalPages,
            IProgress<WordConversionProgress>? progress,
            CancellationToken ct)
        {
            var result = new WordConversionResult();
            var extractedPages = new List<OcrPageResult>(jobs.Count);

            for (int i = 0; i < jobs.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var job = jobs[i];
                int currentGlobal = globalStartOffset + i + 1;
                string label = job.IsPdf
                    ? $"{Path.GetFileName(job.SourcePath)} (Page {job.PageNumberOneBased})"
                    : Path.GetFileName(job.SourcePath);

                string paperDesc = ResolvePaperDescription(options.PageSize, job.PaperDescription);
                progress?.Report(new WordConversionProgress
                {
                    CurrentPage = currentGlobal,
                    TotalPages = globalTotalPages,
                    StatusMessage = $"Reading {label} [{paperDesc}] with Gemini OCR ({currentGlobal}/{globalTotalPages})..."
                });

                byte[] imgBytes = await Task.Run(() => RenderJobToImageBytes(job, options.RenderDpi), ct);
                OcrPageResult pageResult;
                try
                {
                    pageResult = await GeminiOcrService.ExtractPageAsync(
                        imgBytes, "image/jpeg", options.ApiKey, options.Model, options.LanguageHint, paperDesc, ct,
                        status => progress?.Report(new WordConversionProgress
                        {
                            CurrentPage = currentGlobal,
                            TotalPages = globalTotalPages,
                            StatusMessage = $"{label}: {status}"
                        }));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.Warnings.Add($"{label}: {ex.Message}");
                    pageResult = new OcrPageResult
                    {
                        Blocks = new List<OcrBlock>
                        {
                            new OcrBlock { Type = "paragraph", Text = $"[OCR failed for {label}: {ex.Message}]" }
                        }
                    };
                }

                pageResult.PageWidthPt = job.PageWidthPt;
                pageResult.PageHeightPt = job.PageHeightPt;
                extractedPages.Add(pageResult);
                result.PagesProcessed++;

                if (currentGlobal < globalTotalPages && options.DelayBetweenPagesMs > 0)
                {
                    progress?.Report(new WordConversionProgress
                    {
                        CurrentPage = currentGlobal,
                        TotalPages = globalTotalPages,
                        StatusMessage = $"Pacing free-tier quota ({options.DelayBetweenPagesMs / 1000.0:F1}s) before next page..."
                    });
                    await Task.Delay(options.DelayBetweenPagesMs, ct);
                }
            }

            progress?.Report(new WordConversionProgress
            {
                CurrentPage = globalStartOffset + jobs.Count,
                TotalPages = globalTotalPages,
                StatusMessage = $"Building Word document: {Path.GetFileName(outputDocxPath)}..."
            });

            await Task.Run(() => WriteDocx(outputDocxPath, extractedPages, options.FontName, options.InsertPageBreaks, options.PageSize), ct);
            result.OutputFiles.Add(outputDocxPath);
            return result;
        }

        private static List<PageRenderJob> BuildPageJobs(IReadOnlyList<PrintFileItem> files, string pageRange)
        {
            var jobs = new List<PageRenderJob>();
            var supported = files.Where(f => File.Exists(f.FilePath) && IsSupportedForWordOcr(f.FilePath)).ToList();
            bool applyRange = supported.Count == 1 && !string.IsNullOrWhiteSpace(pageRange);

            foreach (var item in supported)
            {
                string ext = Path.GetExtension(item.FilePath).ToLowerInvariant();
                if (ext == ".pdf")
                {
                    using var doc = PdfDocument.Load(item.FilePath);
                    var pages = applyRange
                        ? ParsePageRange(pageRange, doc.PageCount)
                        : Enumerable.Range(0, doc.PageCount).ToList();

                    foreach (int idx in pages)
                    {
                        var sz = doc.PageSizes[idx];
                        bool swapped = ((item.Rotation % 180) + 180) % 180 == 90;
                        jobs.Add(new PageRenderJob
                        {
                            SourcePath = item.FilePath,
                            PageIndexZeroBased = idx,
                            PageNumberOneBased = idx + 1,
                            RotationDegrees = item.Rotation,
                            IsPdf = true,
                            PageWidthPt = swapped ? sz.Height : sz.Width,
                            PageHeightPt = swapped ? sz.Width : sz.Height
                        });
                    }
                }
                else
                {
                    double wPt = 595.0, hPt = 842.0;
                    try
                    {
                        using var img = System.Drawing.Image.FromFile(item.FilePath);
                        float hDpi = img.HorizontalResolution > 20 ? img.HorizontalResolution : 96f;
                        float vDpi = img.VerticalResolution > 20 ? img.VerticalResolution : 96f;
                        wPt = img.Width * 72.0 / hDpi;
                        hPt = img.Height * 72.0 / vDpi;
                        if (((item.Rotation % 180) + 180) % 180 == 90)
                            (wPt, hPt) = (hPt, wPt);
                    }
                    catch { }

                    jobs.Add(new PageRenderJob
                    {
                        SourcePath = item.FilePath,
                        PageIndexZeroBased = 0,
                        PageNumberOneBased = 1,
                        RotationDegrees = item.Rotation,
                        IsPdf = false,
                        PageWidthPt = wPt,
                        PageHeightPt = hPt
                    });
                }
            }

            return jobs;
        }

        public static List<int> ParsePageRange(string rangeText, int pageCount)
            => PageRangeParser.Parse(rangeText, pageCount);

        private static byte[] RenderJobToImageBytes(PageRenderJob job, int targetDpi)
        {
            int dpi = Math.Clamp(targetDpi, 150, 350);

            if (job.IsPdf)
            {
                using var doc = PdfDocument.Load(job.SourcePath);
                var sizePts = doc.PageSizes[job.PageIndexZeroBased];
                int widthPx = Math.Max(100, (int)Math.Round(sizePts.Width * dpi / 72.0));
                int heightPx = Math.Max(100, (int)Math.Round(sizePts.Height * dpi / 72.0));

                // Preserve full 300-DPI sharpness on US Legal (8.5x14in = 2550x4200px) and only cap oversized posters
                const int maxEdge = 4400;
                if (Math.Max(widthPx, heightPx) > maxEdge)
                {
                    double scale = (double)maxEdge / Math.Max(widthPx, heightPx);
                    widthPx = Math.Max(100, (int)Math.Round(widthPx * scale));
                    heightPx = Math.Max(100, (int)Math.Round(heightPx * scale));
                }

                using var rendered = doc.Render(job.PageIndexZeroBased, widthPx, heightPx, dpi, dpi, PdfRenderFlags.Annotations);
                using var bmp = new Bitmap(rendered);
                ApplyRotation(bmp, job.RotationDegrees);
                return EncodeJpeg(bmp, 92L);
            }
            else
            {
                using var raw = new Bitmap(job.SourcePath);
                ApplyExifOrientation(raw);
                ApplyRotation(raw, job.RotationDegrees);

                const int maxEdge = 4400;
                if (Math.Max(raw.Width, raw.Height) > maxEdge)
                {
                    double scale = (double)maxEdge / Math.Max(raw.Width, raw.Height);
                    int w = Math.Max(100, (int)Math.Round(raw.Width * scale));
                    int h = Math.Max(100, (int)Math.Round(raw.Height * scale));
                    using var resized = new Bitmap(w, h);
                    using (var g = Graphics.FromImage(resized))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(raw, 0, 0, w, h);
                    }
                    return EncodeJpeg(resized, 92L);
                }

                return EncodeJpeg(raw, 92L);
            }
        }

        private static byte[] EncodeJpeg(Bitmap bmp, long quality)
        {
            using var ms = new MemoryStream();
            var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            if (codec != null)
            {
                using var encParams = new EncoderParameters(1);
                encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                bmp.Save(ms, codec, encParams);
            }
            else
            {
                bmp.Save(ms, ImageFormat.Jpeg);
            }
            return ms.ToArray();
        }

        private static void ApplyRotation(Bitmap bmp, int rotationDegrees)
        {
            int norm = ((rotationDegrees % 360) + 360) % 360;
            if (norm == 90) bmp.RotateFlip(RotateFlipType.Rotate90FlipNone);
            else if (norm == 180) bmp.RotateFlip(RotateFlipType.Rotate180FlipNone);
            else if (norm == 270) bmp.RotateFlip(RotateFlipType.Rotate270FlipNone);
        }

        private static void ApplyExifOrientation(Bitmap bmp)
        {
            const int exifOrientationId = 0x0112;
            if (!Array.Exists(bmp.PropertyIdList, id => id == exifOrientationId)) return;

            try
            {
                var prop = bmp.GetPropertyItem(exifOrientationId);
                if (prop?.Value == null || prop.Value.Length < 2) return;
                int val = BitConverter.ToUInt16(prop.Value, 0);
                RotateFlipType rf = val switch
                {
                    2 => RotateFlipType.RotateNoneFlipX,
                    3 => RotateFlipType.Rotate180FlipNone,
                    4 => RotateFlipType.Rotate180FlipX,
                    5 => RotateFlipType.Rotate90FlipX,
                    6 => RotateFlipType.Rotate90FlipNone,
                    7 => RotateFlipType.Rotate270FlipX,
                    8 => RotateFlipType.Rotate270FlipNone,
                    _ => RotateFlipType.RotateNoneFlipNone
                };
                if (rf != RotateFlipType.RotateNoneFlipNone)
                {
                    bmp.RotateFlip(rf);
                    bmp.RemovePropertyItem(exifOrientationId);
                }
            }
            catch { }
        }

        private static string ResolvePaperDescription(string? preset, string detected)
        {
            return (preset ?? "Auto").Trim().ToLowerInvariant() switch
            {
                "legalindia" or "legal" => "Legal India (215 x 345 mm)",
                "a4" => "A4 (8.3 x 11.7 in)",
                "letter" => "Letter (8.5 x 11 in)",
                _ => detected
            };
        }

        private static void WriteDocx(
            string outputPath,
            IReadOnlyList<OcrPageResult> pages,
            string fontName,
            bool insertPageBreaks,
            string pageSizePreset = "Auto")
        {
            string resolvedFont = string.IsNullOrWhiteSpace(fontName) ? "Nirmala UI" : fontName.Trim();

            var first = pages.FirstOrDefault();
            double docWidthPt = first != null && first.PageWidthPt > 100 ? first.PageWidthPt : 595.0;
            double docHeightPt = first != null && first.PageHeightPt > 100 ? first.PageHeightPt : 842.0;

            uint docWidthTwips;
            uint docHeightTwips;
            switch ((pageSizePreset ?? "Auto").Trim().ToLowerInvariant())
            {
                case "legalindia":
                case "legal":
                    docWidthTwips = 12189; docHeightTwips = 19559; // 215 x 345 mm
                    break;
                case "a4":
                    docWidthTwips = 11906; docHeightTwips = 16838;
                    break;
                case "letter":
                    docWidthTwips = 12240; docHeightTwips = 15840;
                    break;
                default:
                    docWidthTwips = (uint)Math.Round(docWidthPt * 20.0);
                    docHeightTwips = (uint)Math.Round(docHeightPt * 20.0);
                    break;
            }
            if (docWidthPt > docHeightPt && docWidthTwips < docHeightTwips)
                (docWidthTwips, docHeightTwips) = (docHeightTwips, docWidthTwips);

            const int marginTwips = 792;
            double usableContentTwips = Math.Max(3600, (int)docWidthTwips - marginTwips * 2);

            using var wordDoc = WordprocessingDocument.Create(outputPath, WordprocessingDocumentType.Document);
            var mainPart = wordDoc.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());

            for (int pageIdx = 0; pageIdx < pages.Count; pageIdx++)
            {
                var page = pages[pageIdx];
                if (page.Blocks != null)
                {
                    foreach (var block in page.Blocks)
                    {
                        string t = (block.Type ?? "paragraph").ToLowerInvariant();
                        if (t == "table" && block.Rows != null && block.Rows.Count > 0)
                        {
                            body.AppendChild(BuildWordTable(block, resolvedFont, usableContentTwips));
                            body.AppendChild(new WpParagraph(new WpParagraphProperties(
                                new SpacingBetweenLines { After = "60", Line = "240", LineRule = LineSpacingRuleValues.Auto })));
                        }
                        else if (t == "divider")
                        {
                            body.AppendChild(BuildDividerParagraph());
                        }
                        else if (!string.IsNullOrWhiteSpace(block.Text))
                        {
                            body.AppendChild(BuildWordParagraph(block, resolvedFont));
                        }
                    }
                }

                if (insertPageBreaks && pageIdx < pages.Count - 1)
                {
                    body.AppendChild(new WpParagraph(new WpRun(new WpBreak { Type = BreakValues.Page })));
                }
            }

            var pgSz = new PageSize
            {
                Width = docWidthTwips,
                Height = docHeightTwips
            };
            if (docWidthTwips > docHeightTwips)
                pgSz.Orient = PageOrientationValues.Landscape;

            body.AppendChild(new SectionProperties(
                pgSz,
                new PageMargin
                {
                    Top = marginTwips,
                    Right = marginTwips,
                    Bottom = marginTwips,
                    Left = marginTwips,
                    Header = 540,
                    Footer = 540
                }
            ));

            mainPart.Document.Save();
        }

        private static WpParagraph BuildDividerParagraph()
        {
            return new WpParagraph(
                new WpParagraphProperties(
                    new ParagraphBorders(new BottomBorder { Val = BorderValues.Single, Size = 6, Space = 1, Color = "475569" }),
                    new SpacingBetweenLines { Before = "40", After = "80" }
                )
            );
        }

        private static WpParagraph BuildWordParagraph(OcrBlock block, string fontName)
        {
            string type = (block.Type ?? "paragraph").ToLowerInvariant();
            string text = block.Text ?? string.Empty;

            var pProps = new WpParagraphProperties();
            double defaultPt = type switch
            {
                "heading1" => 15.0,
                "heading2" => 13.0,
                "heading3" => 11.5,
                _ => 10.5
            };
            double pt = block.FontSizePt is > 6 and <= 36 ? block.FontSizePt.Value : defaultPt;
            string fontSizeHalfPts = ((int)Math.Round(pt * 2.0)).ToString();

            bool baseBold = block.Bold == true || type is "heading1" or "heading2" or "heading3";
            bool baseItalic = block.Italic == true;
            bool baseUnderline = block.Underline == true;

            int afterTwips = block.SpaceAfterPt is >= 0 and <= 36
                ? (int)Math.Round(block.SpaceAfterPt.Value * 20.0)
                : (type is "bullet" or "numbered" ? 60 : 80);

            int? beforeTwips = type switch
            {
                "heading1" => 120,
                "heading2" => 100,
                "heading3" => 80,
                _ => null
            };

            var spacing = new SpacingBetweenLines { After = afterTwips.ToString(), Line = "252", LineRule = LineSpacingRuleValues.Auto };
            if (beforeTwips != null) spacing.Before = beforeTwips.Value.ToString();
            pProps.AppendChild(spacing);

            int indentSteps = Math.Clamp(block.IndentLevel ?? 0, 0, 4);
            if (type is "bullet" or "numbered" && indentSteps == 0) indentSteps = 1;
            if (indentSteps > 0)
                pProps.AppendChild(new Indentation { Left = (indentSteps * 360).ToString() });

            if (type == "bullet" && !text.TrimStart().StartsWith("•") && !text.TrimStart().StartsWith("-"))
                text = "• " + text;

            JustificationValues? just = (block.Alignment ?? "left").ToLowerInvariant() switch
            {
                "center" => JustificationValues.Center,
                "right" => JustificationValues.Right,
                "justify" => JustificationValues.Both,
                _ => null
            };
            if (just != null)
                pProps.AppendChild(new Justification { Val = just.Value });

            var paragraph = new WpParagraph(pProps);
            AppendFormattedRuns(paragraph, text, fontName, fontSizeHalfPts, baseBold, baseItalic, baseUnderline);
            return paragraph;
        }

        private static WpTable BuildWordTable(OcrBlock block, string fontName, double usableContentTwips)
        {
            var rows = block.Rows!;
            int maxCols = rows.Max(r => r?.Count ?? 0);
            if (maxCols <= 0) maxCols = 1;

            bool hasBorders = block.TableHasBorders ?? true;
            bool firstRowHeader = block.FirstRowIsHeader ?? (hasBorders && rows.Count > 1);
            double tableFontPt = block.FontSizePt is > 6 and <= 24 ? block.FontSizePt.Value : 10.0;
            string tableHalfPts = ((int)Math.Round(tableFontPt * 2.0)).ToString();

            var table = new WpTable();
            TableBorders borders = hasBorders
                ? new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 6, Color = "64748B" },
                    new BottomBorder { Val = BorderValues.Single, Size = 6, Color = "64748B" },
                    new LeftBorder { Val = BorderValues.Single, Size = 6, Color = "64748B" },
                    new RightBorder { Val = BorderValues.Single, Size = 6, Color = "64748B" },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                    new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" })
                : new TableBorders(
                    new TopBorder { Val = BorderValues.None },
                    new BottomBorder { Val = BorderValues.None },
                    new LeftBorder { Val = BorderValues.None },
                    new RightBorder { Val = BorderValues.None },
                    new InsideHorizontalBorder { Val = BorderValues.None },
                    new InsideVerticalBorder { Val = BorderValues.None });

            int cellPadH = hasBorders ? 90 : 40;
            int cellPadV = hasBorders ? 60 : 30;
            var tblProps = new WpTableProperties(
                borders,
                new TableWidth { Width = ((int)usableContentTwips).ToString(), Type = TableWidthUnitValues.Dxa },
                new TableLayout { Type = TableLayoutValues.Fixed },
                new TableCellMarginDefault(
                    new TopMargin { Width = cellPadV.ToString(), Type = TableWidthUnitValues.Dxa },
                    new BottomMargin { Width = cellPadV.ToString(), Type = TableWidthUnitValues.Dxa },
                    new LeftMargin { Width = cellPadH.ToString(), Type = TableWidthUnitValues.Dxa },
                    new RightMargin { Width = cellPadH.ToString(), Type = TableWidthUnitValues.Dxa }
                )
            );
            table.AppendChild(tblProps);

            // Calculate proportional column widths in twips
            int[] colTwips = ComputeColumnWidthsTwips(maxCols, block.ColumnWidthsPct, usableContentTwips);
            var grid = new TableGrid();
            foreach (int w in colTwips)
                grid.AppendChild(new GridColumn { Width = w.ToString() });
            table.AppendChild(grid);

            for (int rIdx = 0; rIdx < rows.Count; rIdx++)
            {
                var rowData = rows[rIdx] ?? new List<string>();
                var tr = new WpTableRow();
                bool isHeader = rIdx == 0 && firstRowHeader;

                for (int cIdx = 0; cIdx < maxCols; cIdx++)
                {
                    string cellText = cIdx < rowData.Count ? (rowData[cIdx] ?? string.Empty) : string.Empty;
                    var tcProps = new TableCellProperties(
                        new TableCellWidth { Width = colTwips[cIdx].ToString(), Type = TableWidthUnitValues.Dxa }
                    );
                    if (isHeader)
                        tcProps.AppendChild(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = "F1F5F9" });

                    var p = new WpParagraph(
                        new WpParagraphProperties(new SpacingBetweenLines { After = "30", Line = "240", LineRule = LineSpacingRuleValues.Auto })
                    );
                    AppendFormattedRuns(p, cellText, fontName, tableHalfPts, isHeader, block.Italic == true, false);
                    tr.AppendChild(new WpTableCell(tcProps, p));
                }

                table.AppendChild(tr);
            }

            return table;
        }

        private static int[] ComputeColumnWidthsTwips(int colCount, List<int>? pctHints, double totalTwips)
        {
            var result = new int[colCount];
            if (pctHints != null && pctHints.Count == colCount && pctHints.Sum() > 0)
            {
                double sum = pctHints.Sum();
                for (int i = 0; i < colCount; i++)
                    result[i] = Math.Max(400, (int)Math.Round(totalTwips * (pctHints[i] / sum)));
                return result;
            }

            int equal = Math.Max(400, (int)Math.Round(totalTwips / colCount));
            for (int i = 0; i < colCount; i++) result[i] = equal;
            return result;
        }

        /// <summary>
        /// Splits text containing **bold** and __underline__ inline markers into structured OpenXML runs.
        /// </summary>
        private static void AppendFormattedRuns(
            WpParagraph paragraph,
            string rawText,
            string fontName,
            string sizeHalfPts,
            bool baseBold,
            bool baseItalic,
            bool baseUnderline)
        {
            var lines = rawText.Replace("\r\n", "\n").Split('\n');
            for (int lIdx = 0; lIdx < lines.Length; lIdx++)
            {
                if (lIdx > 0)
                    paragraph.AppendChild(new WpRun(new WpBreak()));

                string line = lines[lIdx];
                if (string.IsNullOrEmpty(line)) continue;

                int pos = 0;
                while (pos < line.Length)
                {
                    int nextBold = line.IndexOf("**", pos, StringComparison.Ordinal);
                    int nextUnder = line.IndexOf("__", pos, StringComparison.Ordinal);

                    int nextMarker = -1;
                    string marker = string.Empty;
                    if (nextBold >= 0 && (nextUnder < 0 || nextBold <= nextUnder))
                    {
                        nextMarker = nextBold;
                        marker = "**";
                    }
                    else if (nextUnder >= 0)
                    {
                        nextMarker = nextUnder;
                        marker = "__";
                    }

                    if (nextMarker < 0)
                    {
                        EmitTextRun(paragraph, line.Substring(pos), fontName, sizeHalfPts, baseBold, baseItalic, baseUnderline);
                        break;
                    }

                    if (nextMarker > pos)
                        EmitTextRun(paragraph, line.Substring(pos, nextMarker - pos), fontName, sizeHalfPts, baseBold, baseItalic, baseUnderline);

                    int close = line.IndexOf(marker, nextMarker + 2, StringComparison.Ordinal);
                    if (close < 0)
                    {
                        EmitTextRun(paragraph, line.Substring(nextMarker), fontName, sizeHalfPts, baseBold, baseItalic, baseUnderline);
                        break;
                    }

                    string span = line.Substring(nextMarker + 2, close - (nextMarker + 2));
                    EmitTextRun(
                        paragraph,
                        span,
                        fontName,
                        sizeHalfPts,
                        baseBold || marker == "**",
                        baseItalic,
                        baseUnderline || marker == "__");
                    pos = close + 2;
                }
            }
        }

        private static void EmitTextRun(
            WpParagraph paragraph,
            string text,
            string fontName,
            string sizeHalfPts,
            bool bold,
            bool italic,
            bool underline)
        {
            if (string.IsNullOrEmpty(text)) return;
            var run = new WpRun(CreateRunProperties(fontName, sizeHalfPts, bold, italic, underline));
            run.AppendChild(new WpText(text) { Space = SpaceProcessingModeValues.Preserve });
            paragraph.AppendChild(run);
        }

        private static WpRunProperties CreateRunProperties(string fontName, string sizeHalfPts, bool bold, bool italic, bool underline)
        {
            var rProps = new WpRunProperties(
                new RunFonts
                {
                    Ascii = fontName,
                    HighAnsi = fontName,
                    ComplexScript = fontName,
                    EastAsia = fontName
                },
                new FontSize { Val = sizeHalfPts },
                new FontSizeComplexScript { Val = sizeHalfPts },
                new WpColor { Val = "111827" }
            );

            if (bold)
            {
                rProps.AppendChild(new Bold());
                rProps.AppendChild(new BoldComplexScript());
            }
            if (italic)
            {
                rProps.AppendChild(new Italic());
                rProps.AppendChild(new ItalicComplexScript());
            }
            if (underline)
            {
                rProps.AppendChild(new WpUnderline { Val = UnderlineValues.Single });
            }

            return rProps;
        }

        private static string GetUniqueFilePath(string path)
        {
            if (!File.Exists(path)) return path;

            string dir = Path.GetDirectoryName(path) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);

            for (int i = 1; i < 1000; i++)
            {
                string candidate = Path.Combine(dir, $"{name}_{i}{ext}");
                if (!File.Exists(candidate)) return candidate;
            }
            return Path.Combine(dir, $"{name}_{Guid.NewGuid():N}{ext}");
        }
    }
}
