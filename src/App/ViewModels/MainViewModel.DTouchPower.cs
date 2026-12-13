using System.Windows;
using IPhoneMirror.App.Localization;

namespace IPhoneMirror.App.ViewModels;

internal sealed partial class MainViewModel
{
    private string _dtouchMirroringPowerStatus = "Inactive";

    public bool DTouchKeepWindowsAwake
    {
        get => Application.Current is App app && app.UpdateSettings.DTouchKeepWindowsAwake;
        set
        {
            if (Application.Current is not App app || app.UpdateSettings.DTouchKeepWindowsAwake == value) return;
            var previous = app.UpdateSettings.DTouchKeepWindowsAwake;
            app.UpdateSettings.DTouchKeepWindowsAwake = value;
            if (!app.SaveUpdateSettings())
            {
                app.UpdateSettings.DTouchKeepWindowsAwake = previous;
                ApplicationSettingsStatus = LocalizationService.Get("SetupSaveFailed");
            }
            OnPropertyChanged();
        }
    }

    public string DTouchMirroringPowerStatus => LocalizationService.Get("DTouchPower" + _dtouchMirroringPowerStatus);

    internal void SetDTouchMirroringPowerStatus(string status)
    {
        if (_dtouchMirroringPowerStatus == status) return;
        _dtouchMirroringPowerStatus = status;
        OnPropertyChanged(nameof(DTouchMirroringPowerStatus));
    }
}
