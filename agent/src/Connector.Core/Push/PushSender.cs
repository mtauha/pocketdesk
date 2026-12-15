using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Connector.Core.Audit;
using Connector.Core.Security;

namespace Connector.Core.Push;

/// <summary>Posts one encrypted message. Swapped for a fake in tests, so they never touch the network.</summary>
public interface IPushTransport
{
    Task<HttpStatusCode> PostAsync(HttpRequestMessage request, CancellationToken ct);
}

public sealed class HttpPushTransport : IPushTransport, IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = PushSender.Timeout };

    public async Task<HttpStatusCode> PostAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await _http.SendAsync(request, ct);
        return response.StatusCode;
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// Sends a declarative Web Push notification to the phone through its push service (SPEC › schedule-reminders): Apple
/// for an iPhone, which shows it itself (iOS 18.4+); Google or Mozilla for Android, where the service worker shows it
/// (web/public/push-sw.js, amendment r14). The laptop's only "call" to the phone, and it goes via the push service,
/// never over the tailnet. Best effort: one try, no retries.
/// </summary>
public sealed class PushSender(PushStore store, IPushTransport transport, TrustSettings trust, AuditLog audit, TimeProvider time)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>A reminder that arrives after the run is worse than none.</summary>
    public const int TtlSeconds = 60;

    /// <summary>Sends a notification. Returns the outcome written to the audit log.</summary>
    public async Task<string> SendAsync(string title, string body, string path, CancellationToken ct = default)
    {
        if (store.Subscription is not { } sub || PushStore.Invalid(sub) is not null) return "skipped: not subscribed";
        if (trust.Current is not { } identity) return "skipped: setup incomplete";

        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            web_push = 8030, // declarative: iOS shows it without running any page code; Android's service worker reads it
            notification = new { title, body, navigate = identity.Origin + path, silent = false },
        });
        var (publicKey, privateKey) = store.VapidKeys();
        var endpoint = new Uri(sub.Endpoint);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(WebPushCrypto.Encrypt(payload, sub.Keys.P256dh, sub.Keys.Auth)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("Authorization",
            WebPushCrypto.VapidAuthorization(endpoint, identity.Origin, time.GetUtcNow().AddHours(1), publicKey, privateKey));
        request.Headers.Add("TTL", TtlSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add("Urgency", "high");

        string result;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            var status = await transport.PostAsync(request, timeout.Token);
            if (status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                // The push service says the subscription is gone (the phone turned it off or removed the app).
                if (store.Subscription?.Endpoint == sub.Endpoint) store.Delete();
                audit.Write("push.expired", null, $"status {(int)status}");
                result = "failed: subscription expired";
            }
            else
            {
                result = (int)status is >= 200 and < 300 ? "sent" : $"failed: status {(int)status}";
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            result = "failed: " + (ex is OperationCanceledException ? "timeout" : ex.GetType().Name);
        }
        audit.Write("push.send", title, result);
        return result;
    }
}
