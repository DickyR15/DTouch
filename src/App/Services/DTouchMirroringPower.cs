using System.Runtime.InteropServices;

namespace IPhoneMirror.App.Services;

// Owned by the WPF dispatcher. The injected delegate keeps tests independent
// of the machine power policy. Only system sleep is requested, not display on.
internal sealed class DTouchMirroringPower
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;
    private readonly Func<uint, uint> _set;
    private bool _active;
    internal DTouchMirroringPower(Func<uint, uint>? set = null) => _set = set ?? SetThreadExecutionState;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint flags);

    internal bool SetActive(bool requested)
    {
        if (_active == requested) return _active;
        if (_set(Continuous | (requested ? SystemRequired : 0)) != 0)
            _active = requested;
        return _active;
    }
}
