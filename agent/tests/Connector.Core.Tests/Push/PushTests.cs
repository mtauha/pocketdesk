using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Power;
using Connector.Core.Push;
using Connector.Core.Schedules;
using Connector.Core.Tests.Machine;
using Connector.Core.Machine;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests.Push;

/// <summary>Records what would have gone to Apple. Nothing in the tests touches the network.</summary>
internal sealed class FakePushTransport : IPushTransport
{
    public ConcurrentQueue<(Uri Uri, Dictionary<string, string> Headers, byte[] Body)> Sent { get; } = new();
    public HttpStatusCode Reply { get; set; } = HttpStatusCode.Created;

    public async Task<HttpStatusCode> PostAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = request.Headers.Concat(request.Content!.Headers).ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        Sent.Enqueue((request.RequestUri!, headers, await request.Content.ReadAsByteArrayAsync(ct)));
        return Reply;
    }
}

/// <summary>The phone's side of a subscription: its key pair and auth secret, able to decrypt what the agent sends.</summary>
internal sealed class FakeBrowser : IDisposable
{
    public ECDiffieHellman Key { get; } = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    public byte[] Auth { get; } = RandomNumberGenerator.GetBytes(16);
    public byte[] Public => WebPushCrypto.Uncompressed(Key.ExportParameters(false).Q);

    public PushSubscription Subscription(string endpoint = "https://web.push.apple.com/QGuQyavXutnMH") =>
        new(endpoint, new PushKeys(Base64Url.Encode(Public), Base64Url.Encode(Auth)));

    public JsonElement DecryptJson(byte[] body) => JsonDocument.Parse(PushTests.Decrypt(body, Key, Auth)).RootElement.Clone();

    public void Dispose() => Key.Dispose();
}

