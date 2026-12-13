using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IPhoneMirror.App.Services;

// One-shot local coupon assistance. Only the three explicit coupon controls
// can be targeted; order submission and payment are not part of this feature.
internal static class DTouchPreferredCoupon
{
    internal const string ScheduleFormat = "yyyy-MM-dd HH:mm:ss";
    internal sealed record Target(Rect Badge, Rect Choice, Rect Okay, DTouchSelectionState State);
    private const RegexOptions Options = RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Checkout = new(@"^[ \t]*結[ \t\u3000]*帳[ \t\r]*$", Options);
    private static readonly Regex Entry = new(@"蝦[ \t\u3000]*皮[ \t\u3000]*優[ \t\u3000]*惠[ \t\u3000]*券", Options);
    private static readonly Regex CouponPage = new(@"選[ \t\u3000]*擇[ \t\u3000]*優[ \t\u3000]*惠[ \t\u3000]*券", Options);
    private static readonly Regex Badge = new(@"最[ \t\u3000]*佳[ \t\u3000]*首[ \t\u3000]*選", Options);
    private static readonly Regex Okay = new(@"^[ \t]*好[ \t\u3000]*的[ \t\r]*$", Options);

    internal static bool TrySchedule(string text, DateTime now, out DateTime due)
    {
        if (!DateTime.TryParseExact(text.Trim(), ScheduleFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out due))
            return false;
        due = DateTime.SpecifyKind(due, DateTimeKind.Local);
        return due > now && due - now <= TimeSpan.FromHours(24);
    }

    private static Rect Unique(ScreenTextPage page, Regex pattern, Rect frame, Func<Rect, bool> predicate)
    {
        var result = Rect.Empty;
        foreach (Match match in pattern.Matches(page.Text))
        {
            var bounds = page.MatchBounds(new ScreenTextPage.SearchMatch(match.Index, match.Index + match.Length, match.Value));
            if (bounds.IsEmpty || !frame.Contains(bounds) || !predicate(bounds)) continue;
            if (!result.IsEmpty) return Rect.Empty;
            result = bounds;
        }
        return result;
    }

    internal static bool IsCheckout(ScreenTextPage page, int width, int height)
    {
        if (width <= 0 || height <= width) return false;
        return !Unique(page, Checkout, new Rect(0, 0, width, height), b => b.Bottom < height * .22).IsEmpty &&
            !CouponPage.IsMatch(page.Text);
    }

    internal static Rect CheckoutEntry(ScreenTextPage page, int width, int height)
    {
        if (!IsCheckout(page, width, height)) return Rect.Empty;
        return Unique(page, Entry, new Rect(0, 0, width, height),
            b => b.Top > height * .12 && b.Bottom < height * .94 && b.Left < width * .65);
    }

    internal static bool TryLabels(ScreenTextPage page, int width, int height, out Rect badge, out Rect okay)
    {
        badge = okay = Rect.Empty;
        if (width <= 0 || height <= width) return false;
        var frame = new Rect(0, 0, width, height);
        var title = Unique(page, CouponPage, frame, b => b.Bottom < height * .25);
        if (title.IsEmpty) return false;
        badge = Unique(page, Badge, frame, b => b.Left > width * .65 && b.Top > title.Bottom &&
            b.Height >= 6 && b.Height <= height * .04 && b.Width >= b.Height * 1.8 && b.Width <= b.Height * 8);
        okay = Unique(page, Okay, frame, b => b.Top > height * .75 &&
            b.Left > width * .20 && b.Right < width * .80);
        return !badge.IsEmpty && !okay.IsEmpty && badge.Bottom < okay.Top;
    }

