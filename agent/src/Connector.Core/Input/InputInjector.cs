using System.Runtime.InteropServices;

namespace Connector.Core.Input;

public enum MouseButton { Left, Right, Middle }

/// <summary>One low-level input event, as handed to <c>SendInput</c>.</summary>
public abstract record InputEvent;
public sealed record PointerMove(int Dx, int Dy) : InputEvent;
public sealed record PointerButton(MouseButton Button, bool Down) : InputEvent;
public sealed record WheelTurn(int Delta, bool Horizontal) : InputEvent;
public sealed record VirtualKey(ushort Vk, bool Down) : InputEvent;
public sealed record UnicodeUnit(char Unit, bool Down) : InputEvent;

/// <summary>
/// Puts input into the interactive desktop. Tests substitute a fake so they never move the real pointer or type.
/// </summary>
public interface IInputInjector
{
    /// <summary>Sends the events in order as one batch. False if Windows refused them (locked, or blocked by UIPI).</summary>
    bool Send(IReadOnlyList<InputEvent> events);

    /// <summary>True if the window in front probably runs elevated, so Windows (UIPI) will drop our input.</summary>
    bool ForegroundIsElevated();

    /// <summary>Title of the window in front — where typing lands — so the owner can tell when away from the laptop. Null if none.</summary>
    string? ForegroundTitle();

    /// <summary>The virtual key and shift state for a character on the current keyboard layout (<c>VkKeyScanW</c>), or -1.</summary>
    short KeyFor(char c);
}

/// <summary>Win32 <c>SendInput</c>. Works only on the interactive (Default) desktop — never the lock screen or UAC.</summary>
public sealed class Win32InputInjector : IInputInjector
{
    public bool Send(IReadOnlyList<InputEvent> events)
    {
        if (events.Count == 0) return true;
        var inputs = new INPUT[events.Count];
        for (var i = 0; i < events.Count; i++) inputs[i] = ToInput(events[i]);
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
    }

    public short KeyFor(char c) => VkKeyScanW(c);

    public string? ForegroundTitle()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        var buffer = new char[256];
        var length = GetWindowTextW(hwnd, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : null;
    }

    public bool ForegroundIsElevated()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return false;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return true; // a process we can't even query runs above us
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token)) return true; // elevated tokens refuse a medium-integrity caller
            try
            {
                var elevation = 0;
                return GetTokenInformation(token, TokenElevation, ref elevation, sizeof(int), out _) && elevation != 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static INPUT ToInput(InputEvent e) => e switch
    {
        PointerMove m => Mouse(m.Dx, m.Dy, 0, MouseEventfMove),
        PointerButton b => Mouse(0, 0, 0, (b.Button, b.Down) switch
        {
            (MouseButton.Left, true) => MouseEventfLeftDown,
            (MouseButton.Left, false) => MouseEventfLeftUp,
            (MouseButton.Right, true) => MouseEventfRightDown,
            (MouseButton.Right, false) => MouseEventfRightUp,
            (MouseButton.Middle, true) => MouseEventfMiddleDown,
            _ => MouseEventfMiddleUp,
        }),
        WheelTurn w => Mouse(0, 0, w.Delta, w.Horizontal ? MouseEventfHWheel : MouseEventfWheel),
        VirtualKey k => Keyboard(k.Vk, (ushort)MapVirtualKeyW(k.Vk, MapvkVkToVsc), (InputKeys.IsExtended(k.Vk) ? KeyeventfExtendedKey : 0) | (k.Down ? 0 : KeyeventfKeyUp)),
        UnicodeUnit u => Keyboard(0, u.Unit, KeyeventfUnicode | (u.Down ? 0 : KeyeventfKeyUp)),
        _ => throw new ArgumentOutOfRangeException(nameof(e)),
    };

    private static INPUT Mouse(int dx, int dy, int data, uint flags) => new()
    {
        type = InputMouse,
        u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = unchecked((uint)data), dwFlags = flags } },
    };

    private static INPUT Keyboard(ushort vk, ushort scan, uint flags) => new()
    {
        type = InputKeyboard,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } },
    };

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseEventfMove = 0x0001;
    private const uint MouseEventfLeftDown = 0x0002;
    private const uint MouseEventfLeftUp = 0x0004;
    private const uint MouseEventfRightDown = 0x0008;
    private const uint MouseEventfRightUp = 0x0010;
    private const uint MouseEventfMiddleDown = 0x0020;
    private const uint MouseEventfMiddleUp = 0x0040;
    private const uint MouseEventfWheel = 0x0800;
    private const uint MouseEventfHWheel = 0x1000;
    private const uint KeyeventfExtendedKey = 0x0001;
    private const uint KeyeventfKeyUp = 0x0002;
    private const uint KeyeventfUnicode = 0x0004;
    private const uint MapvkVkToVsc = 0;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevation = 20;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern short VkKeyScanW(char ch);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, [Out] char[] text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, ref int info, int length, out int returned);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
