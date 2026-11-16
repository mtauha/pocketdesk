using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Connector.Core.Machine;

/// <summary>The machine-level actions the phone can trigger. Tests substitute a fake so they never lock or power off.</summary>
public interface ISystemActions
{
    void Lock();
    /// <summary>Enters standby. Returns false if Windows refused.</summary>
    bool Sleep();
    bool Shutdown();
    bool Restart();
    /// <summary>Current clipboard text, or null if the clipboard holds no text.</summary>
    string? GetClipboardText();
    bool SetClipboardText(string text);
}

/// <summary>Win32 implementation. Clipboard uses the plain Win32 API (no STA/OLE needed for CF_UNICODETEXT).</summary>
public sealed class Win32SystemActions : ISystemActions
{
    public void Lock() => LockWorkStation();

    public bool Sleep()
    {
        // Classic S3 sleep: SetSuspendState. Modern Standby (S0 Low Power Idle, this laptop) has no S3 — there
        // SetSuspendState can hibernate instead, so turn the display off, which enters standby (Slice 0 S5).
        if (HasS3() && SetSuspendState(false, false, false)) return true;
        SendMessageTimeout(HwndBroadcast, WmSysCommand, ScMonitorPower, MonitorOff, SmtoAbortIfHung, 2000, out _);
        return true;
    }

    /// <summary>SYSTEM_POWER_CAPABILITIES.SystemS3 (6th BOOLEAN).</summary>
    private static bool HasS3()
    {
        var caps = new byte[128];
        return GetPwrCapabilities(caps) && caps[5] != 0;
    }

    public bool Shutdown() => RunShutdown("/s /t 0");

    public bool Restart() => RunShutdown("/r /t 0");

    private static bool RunShutdown(string args)
    {
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            using var process = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });
            return process is not null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public string? GetClipboardText()
    {
        if (!OpenClipboardWithRetry()) throw new IOException("The clipboard is busy.");
        try
        {
            var handle = GetClipboardData(CfUnicodeText);
            if (handle == IntPtr.Zero) return null;
            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(pointer); }
            finally { GlobalUnlock(handle); }
        }
        finally
        {
            CloseClipboard();
        }
    }

    public bool SetClipboardText(string text)
    {
        if (!OpenClipboardWithRetry()) return false;
        try
        {
            EmptyClipboard();
            var bytes = (text.Length + 1) * 2;
            var memory = GlobalAlloc(GmemMoveable, (UIntPtr)bytes);
            if (memory == IntPtr.Zero) return false;
            var pointer = GlobalLock(memory);
            if (pointer == IntPtr.Zero) { GlobalFree(memory); return false; }
            try
            {
                Marshal.Copy(text.ToCharArray(), 0, pointer, text.Length);
                Marshal.WriteInt16(pointer, text.Length * 2, 0);
            }
            finally
            {
                GlobalUnlock(memory);
            }
            if (SetClipboardData(CfUnicodeText, memory) == IntPtr.Zero) { GlobalFree(memory); return false; }
            return true; // the system owns the memory now
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>Another app may hold the clipboard for a moment.</summary>
    private static bool OpenClipboardWithRetry()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero)) return true;
            Thread.Sleep(50);
        }
        return false;
    }

    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private static readonly IntPtr HwndBroadcast = new(0xffff);
    private const uint WmSysCommand = 0x0112;
    private static readonly IntPtr ScMonitorPower = new(0xF170);
    private static readonly IntPtr MonitorOff = new(2);
    private const uint SmtoAbortIfHung = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool GetPwrCapabilities([Out] byte[] capabilities);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr owner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr memory);
}
