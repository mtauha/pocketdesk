using System.Runtime.InteropServices;
using Connector.Core.Locking;

namespace Connector.Agent;

/// <summary>Hidden message-only window that receives WTS session lock/unlock notifications.</summary>
internal sealed class SessionWatcher : NativeWindow, IDisposable
{
    private const int WmWtsSessionChange = 0x02B1;
    private const int WtsSessionLock = 0x7;
    private const int WtsSessionUnlock = 0x8;
    private const int NotifyForThisSession = 0;
    private static readonly IntPtr HwndMessage = new(-3);

    private readonly LockMonitor _monitor;

    public SessionWatcher(LockMonitor monitor)
    {
        _monitor = monitor;
        CreateHandle(new CreateParams { Parent = HwndMessage });
        WTSRegisterSessionNotification(Handle, NotifyForThisSession);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmWtsSessionChange)
        {
            switch (m.WParam.ToInt32())
            {
                case WtsSessionLock: _monitor.OnSessionLocked(); break;
                case WtsSessionUnlock: _monitor.OnSessionUnlocked(); break;
            }
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            WTSUnRegisterSessionNotification(Handle);
            DestroyHandle();
        }
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int flags);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);
}
