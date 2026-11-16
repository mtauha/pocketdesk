using System.Text.Json;
using System.Text.Json.Serialization;

namespace Connector.Core.Settings;

/// <summary>Native UI the settings page can't do itself (file pickers, confirmations, the pairing window).</summary>
public interface IHostDialogs
{
    Task<string?> PickExecutableAsync();
    Task<string?> PickFolderAsync();
    bool Confirm(string title, string message);
    void ShowPairing();
}

public sealed class BridgeException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Minimal JSON-RPC between the settings page (WebView2) and the agent, entirely in-process — there is no admin HTTP
/// endpoint (SPEC › Network & trust layout). Request: {id, method, params}. Response: {id, result} | {id, error}.
/// </summary>
public sealed class SettingsBridge
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private readonly Dictionary<string, Func<JsonElement, Task<object?>>> _methods = new(StringComparer.Ordinal);

    public void Register(string method, Func<JsonElement, Task<object?>> handler) => _methods[method] = handler;

    public void Register(string method, Func<JsonElement, object?> handler) => _methods[method] = p => Task.FromResult(handler(p));

    public IReadOnlyCollection<string> Methods => _methods.Keys;

    public async Task<string> DispatchAsync(string requestJson)
    {
        JsonElement? id = null;
        try
        {
            using var doc = JsonDocument.Parse(requestJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new BridgeException("bad-request", "Request must be an object.");
            if (root.TryGetProperty("id", out var idEl)) id = idEl.Clone();
            var method = root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : "";
            if (!_methods.TryGetValue(method, out var handler)) throw new BridgeException("unknown-method", $"Unknown method '{method}'.");
            var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
            var result = await handler(parameters).ConfigureAwait(true);
            return JsonSerializer.Serialize(new { id, result }, Json);
        }
        catch (BridgeException ex)
        {
            return Error(id, ex.Code, ex.Message);
        }
        catch (JsonException)
        {
            return Error(id, "bad-request", "Malformed request.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return Error(id, "failed", ex.Message);
        }
    }

    private static string Error(JsonElement? id, string code, string message) =>
        JsonSerializer.Serialize(new { id, error = new { code, message } }, Json);

    // ---- parameter helpers for handlers ----

    public static string RequireString(JsonElement parameters, string name)
    {
        if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            && v.GetString() is { Length: > 0 } s)
        {
            return s;
        }
        throw new BridgeException("bad-params", $"Missing '{name}'.");
    }

    public static bool? OptionalBool(JsonElement parameters, string name) =>
        parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : null;

    public static bool RequireBool(JsonElement parameters, string name) =>
        OptionalBool(parameters, name) ?? throw new BridgeException("bad-params", $"Missing '{name}'.");

    public static int OptionalInt(JsonElement parameters, string name, int fallback) =>
        parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : fallback;
}
