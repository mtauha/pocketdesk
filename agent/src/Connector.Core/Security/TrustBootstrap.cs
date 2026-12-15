using System.Globalization;
using System.Text.Json;

namespace Connector.Core.Security;

/// <summary>
/// Derives the <see cref="TrustIdentity"/> from `tailscale status --json`.
/// Host = this node's MagicDNS name. Owner = this node's account, unless the node is tagged
/// (SPEC plans `tag:connector`; a tagged node's "user" is `tagged-devices`), in which case the owner is the
/// single account that owns the untagged phone peer(s) (iOS or Android). Anything ambiguous returns null ⇒ the user must confirm.
/// </summary>
public static class TrustBootstrap
{
    private const string TaggedDevicesLogin = "tagged-devices";

    public static TrustIdentity? FromStatusJson(string? statusJson)
    {
        if (string.IsNullOrWhiteSpace(statusJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(statusJson);
            var root = doc.RootElement;
            if (Str(root, "BackendState") != "Running" || !root.TryGetProperty("Self", out var self)) return null;

            var host = Str(self, "DNSName")?.TrimEnd('.');
            if (string.IsNullOrWhiteSpace(host) || !host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)) return null;

            var owner = LoginOf(root, self);
            if (owner is null || owner == TaggedDevicesLogin)
            {
                owner = SinglePhoneOwner(root);
            }
            return owner is null ? null : new TrustIdentity(host.ToLowerInvariant(), owner);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static string? SinglePhoneOwner(JsonElement root)
    {
        if (!root.TryGetProperty("Peer", out var peers) || peers.ValueKind != JsonValueKind.Object) return null;
        var owners = new HashSet<string>(StringComparer.Ordinal);
        foreach (var peer in peers.EnumerateObject())
        {
            if (!IsPhone(Str(peer.Value, "OS"))) continue;
            if (peer.Value.TryGetProperty("Tags", out var tags) && tags.ValueKind == JsonValueKind.Array && tags.GetArrayLength() > 0) continue;
            if (LoginOf(root, peer.Value) is { } login && login != TaggedDevicesLogin) owners.Add(login);
        }
        return owners.Count == 1 ? owners.First() : null;
    }

    /// <summary>Tailscale's OS name for a phone: "iOS" or "android".</summary>
    public static bool IsPhone(string? os) =>
        string.Equals(os, "iOS", StringComparison.OrdinalIgnoreCase) || string.Equals(os, "android", StringComparison.OrdinalIgnoreCase);

    private static string? LoginOf(JsonElement root, JsonElement node)
    {
        if (!node.TryGetProperty("UserID", out var id)) return null;
        var key = id.ValueKind == JsonValueKind.Number ? id.GetInt64().ToString(CultureInfo.InvariantCulture) : id.GetString();
        return key is not null && root.TryGetProperty("User", out var users) && users.TryGetProperty(key, out var user)
            ? Str(user, "LoginName")
            : null;
    }

    private static string? Str(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
