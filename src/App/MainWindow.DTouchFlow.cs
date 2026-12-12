using System.Windows;
using IPhoneMirror.App.Localization;
using IPhoneMirror.App.Models;
using IPhoneMirror.App.Services;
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
        async Task<bool> ReadText(DTouchFlowStep step, CancellationToken cancellation)
        {
            if (!Current() || source is null)
                throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
            var capture = _viewModel.CreateDeviceScreenshotCapture(source);
            var page = await Task.Run(async () =>
            {
                cancellation.ThrowIfCancellationRequested();
                var frame = capture() ?? throw new InvalidOperationException(LocalizationService.Get("ScreenshotNoFrame"));
                return await ScreenTextRecognition.ReadPageAsync(frame, cancellation);
            }, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (!Current()) throw new InvalidOperationException(LocalizationService.Get("DTouchFlowDevice"));
            return page.Find(step.Text, step.Exact, limit: 1).Count != 0;
        }
        var window = new DTouchFlowWindow(ReadText) { Owner = this };
        _dtouchFlow = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_dtouchFlow, window)) _dtouchFlow = null; };
        window.Show();
    }
}
