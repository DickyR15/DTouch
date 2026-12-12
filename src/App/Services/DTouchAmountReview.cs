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
    private const string Money = @"\$\s*(?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]+)";
    private static readonly Regex CouponHeader = new(
        @"^\s*(?<discount>[0-9]{1,2}(?:\.[0-9]{1,2})?\s*折)\s*(?:最高折抵|最高抵扣)\s*(?<max>" + Money + @")\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MinimumLine = new(
        @"^\s*(?:低消|最低消費|最低消费)\s*(?<money>" + Money + @")\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex TotalLine = new(
        @"^\s*(?:總付款金額|总付款金额)\s*(?<money>" + Money + @")\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static DTouchAmountSnapshot Structure(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.TrimEntries);
        var coupons = new List<DTouchCouponText>();
        var totals = new List<string>();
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
                coupons.Add(new(header.Groups["discount"].Value, header.Groups["max"].Value,
                    minimum is { Success: true } ? minimum.Groups["money"].Value : null));
            }
            var total = TotalLine.Match(normalized);
            if (total.Success) totals.Add(total.Groups["money"].Value);
        }
        // Multiple total labels are ambiguous even if the text is identical.
        return new(coupons, totals.Count == 1 ? totals[0] : null, ExtractLines(text));
    }

    internal static string[] ExtractLines(string text) =>
        text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.Length <= 512 && AmountOrDiscount.IsMatch(line))
            .Take(80).ToArray();
}
