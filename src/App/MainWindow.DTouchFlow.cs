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

    private bool _dtouchQuickGestureRunning;
    private async void OnDTouchQuickGestureClick(object sender, RoutedEventArgs e)
    {
        if (_dtouchQuickGestureRunning || _shutdownStarted || _mappingClosing || _bossKeyHidden ||
            sender is not System.Windows.Controls.Button { Tag: string action }) return;
        _dtouchQuickGestureRunning = true;
        try
        {
            if (action is "SwipeUp" or "SwipeDown")
            {
                var source = _viewModel.SelectedDevice?.Udid;
                if (source is null || !_viewModel.IsUsbControlTarget(source) || !MainPreviewHost.IsVisible ||
                    !CanForwardControlPointer(source, GetControlKeyboardWindow(source))) return;
                var guard = CapturePointerSendGuard(GetControlKeyboardWindow(source));
                bool Current() => guard() && !_shutdownStarted && !_mappingClosing && !_bossKeyHidden &&
                    MainPreviewHost.IsVisible && DeviceViewModel.UdidEquals(source, _viewModel.SelectedDevice?.Udid);
                EnsureAutomationHost();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _automationService!.SwipeFromLocalAsync(AutomationDeviceId.Encode(source),
                    action == "SwipeUp", Current, timeout.Token);
            }
            else if (Enum.TryParse<BluetoothShortcutAction>(action, out var shortcut))
                await SendConfiguredSystemShortcutAsync(shortcut);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            DiagnosticLogger.Warning("workflow", "quick_gesture_failed", ("type", error.GetType().Name));
        }
        finally { _dtouchQuickGestureRunning = false; }
    }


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
        async Task ApplyPreferred(Action<string> status, CancellationToken token)
        {
            if (!Current() || source is null || !MainPreviewHost.IsVisible)
                throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
            EnsureAutomationHost();
            var service = _automationService!;
            var id = AutomationDeviceId.Encode(source);
            var target = await service.TargetAsync(id, token);
            bool Valid() => Current() && target.IsCurrent() && MainPreviewHost.IsVisible;
            InvalidOperationException Blocked() => new(LocalizationService.Get("DTouchFlowPreferredBlocked"));
            if (!target.Device.Capabilities.Tap || !target.Device.Capabilities.Screenshot) throw Blocked();

            async Task<T> Read<T>(Func<ScreenTextPage, BitmapSource, T> inspect)
            {
                token.ThrowIfCancellationRequested();
                if (!Valid()) throw Blocked();
                var frame = await target.Capture(token) ?? throw Blocked();
                var bitmap = ScreenshotService.CreateBitmap(frame);
                var result = await Task.Run(async () =>
                    inspect(await ScreenTextRecognition.ReadPageAsync(frame, token), bitmap), token);
                if (!Valid()) throw Blocked();
                return result;
            }

            async Task Tap(Func<ScreenTextPage, BitmapSource, Rect> locate)
            {
                token.ThrowIfCancellationRequested();
                if (!Valid()) throw Blocked();
                var sent = await service.TapFromOcrAsync(id, async (freshTarget, ct) =>
                {
                    if (!Valid() || freshTarget.Device.Geometry.Version != target.Device.Geometry.Version) return null;
                    var fresh = await freshTarget.Capture(ct);
                    if (fresh is null) return null;
                    var bitmap = ScreenshotService.CreateBitmap(fresh);
                    var rect = await Task.Run(async () =>
                        locate(await ScreenTextRecognition.ReadPageAsync(fresh, ct), bitmap), ct);
                    if (rect.IsEmpty) return null;
                    var latest = await freshTarget.Capture(ct);
                    ct.ThrowIfCancellationRequested();
                    if (!Valid() || latest is null || !SameOcrFrame(fresh, latest)) return null;
                    var x = rect.Left + rect.Width / 2;
                    var y = rect.Top + rect.Height / 2;
                    if (x < 0 || y < 0 || x >= latest.Width || y >= latest.Height) return null;
                    return (x, y);
                }, token);
                if (!sent) throw Blocked();
            }

            async Task<DTouchPreferredCoupon.Target> WaitPreferred(Func<DTouchPreferredCoupon.Target, bool> accept)
            {
                // Bounded read-only checks after a navigation or selection.
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    await Task.Delay(400, token);
                    var match = await Read((page, bitmap) => DTouchPreferredCoupon.Locate(page, bitmap));
                    if (match is not null && accept(match)) return match;
                }
                throw Blocked();
            }

            status("PreferredOpening");
            await Tap((page, bitmap) => DTouchPreferredCoupon.CheckoutEntry(page, bitmap.PixelWidth, bitmap.PixelHeight));
            status("PreferredFinding");
            var initial = await WaitPreferred(_ => true);
            if (initial.State == DTouchSelectionState.Unselected)
            {
                status("PreferredSelecting");
                await Tap((page, bitmap) =>
                {
                    var match = DTouchPreferredCoupon.Locate(page, bitmap);
                    return match is not null && match.State == DTouchSelectionState.Unselected &&
                        DTouchPreferredCoupon.SameOffer(initial, match) ? match.Choice : Rect.Empty;
                });
            }
            var selected = await WaitPreferred(match => match.State == DTouchSelectionState.Selected &&
                DTouchPreferredCoupon.SameOffer(initial, match));

            status("PreferredReturning");
            await Tap((page, bitmap) =>
            {
                var match = DTouchPreferredCoupon.Locate(page, bitmap);
                return match is not null && match.State == DTouchSelectionState.Selected &&
                    DTouchPreferredCoupon.SameOffer(selected, match) ? match.Okay : Rect.Empty;
            });
            for (var attempt = 0; attempt < 5; attempt++)
            {
                await Task.Delay(400, token);
                if (await Read((page, bitmap) => DTouchPreferredCoupon.IsCheckout(page, bitmap.PixelWidth, bitmap.PixelHeight)))
                    return;
            }
            throw Blocked();
        }
        async Task RepeatTap(BitmapSource bitmap, DTouchFlowRegion region, int? count, TimeSpan? duration, int interval, Action<int> progress, CancellationToken token)
        {
            if (!Current() || source is null || !MainPreviewHost.IsVisible ||
                count is < 1 or > 10 || (duration is { } limit && (limit < TimeSpan.FromSeconds(1) || limit > TimeSpan.FromDays(1))) ||
                (count is not null && duration is not null) || interval is < 1000 or > 10000)
                throw new InvalidOperationException();
            EnsureAutomationHost();
            var service = _automationService!;
            var id = AutomationDeviceId.Encode(source);
            var initial = await service.TargetAsync(id, token);
            bool Valid() => Current() && initial.IsCurrent() && MainPreviewHost.IsVisible;
            if (!initial.Device.Capabilities.Tap || !initial.Device.Capabilities.Screenshot)
                throw new InvalidOperationException();
            byte[] Pixels(BitmapSource image)
            {
                var converted = new FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                var stride = checked(converted.PixelWidth * 4);
                var pixels = new byte[checked(stride * converted.PixelHeight)];
                converted.CopyPixels(pixels, stride, 0);
                return pixels;
            }
            var expected = Pixels(bitmap);
            var rect = region.ToPixels(bitmap.PixelWidth, bitmap.PixelHeight);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool WithinTime() => duration is null || clock.Elapsed < duration.Value;
            for (var i = 0; (count is null || i < count.Value) && WithinTime(); i++)
            {
                token.ThrowIfCancellationRequested();
                if (!Valid()) throw new InvalidOperationException();
                var sent = await service.TapFromOcrAsync(id, async (target, ct) =>
                {
                    if (!WithinTime() || !Valid() || target.Device.Geometry.Version != initial.Device.Geometry.Version) return null;
                    var frame = await target.Capture(ct);
                    if (frame is null || frame.Width != bitmap.PixelWidth || frame.Height != bitmap.PixelHeight) return null;
                    var currentBitmap = ScreenshotService.CreateBitmap(frame);
                    if (!Pixels(currentBitmap).AsSpan().SequenceEqual(expected)) return null;
                    var latest = await target.Capture(ct);
                    if (!WithinTime() || !Valid() || latest is null || !SameOcrFrame(frame, latest)) return null;
                    return (rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
                }, token);
                if (!sent)
                {
                    if (!WithinTime()) return;
                    throw new InvalidOperationException();
                }
                progress(i + 1);
                if (count is { } total && i + 1 >= total) return;
                var delay = TimeSpan.FromMilliseconds(interval);
                if (duration is { } end)
                {
                    var remaining = end - clock.Elapsed;
                    if (remaining <= TimeSpan.Zero) return;
                    if (remaining < delay) delay = remaining;
                }
                await Task.Delay(delay, token);
            }
        }
        var window = new DTouchFlowWindow(ReadText, Current, ConfirmText, CaptureRegion, ReviewAmounts, ApplyPreferred, RepeatTap) { Owner = this };
        _dtouchFlow = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_dtouchFlow, window)) _dtouchFlow = null; };
        window.Show();
    }
}
