using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using IPhoneMirror.App.Localization;
using IPhoneMirror.App.Services;

namespace IPhoneMirror.App.Windows;

internal sealed class DTouchFlowRegionWindow : Window
{
    private readonly Canvas _surface;
    private readonly Rectangle _outline;
    private readonly Button _apply;
    private Point? _start;
    internal DTouchFlowRegion? Selection { get; private set; }
    private static string L(string key) => LocalizationService.Get("DTouchFlow" + key);

    internal DTouchFlowRegionWindow(BitmapSource bitmap, DTouchFlowRegion? initial, bool reviewOnly = false)
    {
        Title = L(reviewOnly ? "StateReview" : "RegionSelect");
        Width = 520; Height = 720; MinWidth = 300; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "PreviewPanelAltBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "AppFontFamily");

        var root = new DockPanel { Margin = new Thickness(12) };
        var hint = new TextBlock { Text = L(reviewOnly ? "StateHint" : "RegionHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        _apply = new Button { Content = L(reviewOnly ? "StateReview" : "RegionApply"), IsEnabled = false, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(2) };
        _apply.Click += (_, _) => { if (Selection?.IsValid == true) DialogResult = true; };
        var cancel = new Button { Content = L("RegionCancel"), IsCancel = true, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(2) };
        actions.Children.Add(_apply); actions.Children.Add(cancel);
        DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);

        _surface = new Canvas
        {
            Width = bitmap.PixelWidth, Height = bitmap.PixelHeight, Background = Brushes.Black,
            ClipToBounds = true, Cursor = Cursors.Cross
        };
        var image = new Image { Source = bitmap, Width = bitmap.PixelWidth, Height = bitmap.PixelHeight, Stretch = Stretch.Fill, IsHitTestVisible = false };
        _surface.Children.Add(image);
        _outline = new Rectangle
        {
            Stroke = Brushes.Orange, StrokeThickness = Math.Max(3, Math.Max(bitmap.PixelWidth, bitmap.PixelHeight) / 180d),
            Fill = new SolidColorBrush(Color.FromArgb(40, 255, 165, 0)), IsHitTestVisible = false, Visibility = Visibility.Collapsed
        };
        _surface.Children.Add(_outline);
        _surface.MouseLeftButtonDown += (_, e) =>
        {
            _start = e.GetPosition(_surface);
            _surface.CaptureMouse();
            UpdateSelection(_start.Value);
            e.Handled = true;
        };
        _surface.MouseMove += (_, e) =>
        {
            if (_start is not null && e.LeftButton == MouseButtonState.Pressed) UpdateSelection(e.GetPosition(_surface));
        };
        _surface.MouseLeftButtonUp += (_, e) =>
        {
            if (_start is null) return;
            UpdateSelection(e.GetPosition(_surface));
            _start = null;
            _surface.ReleaseMouseCapture();
            e.Handled = true;
        };
        _surface.LostMouseCapture += (_, _) => _start = null;
        root.Children.Add(new Viewbox { Child = _surface, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
        Content = root;
        if (initial?.IsValid == true) { Selection = initial; DrawSelection(); }
    }

    private void UpdateSelection(Point point)
    {
        if (_start is not { } start) return;
        var region = DTouchFlowRegion.FromPixels(start, point, _surface.Width, _surface.Height);
        Selection = region.IsValid ? region : null;
        DrawSelection();
    }

    private void DrawSelection()
    {
        _apply.IsEnabled = Selection?.IsValid == true;
        if (Selection is not { IsValid: true } region)
        {
            _outline.Visibility = Visibility.Collapsed;
            return;
        }
        var rect = region.ToPixels((int)_surface.Width, (int)_surface.Height);
        Canvas.SetLeft(_outline, rect.X); Canvas.SetTop(_outline, rect.Y);
        _outline.Width = rect.Width; _outline.Height = rect.Height;
        _outline.Visibility = Visibility.Visible;
    }
}
