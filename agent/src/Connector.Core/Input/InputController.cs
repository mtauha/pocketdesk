using System.Text.Json;

namespace Connector.Core.Input;

public enum InputOutcome
{
    /// <summary>Turned into input and accepted by Windows.</summary>
    Sent,
    /// <summary>Valid, but Windows refused it (locked, or an elevated window has focus).</summary>
    Refused,
    /// <summary>Malformed, unknown or out of range — nothing was sent.</summary>
    Ignored,
}

/// <summary>
/// Turns the phone's input messages into <see cref="InputEvent"/>s (SPEC › input › Messages). Strict: anything it
/// doesn't recognise is ignored, numbers are clamped, and text is length-capped. Tracks held mouse buttons so
/// <see cref="ReleaseAll"/> can let go of them when the connection ends. Modifiers are never held across messages.
/// Not thread-safe: one controller per connection, fed by its receive loop.
/// </summary>
public sealed class InputController(IInputInjector injector)
{
    public const int MaxMove = 500;
    public const int MaxScroll = 1200;
    public const int MaxText = 500;

    private readonly HashSet<MouseButton> _held = [];

    public IReadOnlyCollection<MouseButton> HeldButtons => _held;

    public InputOutcome Handle(ReadOnlySpan<byte> utf8Json)
    {
        List<InputEvent>? events;
        try
        {
            using var doc = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions { MaxDepth = 4 });
            events = Translate(doc.RootElement);
        }
        catch (JsonException)
        {
            return InputOutcome.Ignored;
        }
        if (events is null) return InputOutcome.Ignored;
        if (events.Count == 0) return InputOutcome.Sent;
        if (!injector.Send(events)) return InputOutcome.Refused;
        foreach (var e in events)
        {
            if (e is PointerButton b)
            {
                if (b.Down) _held.Add(b.Button); else _held.Remove(b.Button);
            }
        }
        return InputOutcome.Sent;
    }

    /// <summary>Lets go of every held mouse button. Called whenever the connection ends.</summary>
    public void ReleaseAll()
    {
        if (_held.Count == 0) return;
        injector.Send(_held.Select(b => (InputEvent)new PointerButton(b, false)).ToList());
        _held.Clear();
    }

    private List<InputEvent>? Translate(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !TryString(message, "t", out var type)) return null;
        return type switch
        {
            "move" => Move(message),
            "button" => Button(message),
            "scroll" => Scroll(message),
            "text" => Text(message),
            "key" => Key(message),
            _ => null,
        };
    }

    private static List<InputEvent>? Move(JsonElement m)
    {
        if (!TryInt(m, "dx", MaxMove, out var dx) || !TryInt(m, "dy", MaxMove, out var dy)) return null;
        return dx == 0 && dy == 0 ? [] : [new PointerMove(dx, dy)];
    }

    private List<InputEvent>? Button(JsonElement m)
    {
        if (!TryString(m, "b", out var name) || !TryString(m, "a", out var action)) return null;
        MouseButton? button = name switch { "left" => MouseButton.Left, "right" => MouseButton.Right, "middle" => MouseButton.Middle, _ => null };
        if (button is not { } b) return null;
        return action switch
        {
            "down" => _held.Contains(b) ? [] : [new PointerButton(b, true)],
            "up" => _held.Contains(b) ? [new PointerButton(b, false)] : [],
            "click" => _held.Contains(b) ? [new PointerButton(b, false), new PointerButton(b, true), new PointerButton(b, false)] : [new PointerButton(b, true), new PointerButton(b, false)],
            _ => null,
        };
    }

    private static List<InputEvent>? Scroll(JsonElement m)
    {
        if (!TryInt(m, "dx", MaxScroll, out var dx) || !TryInt(m, "dy", MaxScroll, out var dy)) return null;
        var events = new List<InputEvent>(2);
        if (dy != 0) events.Add(new WheelTurn(dy, false));
        if (dx != 0) events.Add(new WheelTurn(dx, true));
        return events;
    }

    private static List<InputEvent>? Text(JsonElement m)
    {
        if (!TryString(m, "s", out var text) || text.Length > MaxText) return null;
        var events = new List<InputEvent>(text.Length * 2);
        foreach (var c in text)
        {
            switch (c)
            {
                case '\r':
                    break;
                case '\n':
                    events.Add(new VirtualKey(InputKeys.Enter, true));
                    events.Add(new VirtualKey(InputKeys.Enter, false));
                    break;
                case '\t':
                    events.Add(new VirtualKey(InputKeys.Tab, true));
                    events.Add(new VirtualKey(InputKeys.Tab, false));
                    break;
                default:
                    if (char.IsControl(c)) return null;
                    events.Add(new UnicodeUnit(c, true));
                    events.Add(new UnicodeUnit(c, false));
                    break;
            }
        }
        return events;
    }

    private List<InputEvent>? Key(JsonElement m)
    {
        if (!TryString(m, "k", out var name)) return null;

        var mods = new List<ushort>(4);
        if (m.TryGetProperty("mods", out var modList))
        {
            if (modList.ValueKind != JsonValueKind.Array || modList.GetArrayLength() > 4) return null;
            foreach (var item in modList.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !InputKeys.TryModifier(item.GetString()!, out var vk)) return null;
                if (!mods.Contains(vk)) mods.Add(vk);
            }
        }

        ushort key;
        if (InputKeys.TryNamed(name, out var named))
        {
            key = named;
        }
        else if (name.Length == 1 && !char.IsControl(name[0]) && !char.IsSurrogate(name[0]))
        {
            var c = name[0];
            if (mods.Count == 0) return [new UnicodeUnit(c, true), new UnicodeUnit(c, false)];
            if (!TryCharacterKey(c, mods, out key)) return null;
        }
        else
        {
            return null;
        }

        if (mods.Contains(key)) mods.Remove(key); // "Win" pressed with "win" held is just Win
        var events = new List<InputEvent>(mods.Count * 2 + 2);
        foreach (var vk in mods) events.Add(new VirtualKey(vk, true));
        events.Add(new VirtualKey(key, true));
        events.Add(new VirtualKey(key, false));
        for (var i = mods.Count - 1; i >= 0; i--) events.Add(new VirtualKey(mods[i], false));
        return events;
    }

    /// <summary>A character pressed with modifiers (e.g. Ctrl+C) needs its key, not its text. Letters and digits are layout-independent.</summary>
    private bool TryCharacterKey(char c, List<ushort> mods, out ushort key)
    {
        var upper = char.ToUpperInvariant(c);
        if (upper is >= 'A' and <= 'Z' or >= '0' and <= '9')
        {
            key = upper;
            return true;
        }
        var scan = injector.KeyFor(c);
        if (scan == -1)
        {
            key = 0;
            return false;
        }
        key = (ushort)(scan & 0xFF);
        if ((scan & 0x100) != 0 && !mods.Contains(InputKeys.Shift)) mods.Add(InputKeys.Shift); // e.g. Ctrl+? is Ctrl+Shift+/
        return true;
    }

    private static bool TryString(JsonElement m, string name, out string value)
    {
        if (m.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String)
        {
            value = p.GetString()!;
            return true;
        }
        value = "";
        return false;
    }

    private static bool TryInt(JsonElement m, string name, int limit, out int value)
    {
        value = 0;
        if (!m.TryGetProperty(name, out var p)) return true; // missing axis = 0
        if (p.ValueKind != JsonValueKind.Number || !p.TryGetDouble(out var d) || !double.IsFinite(d)) return false;
        value = (int)Math.Clamp(Math.Round(d), -limit, limit);
        return true;
    }
}
