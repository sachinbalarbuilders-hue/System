using System.Collections.Generic;
using System.Linq;

namespace PdfPrintUtility.Services
{
    /// <summary>
    /// Parses 1-based page range strings such as "1-3, 5, 8-10" into sorted 0-based page indices.
    /// </summary>
    public static class PageRangeParser
    {
        public static List<int> Parse(string? rangeText, int pageCount)
        {
            if (pageCount <= 0) return new List<int>();
            if (string.IsNullOrWhiteSpace(rangeText))
                return Enumerable.Range(0, pageCount).ToList();

            var pages = new List<int>();
            foreach (string rawPart in rangeText.Split(','))
            {
                string part = rawPart.Trim();
                if (part.Contains('-'))
                {
                    var bounds = part.Split('-');
                    if (bounds.Length == 2
                        && int.TryParse(bounds[0].Trim(), out int start)
                        && int.TryParse(bounds[1].Trim(), out int end))
                    {
                        start = System.Math.Max(1, start) - 1;
                        end = System.Math.Min(pageCount, end) - 1;
                        for (int p = start; p <= end; p++)
                        {
                            if (!pages.Contains(p)) pages.Add(p);
                        }
                    }
                }
                else if (int.TryParse(part, out int single))
                {
                    single--;
                    if (single >= 0 && single < pageCount && !pages.Contains(single))
                    {
                        pages.Add(single);
                    }
                }
            }

            pages.Sort();
            return pages.Count > 0 ? pages : Enumerable.Range(0, pageCount).ToList();
        }
    }
}