public class PushTests
{
    /// <summary>RFC 8291 decryption, written independently of the agent's encryption.</summary>
    internal static byte[] Decrypt(byte[] body, ECDiffieHellman ua, byte[] auth)
    {
        var salt = body[..16];
        var idLength = body[20];
        var asPublic = body[21..(21 + idLength)];
        var cipher = body[(21 + idLength)..];
        var uaPublic = WebPushCrypto.Uncompressed(ua.ExportParameters(false).Q);

        using var sender = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = WebPushCrypto.Point(asPublic) });
        var ecdh = ua.DeriveRawSecretAgreement(sender.PublicKey);
        var prkKey = HMACSHA256.HashData(auth, ecdh);
        var ikm = HMACSHA256.HashData(prkKey, (byte[])[.. Encoding.ASCII.GetBytes("WebPush: info\0"), .. uaPublic, .. asPublic, 0x01]);
        var prk = HMACSHA256.HashData(salt, ikm);
        var cek = HMACSHA256.HashData(prk, (byte[])[.. Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"), 0x01])[..16];
        var nonce = HMACSHA256.HashData(prk, (byte[])[.. Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"), 0x01])[..12];

        var plain = new byte[cipher.Length - 16];
        using (var gcm = new AesGcm(cek, 16)) gcm.Decrypt(nonce, cipher[..^16], cipher[^16..], plain);
        Assert.Equal(0x02, plain[^1]); // last-record delimiter
        return plain[..^1];
    }

    [Fact]
    public void A_message_decrypts_with_the_phones_key()
    {
        using var phone = new FakeBrowser();
        var sub = phone.Subscription();
        var body = WebPushCrypto.Encrypt(Encoding.UTF8.GetBytes("""{"hello":"phone"}"""), sub.Keys.P256dh, sub.Keys.Auth);
        Assert.Equal("phone", phone.DecryptJson(body).GetProperty("hello").GetString());
    }

    [Fact]
    public void Matches_the_RFC_8291_example()
    {
        // RFC 8291 Appendix A.
        var body = WebPushCrypto.Encrypt(
            Encoding.ASCII.GetBytes("When I grow up, I want to be a watermelon"),
            Base64Url.Decode("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"),
            Base64Url.Decode("BTBZMqHH6r4Tts7J_aSIgg"),
            senderPrivateKey: Base64Url.Decode("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
            salt: Base64Url.Decode("DGv6ra1nlYgDCS1FRnbzlw"));
        Assert.Equal(
            "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            Base64Url.Encode(body));
    }

    [Fact]
    public void The_vapid_token_verifies_with_the_public_key()
    {
        var (pub, priv) = WebPushCrypto.NewVapidKeys();
        var header = WebPushCrypto.VapidAuthorization(new Uri("https://web.push.apple.com/abc"), "https://laptop.example", DateTimeOffset.UnixEpoch.AddSeconds(2000), pub, priv);

        Assert.StartsWith("vapid t=", header);
        Assert.EndsWith(", k=" + pub, header);
        var jwt = header["vapid t=".Length..header.IndexOf(',')].Split('.');
        var claims = JsonDocument.Parse(Base64Url.Decode(jwt[1])).RootElement;
        Assert.Equal("https://web.push.apple.com", claims.GetProperty("aud").GetString());
        Assert.Equal(2000, claims.GetProperty("exp").GetInt64());

        using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = WebPushCrypto.Point(Base64Url.Decode(pub)) });
        Assert.True(key.VerifyData(Encoding.ASCII.GetBytes(jwt[0] + "." + jwt[1]), Base64Url.Decode(jwt[2]), HashAlgorithmName.SHA256));
    }

    [Theory]
    [InlineData("https://web.push.apple.com/abc", null)]
    [InlineData("https://evil.example/abc", "endpoint-not-allowed")]
    [InlineData("http://web.push.apple.com/abc", "endpoint-not-allowed")]
    [InlineData("https://web.push.apple.com:8443/abc", "endpoint-not-allowed")]
    [InlineData("https://web.push.apple.com.evil.example/abc", "endpoint-not-allowed")]
    [InlineData("https://user@web.push.apple.com/abc", "endpoint-not-allowed")]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", null)]
    [InlineData("https://FCM.googleapis.com/fcm/send/abc", null)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", null)]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc", "endpoint-not-allowed")]
    [InlineData("https://fcm.googleapis.com.evil.example/abc", "endpoint-not-allowed")]
    [InlineData("https://evil.googleapis.com/abc", "endpoint-not-allowed")]
    [InlineData("https://push.example/abc", "endpoint-not-allowed")]
    public void Only_known_push_services_are_accepted(string endpoint, string? error)
    {
        using var phone = new FakeBrowser();
        Assert.Equal(error, PushStore.Invalid(phone.Subscription(endpoint)));
    }

    [Fact]
    public void Keys_of_the_wrong_size_are_refused()
    {
        Assert.Equal("bad-subscription", PushStore.Invalid(new PushSubscription("https://web.push.apple.com/a", new PushKeys("AAAA", "AAAA"))));
        Assert.Equal("bad-subscription", PushStore.Invalid(new PushSubscription("https://web.push.apple.com/a", null!)));
    }
}

public class ScheduleReminderTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly ScheduleAction Lock = new("system", Name: "lock");

    private sealed record Setup(TestAgent Agent, ManualTimeProvider Time, FakePushTransport Apple, FakeBrowser Phone) : IAsyncDisposable
    {
        public ScheduleStore Store => Agent.Service<ScheduleStore>();
        public Task Check() => Agent.Service<ScheduleReminders>().Check(Time.GetUtcNow());
        public ValueTask DisposeAsync() { Phone.Dispose(); return Agent.DisposeAsync(); }
    }

    private static async Task<Setup> StartAsync(bool reminders = true, bool subscribed = true)
    {
        ScheduleRunner.Zone = TimeZoneInfo.Utc;
        var time = new ManualTimeProvider(Noon);
        var apple = new FakePushTransport();
        var agent = await TestAgent.StartAsync(time: time, configureServices: s =>
        {
            s.AddSingleton<IPushTransport>(apple);
            s.AddSingleton<ISystemActions>(new FakeSystemActions());
            s.AddSingleton<IPowerRequest>(new FakePowerRequest());
        });
        var allowlist = agent.Service<AllowlistStore>();
        allowlist.SetCapability(Capability.Schedules, true);
        allowlist.SetCapability(Capability.Lock, true);
        allowlist.SetCapability(Capability.ScheduleReminders, reminders);
        var phone = new FakeBrowser();
        if (subscribed) agent.Service<PushStore>().Save(phone.Subscription());
        return new Setup(agent, time, apple, phone);
    }

    private static Schedule Add(Setup s, ScheduleTrigger trigger, string label = "Lock the laptop") =>
        s.Store.Add(label, trigger, Lock, s.Time.GetUtcNow(), ScheduleClock.First(trigger, s.Time.GetUtcNow(), TimeZoneInfo.Utc));

    [Fact]
    public async Task Sends_once_about_15_seconds_before_the_run()
    {
        await using var s = await StartAsync();
        Add(s, new ScheduleTrigger("delay", Seconds: 60));

        s.Time.Advance(TimeSpan.FromSeconds(44)); // 16 s left
        await s.Check();
        Assert.Empty(s.Apple.Sent);

        s.Time.Advance(TimeSpan.FromSeconds(1)); // 15 s left
        await s.Check();
        s.Time.Advance(TimeSpan.FromSeconds(1));
        await s.Check();

        var (uri, headers, body) = Assert.Single(s.Apple.Sent);
        Assert.Equal("https://web.push.apple.com/QGuQyavXutnMH", uri.ToString());
        Assert.Equal("aes128gcm", headers["Content-Encoding"]);
        Assert.Equal("60", headers["TTL"]);
        Assert.Equal("high", headers["Urgency"]);
        Assert.StartsWith("vapid t=", headers["Authorization"]);

        var message = s.Phone.DecryptJson(body);
        Assert.Equal(8030, message.GetProperty("web_push").GetInt32());
        var n = message.GetProperty("notification");
        Assert.Equal("Lock the laptop", n.GetProperty("title").GetString());
        Assert.Equal("Runs at 12:01:00", n.GetProperty("body").GetString());
        Assert.Equal(TestAgent.Origin + "/system/schedules", n.GetProperty("navigate").GetString());
        Assert.Equal(["body", "navigate", "silent", "title"], n.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)); // nothing else

        Assert.Contains(s.Agent.Service<AuditLog>().Recent(), e => e.Action == "push.send" && e.Result == "sent");
    }

    [Fact]
    public async Task Each_daily_occurrence_gets_its_own_reminder()
    {
        await using var s = await StartAsync();
        Add(s, new ScheduleTrigger("at", Time: "12:01:00", Daily: true));
        s.Time.Advance(TimeSpan.FromSeconds(50));
        await s.Check();
        s.Time.Advance(TimeSpan.FromSeconds(10));
        s.Agent.Service<ScheduleRunner>().RunDue();
        s.Time.Advance(TimeSpan.FromDays(1) - TimeSpan.FromSeconds(10));
        await s.Check();
        Assert.Equal(2, s.Apple.Sent.Count);
    }

    [Fact]
    public async Task No_reminder_when_the_run_is_under_5_seconds_away()
    {
        await using var s = await StartAsync();
        Add(s, new ScheduleTrigger("delay", Seconds: 4));
        await s.Check();
        Assert.Empty(s.Apple.Sent);
    }

    [Fact]
    public async Task Fast_repeating_schedules_get_no_reminders()
    {
        await using var s = await StartAsync();
        Add(s, new ScheduleTrigger("every", Seconds: 299));
        Add(s, new ScheduleTrigger("every", Seconds: 300), "Slow");
        s.Time.Advance(TimeSpan.FromSeconds(290));
        await s.Check();
        Assert.Equal("Slow", s.Phone.DecryptJson(Assert.Single(s.Apple.Sent).Body).GetProperty("notification").GetProperty("title").GetString());
    }

    [Fact]
    public async Task Nothing_is_sent_for_a_run_that_would_be_skipped()
    {
        await using var s = await StartAsync();
        var paused = Add(s, new ScheduleTrigger("delay", Seconds: 20), "Paused");
        s.Store.Pause(paused.Id);
        Add(s, new ScheduleTrigger("delay", Seconds: 20), "Remote paused");
        s.Agent.Service<RemoteAccessState>().SetPaused(true);
        await s.Check();
        s.Agent.Service<RemoteAccessState>().SetPaused(false);

        s.Agent.Service<AllowlistStore>().SetCapability(Capability.Lock, false); // its permission is gone
        Add(s, new ScheduleTrigger("delay", Seconds: 20), "Not allowed");
        s.Time.Advance(TimeSpan.FromSeconds(6));
        await s.Check();
        Assert.Empty(s.Apple.Sent);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Nothing_is_sent_when_reminders_are_off_or_the_phone_is_not_subscribed(bool reminders, bool subscribed)
    {
        await using var s = await StartAsync(reminders, subscribed);
        Add(s, new ScheduleTrigger("delay", Seconds: 10));
        await s.Check();
        Assert.Empty(s.Apple.Sent);
    }

    [Fact]
    public async Task Apple_saying_gone_deletes_the_subscription()
    {
        await using var s = await StartAsync();
        s.Apple.Reply = HttpStatusCode.Gone;
        Add(s, new ScheduleTrigger("delay", Seconds: 10));
        await s.Check();
        Assert.Null(s.Agent.Service<PushStore>().Subscription);
        Assert.Contains(s.Agent.Service<AuditLog>().Recent(), e => e.Action == "push.expired");
    }

    [Fact]
    public async Task A_failed_send_is_not_retried()
    {
        await using var s = await StartAsync();
        s.Apple.Reply = HttpStatusCode.InternalServerError;
        Add(s, new ScheduleTrigger("delay", Seconds: 10));
        await s.Check();
        s.Time.Advance(TimeSpan.FromSeconds(1));
        await s.Check();
        Assert.Single(s.Apple.Sent);
        Assert.NotNull(s.Agent.Service<PushStore>().Subscription);
        Assert.Contains(s.Agent.Service<AuditLog>().Recent(), e => e.Action == "push.send" && e.Result == "failed: status 500");
    }

    // ---- API ----------------------------------------------------------------------------------------------

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private static string SubscribeJson(PushSubscription sub) =>
        JsonSerializer.Serialize(new { endpoint = sub.Endpoint, expirationTime = (object?)null, keys = new { p256dh = sub.Keys.P256dh, auth = sub.Keys.Auth } });

    [Theory]
    [InlineData("GET", "/api/push")]
    [InlineData("POST", "/api/push/subscribe")]
    [InlineData("POST", "/api/push/unsubscribe")]
    public async Task Everything_is_404_while_reminders_are_off(string method, string path)
    {
        await using var s = await StartAsync(reminders: false, subscribed: false);
        using var response = await s.Agent.SendAsync(TestAgent.Remote(new HttpMethod(method), path, session: s.Agent.SignInDirect(),
            origin: method == "GET" ? null : TestAgent.Origin, content: method == "GET" ? null : Body(SubscribeJson(s.Phone.Subscription()))));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_phone_subscribes_and_unsubscribes()
    {
        await using var s = await StartAsync(subscribed: false);
        var session = s.Agent.SignInDirect();

        using (var r = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/push", origin: null, session: session)))
        {
            var state = JsonDocument.Parse(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
            Assert.Equal(s.Agent.Service<PushStore>().VapidKeys().PublicKey, state.GetProperty("publicKey").GetString());
            Assert.False(state.GetProperty("subscribed").GetBoolean());
        }

        using (var r = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/push/subscribe", session: session, content: Body(SubscribeJson(s.Phone.Subscription())))))
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(s.Phone.Subscription(), s.Agent.Service<PushStore>().Subscription);

        using (var r = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/push/unsubscribe", session: session, content: Body("{}"))))
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Null(s.Agent.Service<PushStore>().Subscription);
        Assert.Contains(s.Agent.Service<AuditLog>().Recent(), e => e.Action == "push.unsubscribe");
    }

    [Fact]
    public async Task A_non_apple_endpoint_is_refused()
    {
        await using var s = await StartAsync(subscribed: false);
        using var r = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/push/subscribe", session: s.Agent.SignInDirect(),
            content: Body(SubscribeJson(s.Phone.Subscription("https://attacker.example/hook")))));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Null(s.Agent.Service<PushStore>().Subscription);
    }

    [Fact]
    public async Task The_vapid_keys_are_kept_and_never_logged()
    {
        await using var s = await StartAsync();
        var keys = s.Agent.Service<PushStore>().VapidKeys();
        Assert.Equal(keys, s.Agent.Service<PushStore>().VapidKeys());
        Add(s, new ScheduleTrigger("delay", Seconds: 10));
        await s.Check();
        Assert.DoesNotContain(s.Agent.Service<AuditLog>().Recent(), e => $"{e.Target} {e.Result}".Contains(keys.PrivateKey) || $"{e.Target} {e.Result}".Contains("web.push.apple.com"));
    }
}
