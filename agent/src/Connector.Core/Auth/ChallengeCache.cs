using System.Collections.Concurrent;

namespace Connector.Core.Auth;

/// <summary>Server-side, single-use storage for WebAuthn options (and what they were issued for), keyed by challenge.</summary>
public sealed class ChallengeCache(TimeProvider time)
{
    private sealed record Entry(string Purpose, object Payload, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public void Put(byte[] challenge, string purpose, object payload, TimeSpan lifetime)
    {
        Sweep();
        _entries[Base64Url.Encode(challenge)] = new Entry(purpose, payload, time.GetUtcNow() + lifetime);
    }

    /// <summary>Removes and returns the payload if the challenge exists, matches the purpose and hasn't expired.</summary>
    public T? Take<T>(string challengeB64Url, string purpose) where T : class
    {
        if (!_entries.TryRemove(challengeB64Url, out var entry)) return null;
        return entry.Purpose == purpose && time.GetUtcNow() < entry.Expires ? entry.Payload as T : null;
    }

    private void Sweep()
    {
        var now = time.GetUtcNow();
        foreach (var (key, entry) in _entries)
        {
            if (entry.Expires <= now) _entries.TryRemove(key, out _);
        }
    }
}
