using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Connector.Core.Auth;

namespace Connector.Core.Push;

/// <summary>
/// Web Push message encryption (RFC 8291, <c>aes128gcm</c> from RFC 8188) and VAPID signing (RFC 8292), with .NET
/// built-ins only (SPEC › schedule-reminders). The push service (Apple, Google or Mozilla) sees the endpoint, size and timing, never the text.
/// </summary>
public static class WebPushCrypto
{
    private const int RecordSize = 4096;

    /// <summary>A new P-256 key pair: uncompressed public point (65 bytes) and private scalar (32 bytes), base64url.</summary>
    public static (string PublicKey, string PrivateKey) NewVapidKeys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = key.ExportParameters(includePrivateParameters: true);
        return (Base64Url.Encode(Uncompressed(p.Q)), Base64Url.Encode(p.D!));
    }

    /// <summary>Encrypts <paramref name="plaintext"/> for one subscription (a single record).</summary>
    public static byte[] Encrypt(byte[] plaintext, string p256dh, string auth) =>
        Encrypt(plaintext, Base64Url.Decode(p256dh), Base64Url.Decode(auth), senderPrivateKey: null, salt: null);

    /// <summary>Tests pass a fixed sender key and salt to check against the RFC 8291 example.</summary>
    internal static byte[] Encrypt(byte[] plaintext, byte[] uaPublic, byte[] authSecret, byte[]? senderPrivateKey, byte[]? salt)
    {
        if (uaPublic.Length != 65 || uaPublic[0] != 0x04) throw new ArgumentException("p256dh must be an uncompressed P-256 point.");
        if (authSecret.Length != 16) throw new ArgumentException("auth must be 16 bytes.");
        if (plaintext.Length > RecordSize - 17 - 86) throw new ArgumentException("Payload too large for one record.");
        salt ??= RandomNumberGenerator.GetBytes(16);

        using var sender = senderPrivateKey is null
            ? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256)
            : ECDiffieHellman.Create(PrivateParameters(senderPrivateKey));
        var asPublic = Uncompressed(sender.ExportParameters(false).Q);

        using var receiver = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = Point(uaPublic) });
        var ecdhSecret = sender.DeriveRawSecretAgreement(receiver.PublicKey);

        // IKM = HKDF(auth, ecdh, "WebPush: info\0" || ua_public || as_public, 32)
        var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), uaPublic, asPublic);
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, ecdhSecret, 32, authSecret, keyInfo);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));

        var padded = Concat(plaintext, [0x02]); // last-record delimiter, no padding
        var cipher = new byte[padded.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(cek, 16)) gcm.Encrypt(nonce, padded, cipher, tag);

        var header = new byte[16 + 4 + 1 + asPublic.Length];
        salt.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), RecordSize);
        header[20] = (byte)asPublic.Length;
        asPublic.CopyTo(header, 21);
        return Concat(header, cipher, tag);
    }

    /// <summary>The <c>Authorization</c> header value: <c>vapid t=&lt;ES256 JWT&gt;, k=&lt;public key&gt;</c>.</summary>
    public static string VapidAuthorization(Uri endpoint, string subject, DateTimeOffset expires, string publicKey, string privateKey)
    {
        var header = Base64Url.Encode(Encoding.UTF8.GetBytes("""{"typ":"JWT","alg":"ES256"}"""));
        var claims = Base64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = endpoint.GetLeftPart(UriPartial.Authority),
            ["exp"] = expires.ToUnixTimeSeconds(),
            ["sub"] = subject,
        }));
        using var key = ECDsa.Create(PrivateParameters(Base64Url.Decode(privateKey)));
        var signature = key.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256); // IEEE P1363 (r||s), as JWS wants
        return $"vapid t={header}.{claims}.{Base64Url.Encode(signature)}, k={publicKey}";
    }

    private static ECParameters PrivateParameters(byte[] d)
    {
        using var key = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = d });
        return key.ExportParameters(true); // fills in Q
    }

    internal static ECPoint Point(byte[] uncompressed) => new() { X = uncompressed[1..33], Y = uncompressed[33..65] };

    internal static byte[] Uncompressed(ECPoint q) => Concat([0x04], q.X!, q.Y!);

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var at = 0;
        foreach (var p in parts) { p.CopyTo(result, at); at += p.Length; }
        return result;
    }
}
