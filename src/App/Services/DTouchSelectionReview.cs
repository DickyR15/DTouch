using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IPhoneMirror.App.Services;

internal enum DTouchSelectionState { Unknown, Selected, Unselected }

// Presentation-only heuristic for a manually framed circular control.
// This is not a template detector or a source of workflow input.
internal static class DTouchSelectionReview
{
    internal static DTouchSelectionState Classify(BitmapSource source, DTouchFlowRegion region)
    {
        if (!region.IsValid) return DTouchSelectionState.Unknown;
        var bounds = region.ToPixels(source.PixelWidth, source.PixelHeight);
        var left = Math.Clamp((int)Math.Floor(bounds.Left), 0, source.PixelWidth);
        var top = Math.Clamp((int)Math.Floor(bounds.Top), 0, source.PixelHeight);
        var right = Math.Clamp((int)Math.Ceiling(bounds.Right), left, source.PixelWidth);
        var bottom = Math.Clamp((int)Math.Ceiling(bounds.Bottom), top, source.PixelHeight);
        var width = right - left;
        var height = bottom - top;
        if (!ValidSize(width, height)) return DTouchSelectionState.Unknown;
        var cropped = new CroppedBitmap(source, new Int32Rect(left, top, width, height));
        var converted = new FormatConvertedBitmap(cropped, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[checked(width * height * 4)];
        converted.CopyPixels(pixels, width * 4, 0);
        return ClassifyBgra(pixels, width, height);
    }

    private static bool ValidSize(int width, int height) =>
        width is >= 16 and <= 1024 && height is >= 16 and <= 1024 &&
        (double)width / height is >= 0.8 and <= 1.25;

    internal static DTouchSelectionState ClassifyBgra(byte[] pixels, int width, int height)
    {
        if (!ValidSize(width, height) || pixels.Length != width * height * 4)
            return DTouchSelectionState.Unknown;
        // The user's rectangle is a crop, not the control's geometry. Locate
        // the colored footprint only inside that manually selected crop.
        var orange = new bool[width * height];
        var gray = new bool[orange.Length];
        var light = new bool[orange.Length];
        var white = new bool[orange.Length];
        for (var p = 0; p < orange.Length; p++)
        {
            var i = p * 4;
            if (pixels[i + 3] < 240) return DTouchSelectionState.Unknown;
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            var min = Math.Min(r, Math.Min(g, b));
            var max = Math.Max(r, Math.Max(g, b));
            orange[p] = r >= 130 && r - g >= 40 && r - b >= 40;
            gray[p] = max - min <= 30 && min >= 50 && max <= 225;
            light[p] = min >= 200;
            white[p] = min >= 220;
        }
        var selected = Matches(orange, true);
        var unselected = Matches(gray, false);
        // Keep the previously verified orange path and original ambiguity rule.
        // Only try the thin neutral outline fallback when neither path matches.
        if (!selected && !unselected && !orange.Any(value => value))
            unselected = MatchesThinGrayOutline(pixels, width, height);
        return selected == unselected ? DTouchSelectionState.Unknown :
            selected ? DTouchSelectionState.Selected : DTouchSelectionState.Unselected;

        bool Matches(bool[] mask, bool filled)
        {
            int left = width, top = height, right = 0, bottom = 0, count = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                if (!mask[y * width + x]) continue;
                left = Math.Min(left, x); top = Math.Min(top, y);
                right = Math.Max(right, x + 1); bottom = Math.Max(bottom, y + 1);
                count++;
            }
            var w = right - left;
            var h = bottom - top;
            // Reject clipped controls, tiny marks and implausible geometry.
            if (count == 0 || w < 12 || h < 12 ||
                (double)w / h is < 0.78 or > 1.28 ||
                (double)w / width < 0.30 || (double)h / height < 0.30 ||
                left < 1 || top < 1 || right >= width || bottom >= height)
                return false;

            int core = 0, coreOrange = 0, coreLight = 0, ring = 0, ringColor = 0;
            int outsideColor = 0, near = 0, nearWhite = 0, sectors = 0;
            var cx = (left + right) / 2d;
            var cy = (top + bottom) / 2d;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var dx = (x + 0.5 - cx) / (w / 2d);
                var dy = (y + 0.5 - cy) / (h / 2d);
                var d = dx * dx + dy * dy;
                var p = y * width + x;
                if (d < 0.65 * 0.65)
                {
                    core++;
                    if (orange[p]) coreOrange++;
                    if (light[p]) coreLight++;
                }
                else if (d >= 0.70 * 0.70 && d <= 1.12 * 1.12)
                {
                    ring++;
                    if (mask[p])
                    {
                        ringColor++;
                        var sector = (int)((Math.Atan2(dy, dx) + Math.PI) * 4 / Math.PI) % 8;
                        sectors |= 1 << sector;
                    }
                }
                if (d > 1.12 * 1.12)
                {
                    if (mask[p]) outsideColor++;
                    if (d <= 1.45 * 1.45)
                    {
                        near++;
                        if (white[p]) nearWhite++;
                    }
                }
            }
            // All angular sectors must contribute; a square, stray mark or
            // ambiguous crop should not be accepted just for its color.
            if (core == 0 || ring == 0 || near == 0 || sectors != 255 ||
                (double)outsideColor / count > 0.08 || (double)nearWhite / near < 0.70)
                return false;
            var co = (double)coreOrange / core;
            var cl = (double)coreLight / core;
            var rc = (double)ringColor / ring;
            return filled
                ? co >= 0.48 && cl is >= 0.025 and <= 0.45 && rc >= 0.40
                : cl >= 0.85 && co <= 0.02 && rc >= 0.045;
        }
    }

    private static bool MatchesThinGrayOutline(byte[] pixels, int width, int height)
    {
        // Antialiased outlines can be much thinner than an annulus occupancy
        // threshold permits. Measure angular support and radial concentration
        // instead, with separate strong-contrast evidence and a white interior.
        var mask = new bool[width * height];
        var strong = new bool[mask.Length];
        var white = new bool[mask.Length];
        int left = width, top = height, right = 0, bottom = 0, count = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var p = y * width + x;
            var i = p * 4;
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            var min = Math.Min(r, Math.Min(g, b));
            var max = Math.Max(r, Math.Max(g, b));
            white[p] = min >= 235;
            if (max - min > 24 || min < 50 || max > 244) continue;
            mask[p] = true;
            strong[p] = max <= 225;
            count++;
            left = Math.Min(left, x); top = Math.Min(top, y);
            right = Math.Max(right, x + 1); bottom = Math.Max(bottom, y + 1);
        }
        var w = right - left;
        var h = bottom - top;
        if (count < 12 || w < 8 || h < 8 ||
            (double)w / h is < 0.78 or > 1.28 ||
            (double)w / width < 0.18 || (double)h / height < 0.18 ||
            left < 1 || top < 1 || right >= width || bottom >= height)
            return false;

        var cx = (left + right) / 2d;
        var cy = (top + bottom) / 2d;
        int ringColor = 0, strongRing = 0, sectors = 0;
        int core = 0, coreWhite = 0, near = 0, nearWhite = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var dx = (x + 0.5 - cx) / (w / 2d);
            var dy = (y + 0.5 - cy) / (h / 2d);
            var d = dx * dx + dy * dy;
            var p = y * width + x;
            if (d < 0.65 * 0.65)
            {
                core++;
                if (white[p]) coreWhite++;
            }
            if (d >= 0.76 * 0.76 && d <= 1.15 * 1.15 && mask[p])
            {
                ringColor++;
                if (strong[p]) strongRing++;
                var sector = (int)((Math.Atan2(dy, dx) + Math.PI) * 8 / Math.PI) % 16;
                sectors |= 1 << sector;
            }
            if (d > 1.15 * 1.15 && d <= 1.50 * 1.50)
            {
                near++;
                if (white[p]) nearWhite++;
            }
        }
        return core > 0 && near > 0 && strongRing >= 4 &&
            System.Numerics.BitOperations.PopCount((uint)sectors) >= 14 &&
            (double)ringColor / count >= 0.90 &&
            (double)coreWhite / core >= 0.95 &&
            (double)nearWhite / near >= 0.80;
    }
}
