using System.Runtime.InteropServices;

namespace Connector.Core.Power;

/// <summary>Windows' "Allow wake timers" setting in the active power plan, on mains (AC) and on battery (DC).</summary>
public sealed record WakePolicy(string Ac, string Dc);

/// <summary>
/// What a schedule needs from Windows to wake the laptop (SPEC › schedule-options, r8): one wake timer, a
/// system-required power request while a run is due or going, and a read of the power plan's wake-timer setting.
/// Nothing here changes a setting. Faked in tests.
/// </summary>
public interface IWakeHardware
{
    /// <summary>Wake the laptop at this time (null cancels). Replaces any earlier time.</summary>
    void WakeAt(DateTimeOffset? at);

    /// <summary>Keep the system from sleeping (true) or let it (false).</summary>
    void HoldAwake(bool hold);

    WakePolicy Policy();
}

public sealed class Win32WakeHardware : IWakeHardware, IDisposable
{
    private const uint TimerAllAccess = 0x1F0003;
    private const int PowerRequestSystemRequired = 1;
    private const uint PowerRequestContextSimpleString = 0x1;

    // Power plan: Sleep › Allow wake timers.
    private static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid RtcWake = new("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d");

    private readonly Lock _gate = new();
    private IntPtr _timer;
    private IntPtr _request;
    private IntPtr _reason;
    private bool _held;

    public void WakeAt(DateTimeOffset? at)
    {
        lock (_gate)
        {
            if (_timer == IntPtr.Zero)
            {
                _timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TimerAllAccess);
                if (_timer == IntPtr.Zero) throw new InvalidOperationException($"CreateWaitableTimerEx failed: {Marshal.GetLastPInvokeError()}");
            }
            if (at is not { } when)
            {
                CancelWaitableTimer(_timer);
                return;
            }
            var due = when.ToUniversalTime().ToFileTime(); // positive = absolute UTC time
            if (!SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, true))
            {
                throw new InvalidOperationException($"SetWaitableTimer failed: {Marshal.GetLastPInvokeError()}");
            }
        }
    }

    public void HoldAwake(bool hold)
    {
        lock (_gate)
        {
            if (hold == _held) return;
            if (_request == IntPtr.Zero)
            {
                _reason = Marshal.StringToHGlobalUni("Connector: running a schedule");
                var context = new ReasonContext { Version = 0, Flags = PowerRequestContextSimpleString, SimpleReasonString = _reason };
                _request = PowerCreateRequest(ref context);
                if (_request == IntPtr.Zero || _request == new IntPtr(-1))
                {
                    _request = IntPtr.Zero;
                    throw new InvalidOperationException($"PowerCreateRequest failed: {Marshal.GetLastPInvokeError()}");
                }
            }
            if (hold ? PowerSetRequest(_request, PowerRequestSystemRequired) : PowerClearRequest(_request, PowerRequestSystemRequired)) _held = hold;
        }
    }

    public WakePolicy Policy()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var scheme) != 0) return new WakePolicy("unknown", "unknown");
        try
        {
            var plan = Marshal.PtrToStructure<Guid>(scheme);
            var sub = SubSleep;
            var setting = RtcWake;
            string Read(bool ac)
            {
                var r = ac
                    ? PowerReadACValueIndex(IntPtr.Zero, ref plan, ref sub, ref setting, out var v1)
                    : PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref sub, ref setting, out v1);
                return r != 0 ? "unknown" : v1 switch { 0 => "off", 1 => "on", 2 => "important", _ => "unknown" };
            }
            return new WakePolicy(Read(true), Read(false));
        }
        finally
        {
            LocalFree(scheme);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_timer != IntPtr.Zero) { CancelWaitableTimer(_timer); CloseHandle(_timer); _timer = IntPtr.Zero; }
            if (_request != IntPtr.Zero)
            {
                if (_held) PowerClearRequest(_request, PowerRequestSystemRequired);
                CloseHandle(_request);
                _request = IntPtr.Zero;
            }
            if (_reason != IntPtr.Zero) { Marshal.FreeHGlobal(_reason); _reason = IntPtr.Zero; }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        public IntPtr SimpleReasonString;
        private IntPtr _pad1;
        private IntPtr _pad2;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr arg, bool resume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelWaitableTimer(IntPtr timer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerSetRequest(IntPtr handle, int requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerClearRequest(IntPtr handle, int requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr rootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, out uint value);
}
