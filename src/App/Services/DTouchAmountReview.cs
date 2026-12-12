using System.Text.RegularExpressions;

namespace IPhoneMirror.App.Services;

// Read-only text extraction. Preserve the recognized string; do not infer
// missing digits, parse prices as authoritative, rank offers or route input.
internal static class DTouchAmountReview
{
    private static readonly Regex AmountOrDiscount = new(
        @"(?:NT\s*[$＄]|[$＄])\s*[0-9０-９]+(?:[,，.．][0-9０-９]+)*|[0-9０-９]+(?:[.．][0-9０-９]+)?\s*折",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    internal static string[] ExtractLines(string text) =>
        text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.Length <= 512 && AmountOrDiscount.IsMatch(line))
            .Take(80).ToArray();
}
