using System.Collections.Concurrent;
using System.Text;
using Connector.Core.Input;

namespace Connector.Core.Tests.Input;

/// <summary>Records input instead of moving the real pointer or typing on the machine running the tests.</summary>
internal sealed class FakeInjector : IInputInjector
{
    public ConcurrentQueue<InputEvent> Sent { get; } = new();
    public bool Refuse { get; set; }
    public bool Elevated { get; set; }

    public bool Send(IReadOnlyList<InputEvent> events)
    {
        if (Refuse) return false;
        foreach (var e in events) Sent.Enqueue(e);
        return true;
    }

    public bool ForegroundIsElevated() => Elevated;

    public string? Title { get; set; } = "Notepad";
    public string? ForegroundTitle() => Title;

    /// <summary>US layout for the few punctuation keys the tests use.</summary>
    public short KeyFor(char c) => c switch { '/' => 0xBF, '?' => 0x1BF, _ => -1 };
}

public class InputControllerTests
{
    private static (InputController Controller, FakeInjector Injector) Create()
    {
        var injector = new FakeInjector();
        return (new InputController(injector), injector);
    }

    private static InputOutcome Handle(InputController c, string json) => c.Handle(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void Moves_are_relative_rounded_and_clamped()
    {
        var (c, inj) = Create();
        Assert.Equal(InputOutcome.Sent, Handle(c, """{"t":"move","dx":3.6,"dy":-2}"""));
        Assert.Equal(InputOutcome.Sent, Handle(c, """{"t":"move","dx":99999,"dy":-99999}"""));
        Assert.Equal([new PointerMove(4, -2), new PointerMove(500, -500)], inj.Sent.ToArray());
    }

    [Fact]
    public void A_zero_move_sends_nothing()
    {
        var (c, inj) = Create();
        Assert.Equal(InputOutcome.Sent, Handle(c, """{"t":"move","dx":0,"dy":0}"""));
        Assert.Empty(inj.Sent);
    }

    [Fact]
    public void Clicks_and_drags()
    {
        var (c, inj) = Create();
        Handle(c, """{"t":"button","b":"right","a":"click"}""");
        Handle(c, """{"t":"button","b":"left","a":"down"}""");
        Handle(c, """{"t":"button","b":"left","a":"down"}"""); // already held: nothing
        Assert.Equal([MouseButton.Left], c.HeldButtons);
        Handle(c, """{"t":"button","b":"left","a":"up"}""");
        Handle(c, """{"t":"button","b":"left","a":"up"}"""); // not held: nothing
        Assert.Empty(c.HeldButtons);
        Assert.Equal(
            [new PointerButton(MouseButton.Right, true), new PointerButton(MouseButton.Right, false),
             new PointerButton(MouseButton.Left, true), new PointerButton(MouseButton.Left, false)],
            inj.Sent.ToArray());
    }

    [Fact]
    public void Release_all_lets_go_of_held_buttons()
    {
        var (c, inj) = Create();
        Handle(c, """{"t":"button","b":"left","a":"down"}""");
        Handle(c, """{"t":"button","b":"middle","a":"down"}""");
        c.ReleaseAll();
        Assert.Empty(c.HeldButtons);
        Assert.Contains(new PointerButton(MouseButton.Left, false), inj.Sent);
        Assert.Contains(new PointerButton(MouseButton.Middle, false), inj.Sent);
    }

    [Fact]
    public void Scroll_is_vertical_then_horizontal_and_clamped()
    {
        var (c, inj) = Create();
        Handle(c, """{"t":"scroll","dy":5000,"dx":-30}""");
        Assert.Equal([new WheelTurn(1200, false), new WheelTurn(-30, true)], inj.Sent.ToArray());
    }

    [Fact]
    public void Text_is_typed_as_unicode_with_enter_and_tab_as_keys()
    {
        var (c, inj) = Create();
        Handle(c, "{\"t\":\"text\",\"s\":\"h\\u00e9\\r\\n\\t\"}");
        Assert.Equal(
            [new UnicodeUnit('h', true), new UnicodeUnit('h', false), new UnicodeUnit('é', true), new UnicodeUnit('é', false),
             new VirtualKey(InputKeys.Enter, true), new VirtualKey(InputKeys.Enter, false),
             new VirtualKey(InputKeys.Tab, true), new VirtualKey(InputKeys.Tab, false)],
            inj.Sent.ToArray());
    }

    [Fact]
    public void Text_over_the_limit_or_with_control_characters_is_ignored()
    {
        var (c, inj) = Create();
        Assert.Equal(InputOutcome.Ignored, Handle(c, $$"""{"t":"text","s":"{{new string('a', InputController.MaxText + 1)}}"}"""));
        Assert.Equal(InputOutcome.Ignored, Handle(c, "{\"t\":\"text\",\"s\":\"a\\u0003\"}"));
        Assert.Empty(inj.Sent);
    }

    [Fact]
    public void Named_keys_with_modifiers_press_and_release_in_order()
    {
        var (c, inj) = Create();
        Handle(c, """{"t":"key","k":"Tab","mods":["alt","shift"]}""");
        Assert.Equal(
            [new VirtualKey(InputKeys.Alt, true), new VirtualKey(InputKeys.Shift, true), new VirtualKey(InputKeys.Tab, true),
             new VirtualKey(InputKeys.Tab, false), new VirtualKey(InputKeys.Shift, false), new VirtualKey(InputKeys.Alt, false)],
            inj.Sent.ToArray());
    }

    [Fact]
    public void Ctrl_with_a_letter_uses_the_letter_key()
    {
        var (c, inj) = Create();
        Handle(c, """{"t":"key","k":"c","mods":["ctrl"]}""");
        Assert.Equal(
            [new VirtualKey(InputKeys.Control, true), new VirtualKey('C', true), new VirtualKey('C', false), new VirtualKey(InputKeys.Control, false)],
            inj.Sent.ToArray());
    }

    [Fact]
    public void Punctuation_that_needs_shift_adds_it()
    {
        var (c, inj) = Create();
        Handle(c, """{"t":"key","k":"?","mods":["ctrl"]}""");
        Assert.Equal(
            [new VirtualKey(InputKeys.Control, true), new VirtualKey(InputKeys.Shift, true), new VirtualKey(0xBF, true),
             new VirtualKey(0xBF, false), new VirtualKey(InputKeys.Shift, false), new VirtualKey(InputKeys.Control, false)],
            inj.Sent.ToArray());
    }

    [Fact]
    public void A_character_without_modifiers_is_typed()
    {
        var (c, inj) = Create();
        Handle(c, """{"t":"key","k":"ß"}""");
        Assert.Equal([new UnicodeUnit('ß', true), new UnicodeUnit('ß', false)], inj.Sent.ToArray());
    }

    [Fact]
    public void Win_alone_presses_win_once()
    {
        var (c, inj) = Create();
        Handle(c, """{"t":"key","k":"Win","mods":["win"]}""");
        Assert.Equal([new VirtualKey(InputKeys.Win, true), new VirtualKey(InputKeys.Win, false)], inj.Sent.ToArray());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"t":"format-disk"}""")]
    [InlineData("""{"t":"move","dx":"1"}""")]
    [InlineData("""{"t":"button","b":"thumb","a":"click"}""")]
    [InlineData("""{"t":"button","b":"left","a":"hold"}""")]
    [InlineData("""{"t":"key","k":"0x2E"}""")]
    [InlineData("""{"t":"key","k":"Delete","mods":["hyper"]}""")]
    [InlineData("""{"t":"key","k":"Delete","mods":"ctrl"}""")]
    [InlineData("""{"t":"key","k":"€","mods":["ctrl"]}""")]
    [InlineData("""{"t":"key","k":"\n"}""")]
    public void Anything_unrecognised_is_ignored(string json)
    {
        var (c, inj) = Create();
        Assert.Equal(InputOutcome.Ignored, Handle(c, json));
        Assert.Empty(inj.Sent);
    }

    [Fact]
    public void Refused_input_is_reported_and_buttons_are_not_marked_held()
    {
        var (c, inj) = Create();
        inj.Refuse = true;
        Assert.Equal(InputOutcome.Refused, Handle(c, """{"t":"button","b":"left","a":"down"}"""));
        Assert.Empty(c.HeldButtons);
    }

    [Theory]
    [InlineData(0x25, true)]
    [InlineData(0x2E, true)]
    [InlineData(0x5B, true)]
    [InlineData(0xAF, true)]
    [InlineData(0x0D, false)]
    [InlineData(0x41, false)]
    public void Extended_keys(ushort vk, bool extended) => Assert.Equal(extended, InputKeys.IsExtended(vk));
}
