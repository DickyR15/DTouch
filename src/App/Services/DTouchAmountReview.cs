using System.Text;
using System.Text.RegularExpressions;

namespace IPhoneMirror.App.Services;

// Read-only text extraction. Preserve the recognized string; do not infer
// missing digits, parse prices as authoritative, rank offers or route input.
internal sealed record DTouchCouponText(string Discount, string Maximum, string? Minimum);
internal sealed record DTouchAmountSnapshot(IReadOnlyList<DTouchCouponText> Coupons, string? Total, string[] RawLines);

internal static class DTouchAmountReview
{
    private static readonly Regex AmountOrDiscount = new(
        @"(?:NT\s*[$＄]|[$＄])\s*[0-9０-９]+(?:[,，.．][0-9０-９]+)*|[0-9０-９]+(?:[.．][0-9０-９]+)?\s*折",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    // Read-only display of explicit OCR labels. No arithmetic, ranking,
    // selection status inference, or input routing. Preserve duplicates.
    // Windows OCR can insert spaces around punctuation and between CJK glyphs.
    // Allow them only within known labels and explicit punctuation, never join
    // independent digit groups or infer a missing decimal point or currency.
    private const string Money = @"\$\s*(?:[0-9]{1,3}(?:\s*,\s*[0-9]{3})+|[0-9]+)";
    private const string DiscountNumber = @"[0-9]{1,2}(?:\s*[.·・]\s*[0-9]{1,2})?";
    private const string TotalLabel = @"(?:總\s*付\s*款\s*金\s*額|总\s*付\s*款\s*金\s*额)";
    private static readonly Regex CouponHeader = new(
        @"^\s*(?<discount>" + DiscountNumber + @")\s*折\s*(?:最\s*高\s*折\s*抵|最\s*高\s*抵\s*扣)\s*(?<max>" + Money + @")\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MinimumLine = new(
        @"^\s*(?:低\s*消|最\s*低\s*消\s*[費费])\s*(?<money>" + Money + @")\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex TotalLine = new(
        @"^\s*" + TotalLabel + @"\s*[:：]?\s*(?<money>" + Money + @")\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex TotalLabelLine = new(
        @"^\s*" + TotalLabel,
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PointsText = new(
        @"蝦\s*幣|虾\s*币",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static string Compact(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
    private static string DisplayDiscount(string value) =>
        Compact(value).Replace('·', '.').Replace('・', '.') + " 折";

    internal static DTouchAmountSnapshot Structure(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.TrimEntries);
        var coupons = new List<DTouchCouponText>();
        var totals = new List<string>();
        var totalLabels = 0;
        for (var i = 0; i < lines.Length && i < 4096; i++)
        {
            if (lines[i].Length > 512) continue;
            var normalized = lines[i].Normalize(NormalizationForm.FormKC);
            var header = CouponHeader.Match(normalized);
            if (header.Success && coupons.Count < 40)
            {
                // Associate only a directly adjacent, explicit minimum line.
                // Unknown layout or intervening content is not guessed.
                var minimum = i + 1 < lines.Length && lines[i + 1].Length <= 512
                    ? MinimumLine.Match(lines[i + 1].Normalize(NormalizationForm.FormKC)) : null;
                coupons.Add(new(DisplayDiscount(header.Groups["discount"].Value), Compact(header.Groups["max"].Value),
                    minimum is { Success: true } ? Compact(minimum.Groups["money"].Value) : null));
            }
            if (TotalLabelLine.IsMatch(normalized)) totalLabels++;
            var total = TotalLine.Match(normalized);
            if (total.Success) totals.Add(Compact(total.Groups["money"].Value));
        }
        // Multiple total labels are ambiguous even if the text is identical.
        return new(coupons, lines.Length <= 4096 && totalLabels == 1 && totals.Count == 1 ? totals[0] : null, ExtractLines(text));
    }

    internal static string[] ExtractLines(string text) =>
        text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.Length <= 512 && (AmountOrDiscount.IsMatch(line) || PointsText.IsMatch(line)))
            .Take(80).ToArray();
}
