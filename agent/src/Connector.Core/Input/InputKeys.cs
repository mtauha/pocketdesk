namespace Connector.Core.Input;

/// <summary>
/// The keys the phone may press by name (SPEC › input). Anything not listed here, other than one printable
/// character, is ignored — the phone can't send arbitrary virtual-key codes.
/// </summary>
public static class InputKeys
{
    public const ushort Shift = 0x10;
    public const ushort Control = 0x11;
    public const ushort Alt = 0x12;
    public const ushort Win = 0x5B;
    public const ushort Enter = 0x0D;
    public const ushort Tab = 0x09;

    private static readonly Dictionary<string, ushort> Named = new(StringComparer.Ordinal)
    {
        ["Enter"] = Enter,
        ["Escape"] = 0x1B,
        ["Tab"] = Tab,
        ["Backspace"] = 0x08,
        ["Delete"] = 0x2E,
        ["Insert"] = 0x2D,
        ["Space"] = 0x20,
        ["ArrowLeft"] = 0x25,
        ["ArrowUp"] = 0x26,
        ["ArrowRight"] = 0x27,
        ["ArrowDown"] = 0x28,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["Win"] = Win,
        ["ContextMenu"] = 0x5D,
        ["PrintScreen"] = 0x2C,
        ["VolumeMute"] = 0xAD,
        ["VolumeDown"] = 0xAE,
        ["VolumeUp"] = 0xAF,
        ["MediaNext"] = 0xB0,
        ["MediaPrevious"] = 0xB1,
        ["MediaPlayPause"] = 0xB3,
        ["F1"] = 0x70, ["F2"] = 0x71, ["F3"] = 0x72, ["F4"] = 0x73, ["F5"] = 0x74, ["F6"] = 0x75,
        ["F7"] = 0x76, ["F8"] = 0x77, ["F9"] = 0x78, ["F10"] = 0x79, ["F11"] = 0x7A, ["F12"] = 0x7B,
    };

    private static readonly Dictionary<string, ushort> Modifiers = new(StringComparer.Ordinal)
    {
        ["ctrl"] = Control,
        ["alt"] = Alt,
        ["shift"] = Shift,
        ["win"] = Win,
    };

    /// <summary>Every key name the phone (and a workflow) may use.</summary>
    public static IEnumerable<string> NamedKeys => Named.Keys;

    public static bool TryNamed(string name, out ushort vk) => Named.TryGetValue(name, out vk);

    public static bool TryModifier(string name, out ushort vk) => Modifiers.TryGetValue(name, out vk);

    /// <summary>Keys that need the extended-key flag so Windows doesn't read them as their numeric-keypad twins.</summary>
    public static bool IsExtended(ushort vk) => vk is
        >= 0x21 and <= 0x28 // PageUp, PageDown, End, Home, arrows
        or 0x2C or 0x2D or 0x2E // PrintScreen, Insert, Delete
        or 0x5B or 0x5C or 0x5D // Win, Win, ContextMenu
        or >= 0xAD and <= 0xB3; // volume and media
}
