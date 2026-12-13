using System.Windows;
using IPhoneMirror.App.Services;

namespace IPhoneMirror.App;

public partial class MainWindow
{
    private readonly DTouchMirroringPower _dtouchPower = new();

    private void RefreshDTouchMirroringPower()
    {
        if (!Dispatcher.CheckAccess()) return;
        bool requested = !_shutdownStarted && Application.Current is not App { IsUiPreviewMode: true } &&
            _viewModel.DTouchKeepWindowsAwake && _viewModel.IsCapturing &&
            _viewModel.HasMirroringVideo && !_viewModel.IsAudioOnlyAirPlay && !_viewModel.IsMediaCastSelected;
        bool active = _dtouchPower.SetActive(requested);
        _viewModel.SetDTouchMirroringPowerStatus(active != requested ? "Failed" : active ? "Active" : "Inactive");
    }

    private void ReleaseDTouchMirroringPower()
    {
        var active = _dtouchPower.SetActive(false);
        _viewModel.SetDTouchMirroringPowerStatus(active ? "Failed" : "Inactive");
    }
}
