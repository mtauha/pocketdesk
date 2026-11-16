using System.Runtime.InteropServices;

namespace Connector.Core.Power;

/// <summary>
/// Holds a Windows power request that keeps the display (and system) on while remote access is enabled.
/// Slice 0 S5: on this Modern Standby laptop, display-off enters standby and suspends the agent.
/// </summary>
public sealed class DisplayKeepAwake : IPowerRequest, IDisposable
{
    private const int PowerRequestDisplayRequired = 0;
    private const int PowerRequestSystemRequired = 1;
    private const uint PowerRequestContextSimpleString = 0x1;

    private readonly Lock _gate = new();
    private IntPtr _request;
    private IntPtr _reason;
    private bool _active;

    public bool IsActive { get { lock (_gate) { return _active; } } }

    public void Enable()
    {
        lock (_gate)
        {
            if (_active) return;
            if (_request == IntPtr.Zero)
            {
                _reason = Marshal.StringToHGlobalUni("Connector: remote access enabled");
                var context = new ReasonContext { Version = 0, Flags = PowerRequestContextSimpleString, SimpleReasonString = _reason };
                _request = PowerCreateRequest(ref context);
                if (_request == IntPtr.Zero || _request == new IntPtr(-1))
                {
                    _request = IntPtr.Zero;
                    throw new InvalidOperationException($"PowerCreateRequest failed: {Marshal.GetLastPInvokeError()}");
                }
            }
            if (!PowerSetRequest(_request, PowerRequestDisplayRequired) || !PowerSetRequest(_request, PowerRequestSystemRequired))
            {
                throw new InvalidOperationException($"PowerSetRequest failed: {Marshal.GetLastPInvokeError()}");
            }
            _active = true;
        }
    }

    public void Disable()
    {
        lock (_gate)
        {
            if (!_active) return;
            PowerClearRequest(_request, PowerRequestDisplayRequired);
            PowerClearRequest(_request, PowerRequestSystemRequired);
            _active = false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_active)
            {
                PowerClearRequest(_request, PowerRequestDisplayRequired);
                PowerClearRequest(_request, PowerRequestSystemRequired);
                _active = false;
            }
            if (_request != IntPtr.Zero) { CloseHandle(_request); _request = IntPtr.Zero; }
            if (_reason != IntPtr.Zero) { Marshal.FreeHGlobal(_reason); _reason = IntPtr.Zero; }
        }
    }

    // REASON_CONTEXT: the union is sized for its largest member (Detailed: HMODULE + 2×ULONG + LPWSTR*).
    [StructLayout(LayoutKind.Sequential)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        public IntPtr SimpleReasonString;
        private IntPtr _pad1;
        private IntPtr _pad2;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerSetRequest(IntPtr handle, int requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerClearRequest(IntPtr handle, int requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
