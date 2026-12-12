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
        int core = 0, ring = 0, coreOrange = 0, coreWhite = 0,
            ringOrange = 0, ringWhite = 0, ringGray = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var dx = (x + 0.5 - width / 2d) / (width / 2d);
            var dy = (y + 0.5 - height / 2d) / (height / 2d);
            var distance = dx * dx + dy * dy;
            var i = (y * width + x) * 4;
            if (pixels[i + 3] < 240) return DTouchSelectionState.Unknown;
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            var orange = r >= 130 && r - g >= 40 && r - b >= 40;
            var min = Math.Min(r, Math.Min(g, b));
            var max = Math.Max(r, Math.Max(g, b));
            var white = min >= 220;
            var gray = max - min <= 25 && r + g + b is >= 180 and <= 630;
            if (distance < 0.64 * 0.64)
            {
                core++;
                if (orange) coreOrange++;
                if (white) coreWhite++;
            }
            else if (distance > 0.68 * 0.68 && distance < 0.99 * 0.99)
            {
                ring++;
                if (orange) ringOrange++;
                if (white) ringWhite++;
                if (gray) ringGray++;
            }
        }
        if (core == 0 || ring == 0) return DTouchSelectionState.Unknown;
        var co = (double)coreOrange / core;
        var cw = (double)coreWhite / core;
        var ro = (double)ringOrange / ring;
        var rw = (double)ringWhite / ring;
        var rg = (double)ringGray / ring;
        if (co >= 0.55 && cw is >= 0.035 and <= 0.4 && ro >= 0.35)
            return DTouchSelectionState.Selected;
        if (cw >= 0.9 && co <= 0.03 && rg >= 0.12 && rw >= 0.2)
            return DTouchSelectionState.Unselected;
        return DTouchSelectionState.Unknown;
    }
}
