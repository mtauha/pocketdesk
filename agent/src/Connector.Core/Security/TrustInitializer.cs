using Connector.Core.Audit;
using Connector.Core.Tailscale;

namespace Connector.Core.Security;

/// <summary>On first start, records the trust identity from Tailscale. Never overwrites an existing one (a change means re-pairing).</summary>
public static class TrustInitializer
{
    public static async Task<TrustIdentity?> EnsureAsync(TrustSettings trust, AuditLog audit, CancellationToken ct = default)
    {
        if (trust.Current is { } existing) return existing;
        var identity = TrustBootstrap.FromStatusJson(await TailscaleCli.StatusJsonAsync(ct).ConfigureAwait(false));
        if (identity is null)
        {
            audit.Write("trust.bootstrap", null, "unavailable");
            return null;
        }
        trust.Save(identity);
        audit.Write("trust.bootstrap", identity.PublicHost, "ok", tailscaleLogin: identity.OwnerLogin);
        return trust.Current;
    }
}
