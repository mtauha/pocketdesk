using System.Text.Json;
using Connector.Core.Storage;

namespace Connector.Core.Push;

public sealed record PushKeys(string P256dh, string Auth);
public sealed record PushSubscription(string Endpoint, PushKeys Keys);

/// <summary>
/// The VAPID key pair and the phone's one push subscription, kept in the agent database's settings table with the
/// other secrets (SPEC › schedule-reminders). Never logged.
/// </summary>
public sealed class PushStore(SettingsStore settings)
{
    private const string PublicKeyKey = "push.vapid_public";
    private const string PrivateKeyKey = "push.vapid_private";
    private const string SubscriptionKey = "push.subscription";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Lock _gate = new();

    /// <summary>
    /// Only these Web Push services are accepted, so a session can never point the agent at another host:
    /// Apple's (iPhone), Google's FCM (Chrome, Edge and Samsung Internet on Android) and Mozilla's (Firefox).
    /// </summary>
    public static readonly IReadOnlyList<string> AllowedHosts = ["web.push.apple.com", "fcm.googleapis.com", "updates.push.services.mozilla.com"];

    /// <summary>The VAPID key pair, created on first use.</summary>
    public (string PublicKey, string PrivateKey) VapidKeys()
    {
        lock (_gate)
        {
            if (settings.Get(PublicKeyKey) is { } pub && settings.Get(PrivateKeyKey) is { } priv) return (pub, priv);
            var keys = WebPushCrypto.NewVapidKeys();
            settings.Set(PrivateKeyKey, keys.PrivateKey);
            settings.Set(PublicKeyKey, keys.PublicKey);
            return keys;
        }
    }

    public PushSubscription? Subscription
    {
        get
        {
            var json = settings.Get(SubscriptionKey);
            if (json is null) return null;
            try { return JsonSerializer.Deserialize<PushSubscription>(json, Json); }
            catch (JsonException) { return null; }
        }
    }

    public void Save(PushSubscription subscription) => settings.Set(SubscriptionKey, JsonSerializer.Serialize(subscription, Json));

    /// <summary>Removes the subscription. True if there was one.</summary>
    public bool Delete()
    {
        var had = settings.Get(SubscriptionKey) is not null;
        settings.Remove(SubscriptionKey);
        return had;
    }

    /// <summary>An https endpoint on an allowed push service and keys of the right sizes, or null.</summary>
    public static string? Invalid(PushSubscription? s)
    {
        if (s?.Keys is null || string.IsNullOrEmpty(s.Endpoint)) return "bad-subscription";
        if (!Uri.TryCreate(s.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !AllowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase) || !uri.IsDefaultPort || uri.UserInfo.Length > 0
            || s.Endpoint.Length > 1024)
        {
            return "endpoint-not-allowed";
        }
        try
        {
            var p256dh = Auth.Base64Url.Decode(s.Keys.P256dh ?? "");
            var auth = Auth.Base64Url.Decode(s.Keys.Auth ?? "");
            if (p256dh.Length != 65 || p256dh[0] != 0x04 || auth.Length != 16) return "bad-subscription";
        }
        catch (FormatException)
        {
            return "bad-subscription";
        }
        return null;
    }
}
