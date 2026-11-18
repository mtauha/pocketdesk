using System.Text;
using System.Text.Json;
using Connector.Core.Input;

namespace Connector.Core.Schedules;

/// <summary>
/// Scheduled keyboard and mouse (SPEC › schedules r5.1). Each action becomes the same messages the trackpad screen
/// sends, and runs through the same <see cref="InputController"/> — so the key list, limits and parsing are identical,
/// and held buttons are always released.
/// </summary>
public static class InputScheduling
{
    /// <summary>The trackpad messages for an input action, in order.</summary>
    public static IReadOnlyList<string> Messages(ScheduleAction a)
    {
        var list = new List<string>();
        switch (a.Kind)
        {
            case "type":
                var text = a.Value ?? "";
                for (var i = 0; i < text.Length;)
                {
                    var end = Math.Min(i + InputController.MaxText, text.Length);
                    if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end--; // never split an emoji
                    list.Add(Json(new { t = "text", s = text[i..end] }));
                    i = end;
                }
                break;
            case "key":
                list.Add(Json(new { t = "key", k = a.Name, mods = a.Mods ?? [] }));
                break;
            case "click":
                for (var i = 0; i < (a.Action == "double" ? 2 : 1); i++) list.Add(Json(new { t = "button", b = a.Name, a = "click" }));
                break;
            case "scroll":
                var left = (a.Amount ?? 0) * 120;
                while (left > 0)
                {
                    var step = Math.Min(left, InputController.MaxScroll);
                    list.Add(Json(new { t = "scroll", dy = a.Action == "up" ? step : -step }));
                    left -= step;
                }
                break;
        }
        return list;
    }

    /// <summary>Would every message be accepted? Checked by parsing with the real keyboard layout, sending nothing.</summary>
    public static bool IsValid(ScheduleAction a, IInputInjector real)
    {
        var messages = Messages(a);
        var controller = new InputController(new DryRun(real));
        return messages.Count > 0 && messages.All(m => controller.Handle(Encoding.UTF8.GetBytes(m)) == InputOutcome.Sent);
    }

    /// <summary>Sends the input. Returns the result recorded on the schedule.</summary>
    public static string Run(ScheduleAction a, IInputInjector injector)
    {
        var controller = new InputController(injector);
        try
        {
            foreach (var m in Messages(a))
            {
                switch (controller.Handle(Encoding.UTF8.GetBytes(m)))
                {
                    case InputOutcome.Ignored: return "fail: not valid input";
                    case InputOutcome.Refused: return "fail: Windows refused the input";
                }
            }
            return "ok";
        }
        finally
        {
            controller.ReleaseAll();
        }
    }

    private static string Json(object message) => JsonSerializer.Serialize(message);

    /// <summary>Parses like the real thing (same keyboard layout) but sends nothing.</summary>
    private sealed class DryRun(IInputInjector real) : IInputInjector
    {
        public bool Send(IReadOnlyList<InputEvent> events) => true;
        public bool ForegroundIsElevated() => false;
        public string? ForegroundTitle() => null;
        public short KeyFor(char c) => real.KeyFor(c);
    }
}
