using System.Globalization;
using System.Text;
using System.Windows;

namespace IPhoneMirror.App.Services;

internal sealed class ScreenTextPage
{
    internal sealed record Word(int Start, int[] Boundaries, Rect Bounds)
    {
        internal int End => Start + Boundaries[^1];

        internal int Caret(double x)
        {
            var fraction = Math.Clamp((x - Bounds.Left) / Bounds.Width, 0, 1);
            return Start + Boundaries[(int)Math.Round(fraction * (Boundaries.Length - 1))];
        }

        internal Rect Highlight(int start, int end)
        {
            var first = Array.BinarySearch(Boundaries, start - Start);
            var last = Array.BinarySearch(Boundaries, end - Start);
            var unit = Bounds.Width / (Boundaries.Length - 1);
            return first < 0 || last <= first ? Rect.Empty :
                new Rect(Bounds.Left + first * unit, Bounds.Top, (last - first) * unit, Bounds.Height);
        }
    }

    internal sealed record SearchMatch(int Start, int End, string Context);

    // Search only one OCR line at a time. Exact mode matches the entire line or
    // one OCR word; partial mode also finds substrings and multi-word phrases.
    internal IReadOnlyList<SearchMatch> Find(string query, bool exact, int limit = 200, Rect? region = null)
    {
        var matches = new List<SearchMatch>();
        query = query.Trim();
        if (query.Length == 0 || query.Contains('\r') || query.Contains('\n') || limit <= 0) return matches;
        var lineStart = 0;
        while (lineStart < Text.Length && matches.Count < limit)
        {
            var newline = Text.IndexOf('\n', lineStart);
            var lineEnd = newline < 0 ? Text.Length : newline;
            if (lineEnd > lineStart && Text[lineEnd - 1] == '\r') lineEnd--;
            var line = Text[lineStart..lineEnd];
            var boundaries = StringInfo.ParseCombiningCharacters(line).Append(line.Length).ToHashSet();
            var offset = 0;
            while (offset <= line.Length - query.Length && matches.Count < limit)
            {
                var found = line.IndexOf(query, offset, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                var start = lineStart + found;
                var end = start + query.Length;
                var wholeLine = line[..found].Trim().Length == 0 && line[(found + query.Length)..].Trim().Length == 0;
                var wholeWord = Words.Any(word => word.Start == start && word.End == end);
                if ((!exact || wholeLine || wholeWord) &&
                    boundaries.Contains(found) && boundaries.Contains(found + query.Length) &&
                    Highlights(start, end).Any())
                {
                    var candidate = new SearchMatch(start, end, line);
                    var bounds = MatchBounds(candidate);
                    // Filter before applying the result cap. A partially visible
                    // word is not considered inside the selected rectangle.
                    if (!bounds.IsEmpty && (region is null || region.Value.Contains(bounds)))
                        matches.Add(candidate);
                }
                offset = found + Math.Max(1, query.Length);
            }
            if (newline < 0) break;
            lineStart = newline + 1;
        }
        return matches;
    }

    internal Rect MatchBounds(SearchMatch match)
    {
        var bounds = Rect.Empty;
        foreach (var rect in Highlights(match.Start, match.End)) bounds.Union(rect);
        return bounds;
    }

    // A repeated, moved or unlocatable label is not a valid touch target.
    internal bool TryLocateStableMatch(string text, Rect original, out Point center, Rect? region = null)
    {
        center = default;
        if (original.IsEmpty) return false;
        var matches = Find(text, exact: false, limit: 2, region: region);
        if (matches.Count != 1) return false;
        var fresh = MatchBounds(matches[0]);
        const double tolerance = 12;
        if (fresh.IsEmpty || Math.Abs(fresh.Left - original.Left) > tolerance ||
            Math.Abs(fresh.Top - original.Top) > tolerance ||
            Math.Abs(fresh.Right - original.Right) > tolerance ||
            Math.Abs(fresh.Bottom - original.Bottom) > tolerance) return false;
        center = new Point(fresh.Left + fresh.Width / 2, fresh.Top + fresh.Height / 2);
        return double.IsFinite(center.X) && double.IsFinite(center.Y);
    }

    internal string Text { get; }
    internal IReadOnlyList<Word> Words { get; }

    internal ScreenTextPage(IEnumerable<(string Text, IEnumerable<(string Text, Rect Bounds)> Words)> lines)
    {
        var text = new StringBuilder();
        var words = new List<Word>();
        foreach (var (line, lineWords) in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (text.Length > 0) text.AppendLine();
            var lineStart = text.Length;
            text.Append(line);
            var previous = 0;
            foreach (var (token, bounds) in lineWords)
            {
                if (token.Length == 0 || bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) continue;
                var index = line.IndexOf(token, previous, StringComparison.Ordinal);
                if (index < 0) continue;
                int[] boundaries = [.. StringInfo.ParseCombiningCharacters(token), token.Length];
                words.Add(new Word(lineStart + index, boundaries, bounds));
                previous = index + token.Length;
            }
        }
        Text = text.ToString();
        Words = words;
    }

    internal Word? HitWord(Point point, bool nearest)
    {
        Word? closest = null;
        var distance = double.PositiveInfinity;
        foreach (var word in Words)
        {
            var rect = word.Bounds;
            var dx = Math.Max(0, Math.Max(rect.Left - point.X, point.X - rect.Right));
            var dy = Math.Max(0, Math.Max(rect.Top - point.Y, point.Y - rect.Bottom));
            if (dx == 0 && dy == 0) return word;
            var score = dx * dx + dy * dy;
            if (nearest && score < distance)
            {
                distance = score;
                closest = word;
            }
        }
        return closest;
    }

    internal IEnumerable<Rect> Highlights(int start, int end)
    {
        foreach (var word in Words)
        {
            if (word.End <= start || word.Start >= end) continue;
            var highlight = word.Highlight(Math.Max(start, word.Start), Math.Min(end, word.End));
            if (!highlight.IsEmpty) yield return highlight;
        }
    }
}
