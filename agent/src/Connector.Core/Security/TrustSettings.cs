using Connector.Core.Storage;

namespace Connector.Core.Security;

/// <summary>
/// Who and where the agent trusts: the laptop's Tailscale HTTPS name (the only valid Host/Origin) and the
/// Tailscale account that owns it (the only valid Tailscale-User-Login). Unset ⇒ the remote API fails closed.
/// </summary>
public sealed record TrustIdentity(string PublicHost, string OwnerLogin)
{
    public string Origin => $"https://{PublicHost}";
}

/// <summary>Persists <see cref="TrustIdentity"/> and caches it for the per-request guard.</summary>
public sealed class TrustSettings(SettingsStore store)
{
    private const string HostKey = "trust.public_host";
    private const string OwnerKey = "trust.owner_login";

    private readonly Lock _gate = new();
    private TrustIdentity? _cached;
    private bool _loaded;

    public TrustIdentity? Current
    {
        get
        {
            lock (_gate)
            {
                if (!_loaded)
                {
                    var host = store.Get(HostKey);
                    var owner = store.Get(OwnerKey);
                    _cached = host is null || owner is null ? null : new TrustIdentity(host, owner);
                    _loaded = true;
                }
                return _cached;
            }
        }
    }

    public void Save(TrustIdentity identity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity.PublicHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity.OwnerLogin);
        var normalized = identity with { PublicHost = identity.PublicHost.Trim().TrimEnd('.').ToLowerInvariant(), OwnerLogin = identity.OwnerLogin.Trim() };
        lock (_gate)
        {
            store.Set(HostKey, normalized.PublicHost);
            store.Set(OwnerKey, normalized.OwnerLogin);
            _cached = normalized;
            _loaded = true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            store.Remove(HostKey);
            store.Remove(OwnerKey);
            _cached = null;
            _loaded = true;
        }
    }
}
