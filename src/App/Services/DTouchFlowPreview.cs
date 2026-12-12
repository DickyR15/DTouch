using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IPhoneMirror.App.Services;

// Presentation-only annotation. Never feed this image to OCR or input routing.
internal static class DTouchFlowPreview
{
    internal static BitmapSource Create(BitmapSource source, Rect bounds)
    {
        if (bounds.IsEmpty || !double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) ||
            !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) ||
            bounds.Width <= 0 || bounds.Height <= 0 ||
            bounds.Left < 0 || bounds.Top < 0 || bounds.Right > source.PixelWidth ||
            bounds.Bottom > source.PixelHeight)
            throw new ArgumentException("OCR bounds are outside the captured frame.", nameof(bounds));

        var scale = Math.Min(1d, 960d / Math.Max(source.PixelWidth, source.PixelHeight));
        var width = Math.Max(1, (int)Math.Round(source.PixelWidth * scale));
        var height = Math.Max(1, (int)Math.Round(source.PixelHeight * scale));
        var sx = (double)width / source.PixelWidth;
        var sy = (double)height / source.PixelHeight;
        var box = new Rect(bounds.X * sx, bounds.Y * sy, bounds.Width * sx, bounds.Height * sy);
        var center = new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawImage(source, new Rect(0, 0, width, height));
            drawing.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
            var outline = new Pen(Brushes.Black, 5);
            var marker = new Pen(Brushes.Orange, 2.5);
            drawing.DrawRectangle(null, outline, box);
            drawing.DrawRectangle(null, marker, box);
            foreach (var pen in new[] { outline, marker })
            {
                drawing.DrawLine(pen, new Point(center.X - 7, center.Y), new Point(center.X + 7, center.Y));
                drawing.DrawLine(pen, new Point(center.X, center.Y - 7), new Point(center.X, center.Y + 7));
            }
            drawing.Pop();
        }
        var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }
}