    internal static Target? Locate(ScreenTextPage page, BitmapSource bitmap)
    {
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
        if (!TryLabels(page, width, height, out var badge, out var okay)) return null;
        // Search a bounded neighborhood below the badge, then use the existing
        // circular-control classifier on candidate connected components.
        double unit = badge.Height, bx = badge.Left + badge.Width / 2;
        double half = Math.Max(badge.Width * .85, unit * 3);
        int left = Math.Max(0, (int)Math.Floor(bx - half));
        int right = Math.Min(width, (int)Math.Ceiling(bx + half));
        int top = Math.Max(0, (int)Math.Ceiling(badge.Bottom + unit * .15));
        int bottom = Math.Min((int)Math.Floor(okay.Top), (int)Math.Ceiling(badge.Bottom + unit * 6.5));
        int w = right - left, h = bottom - top;
        if (w < 16 || h < 16 || (long)w * h > 1000000) return null;
        var crop = new CroppedBitmap(bitmap, new Int32Rect(left, top, w, h));
        var converted = new FormatConvertedBitmap(crop, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[checked(w * h * 4)];
        converted.CopyPixels(bytes, w * 4, 0);
        var mask = new byte[w * h];
        for (var i = 0; i < mask.Length; i++)
        {
            var p = i * 4;
            if (bytes[p + 3] < 240) return null;
            int b = bytes[p], g = bytes[p + 1], r = bytes[p + 2];
            int min = Math.Min(r, Math.Min(g, b)), max = Math.Max(r, Math.Max(g, b));
            if (r >= 130 && r - g >= 40 && r - b >= 40) mask[i] = 1;
            else if (max - min <= 24 && min >= 50 && max <= 244) mask[i] = 2;
        }

        Target? result = null;
        var queue = new Queue<int>();
        for (var seed = 0; seed < mask.Length; seed++)
        {
            var kind = mask[seed];
            if (kind == 0) continue;
            mask[seed] = 0; queue.Enqueue(seed);
            int x0 = w, y0 = h, x1 = 0, y1 = 0, count = 0;
            while (queue.TryDequeue(out var current))
            {
                int x = current % w, y = current / w;
                x0 = Math.Min(x0, x); y0 = Math.Min(y0, y);
                x1 = Math.Max(x1, x + 1); y1 = Math.Max(y1, y + 1); count++;
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || nx >= w || ny < 0 || ny >= h) continue;
                    int next = ny * w + nx;
                    if (mask[next] != kind) continue;
                    mask[next] = 0; queue.Enqueue(next);
                }
            }
            int cw = x1 - x0, ch = y1 - y0;
            if (count < 12 || x0 == 0 || y0 == 0 || x1 == w || y1 == h ||
                cw < unit || ch < unit || cw > unit * 3.8 || ch > unit * 3.8 ||
                (double)cw / ch is < .78 or > 1.28) continue;
            double cx = left + (x0 + x1) / 2d, cy = top + (y0 + y1) / 2d;
            if (Math.Abs(cx - bx) > badge.Width * .65) continue;
            double side = Math.Max(16, Math.Max(cw, ch) * 1.5);
            side = Math.Max(side, height * .0101);
            var area = new Rect(cx - side / 2, cy - side / 2, side, side);
            if (area.Left < 0 || area.Right > width || area.Top <= badge.Bottom || area.Bottom >= okay.Top)
                continue;
            var region = DTouchFlowRegion.FromPixels(area.TopLeft, area.BottomRight, width, height);
            if (!region.IsValid) continue;
            var state = DTouchSelectionReview.Classify(bitmap, region);
            if (state == DTouchSelectionState.Unknown ||
                (kind == 1 && state != DTouchSelectionState.Selected) ||
                (kind == 2 && state != DTouchSelectionState.Unselected)) continue;
            if (result is not null) return null;
            result = new(badge, new Rect(left + x0, top + y0, cw, ch), okay, state);
        }
        return result;
    }

    internal static bool SameOffer(Target first, Target second)
    {
        double tolerance = Math.Max(8, first.Badge.Height * .6);
        bool Near(Rect a, Rect b) =>
            Math.Abs(a.Left + a.Width / 2 - b.Left - b.Width / 2) <= tolerance &&
            Math.Abs(a.Top + a.Height / 2 - b.Top - b.Height / 2) <= tolerance;
        return Near(first.Badge, second.Badge) && Near(first.Choice, second.Choice) && Near(first.Okay, second.Okay);
    }
}
