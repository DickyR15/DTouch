using System.Windows;
using System.Windows.Media.Imaging;
using IPhoneMirror.App.Localization;
using IPhoneMirror.App.Models;
using IPhoneMirror.App.Services;
using IPhoneMirror.App.Services.Automation;
using IPhoneMirror.App.Windows;

namespace IPhoneMirror.App;

public partial class MainWindow
{
    private DTouchFlowWindow? _dtouchFlow;

    private void OnDTouchWorkflowClick(object sender, RoutedEventArgs e)
    {
        if (_dtouchFlow is not null) { _dtouchFlow.Activate(); return; }
        if (_shutdownStarted) return;
        var source = _viewModel.SelectedDevice?.Udid;
        ulong session = source is null ? 0UL : _viewModel.GetDeviceSessionHandle(source);
        bool Current() => !_shutdownStarted && !_mappingClosing && !_bossKeyHidden &&
            source is not null && !DeviceViewModel.IsMediaCastUdid(source) &&
            DeviceViewModel.UdidEquals(source, _viewModel.SelectedDevice?.Udid) &&
            _viewModel.CanCopyDeviceScreenText(source, session);
        async Task<BitmapSource> CaptureRegion(CancellationToken cancellation)
        {
            if (!Current() || source is null)
                throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
            var capture = _viewModel.CreateDeviceScreenshotCapture(source);
            var bitmap = await Task.Run(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                var frame = capture() ?? throw new InvalidOperationException(LocalizationService.Get("ScreenshotNoFrame"));
                return ScreenshotService.CreateBitmap(frame);
            }, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (!Current()) throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
            return bitmap;
        }

        async Task<(ScreenTextPage Page, Rect? Region)> ReadPage(DTouchFlowRegion? scope, CancellationToken cancellation)
        {
            if (!Current() || source is null)
                throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
            var capture = _viewModel.CreateDeviceScreenshotCapture(source);
            var (page, region) = await Task.Run(async () =>
            {
                cancellation.ThrowIfCancellationRequested();
                var frame = capture() ?? throw new InvalidOperationException(LocalizationService.Get("ScreenshotNoFrame"));
                var recognized = await ScreenTextRecognition.ReadPageAsync(frame, cancellation);
                return (recognized, scope?.ToPixels(checked((int)frame.Width), checked((int)frame.Height)));
            }, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (!Current()) throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
            return (page, region);
        }
        async Task<bool> ReadText(DTouchFlowStep step, CancellationToken cancellation)
        {
            var (page, region) = await ReadPage(step.Region, cancellation);
            return DTouchFlow.TextConditionMet(step, page, region);
        }
        async Task<DTouchAmountSnapshot> ReviewAmounts(CancellationToken cancellation)
        {
            var (page, _) = await ReadPage(null, cancellation);
            return DTouchAmountReview.Structure(page.Text);
        }
        async Task ConfirmText(DTouchFlowStep step,
            Func<string, System.Windows.Media.Imaging.BitmapSource, CancellationToken, Task> confirm,
            CancellationToken token)
        {
            if (!Current() || source is null || !MainPreviewHost.IsVisible)
                throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
            EnsureAutomationHost();
            var service = _automationService!;
            var id = AutomationDeviceId.Encode(source);
            var target = await service.TargetAsync(id, token);
            if (!target.Device.Capabilities.Tap || !target.Device.Capabilities.Screenshot)
                throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (!Current() || !target.IsCurrent() || !MainPreviewHost.IsVisible)
                    throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
                var frame = await target.Capture(token);
                if (frame is null) throw new InvalidOperationException(LocalizationService.Get("ScreenshotNoFrame"));
                var page = await Task.Run(() => ScreenTextRecognition.ReadPageAsync(frame, token), token);
                var region = step.Region?.ToPixels(checked((int)frame.Width), checked((int)frame.Height));
                var matches = page.Find(step.Text, step.Exact, limit: 2, region: region);
                if (matches.Count == 0) { await Task.Delay(1000, token); continue; }
                if (matches.Count != 1)
                    throw new InvalidOperationException(LocalizationService.Get("DTouchFlowTapBlocked"));
                var match = matches[0];
                var bounds = page.MatchBounds(match);
                if (bounds.IsEmpty)
                    throw new InvalidOperationException(LocalizationService.Get("DTouchFlowTapBlocked"));
                var selected = page.Text[match.Start..match.End];
                var snapshot = DTouchFlowPreview.Create(ScreenshotService.CreateBitmap(frame), bounds);
                // Show the entire frame and OCR line before granting one touch.
                await confirm(match.Context, snapshot, token);
                token.ThrowIfCancellationRequested();
                if (!Current() || !target.IsCurrent() || !MainPreviewHost.IsVisible)
                    throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
                var sent = await service.TapFromOcrAsync(id, async (freshTarget, ct) =>
                {
                    if (!Current() || !MainPreviewHost.IsVisible ||
                        freshTarget.Device.Geometry.Version != target.Device.Geometry.Version) return null;
                    var fresh = await freshTarget.Capture(ct);
                    if (fresh is null || fresh.Width != frame.Width || fresh.Height != frame.Height) return null;
                    var freshPage = await Task.Run(() => ScreenTextRecognition.ReadPageAsync(fresh, ct), ct);
                    var candidates = freshPage.Find(step.Text, step.Exact, limit: 2, region: region);
                    if (candidates.Count != 1 ||
                        !string.Equals(candidates[0].Context, match.Context, StringComparison.OrdinalIgnoreCase) ||
                        !freshPage.TryLocateStableMatch(selected, bounds, out var point, region: region)) return null;
                    var latest = await freshTarget.Capture(ct);
                    ct.ThrowIfCancellationRequested();
                    if (!Current() || !MainPreviewHost.IsVisible || latest is null || !SameOcrFrame(fresh, latest) ||
                        point.X < 0 || point.Y < 0 || point.X >= latest.Width || point.Y >= latest.Height) return null;
                    return (point.X, point.Y);
                }, token);
                if (!sent) throw new InvalidOperationException(LocalizationService.Get("DTouchFlowTapBlocked"));
                return; // Never retry a confirmed input.
            }
        }
        var window = new DTouchFlowWindow(ReadText, Current, ConfirmText, CaptureRegion, ReviewAmounts) { Owner = this };
        _dtouchFlow = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_dtouchFlow, window)) _dtouchFlow = null; };
        window.Show();
    }
}
