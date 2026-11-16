namespace Connector.Core.Allowlist;

/// <summary>Decides whether a running process is an allowed app. Fails closed on anything ambiguous.</summary>
public static class AppMatcher
{
    public static AllowedApp? Match(IEnumerable<AllowedApp> allowed, AppIdentity running) =>
        allowed.FirstOrDefault(a => Matches(a.Identity, running));

    /// <summary>
    /// Packaged: same Package Family Name (install path is irrelevant — it changes on every update).
    /// Unpackaged + signed: same exe path and same verified publisher.
    /// Unpackaged + unsigned: same exe path and same SHA-256 (a changed binary must be re-confirmed).
    /// </summary>
    public static bool Matches(AppIdentity allowed, AppIdentity running)
    {
        if (allowed.Kind != running.Kind) return false;
        if (allowed.Kind == AppKind.Packaged)
        {
            return allowed.PackageFamilyName is { Length: > 0 } pfn
                && string.Equals(pfn, running.PackageFamilyName, StringComparison.OrdinalIgnoreCase);
        }
        if (!SamePath(allowed.ExePath, running.ExePath)) return false;
        if (allowed.Publisher is { Length: > 0 } publisher)
        {
            return string.Equals(publisher, running.Publisher, StringComparison.Ordinal);
        }
        return allowed.ExeSha256 is { Length: > 0 } hash
            && string.Equals(hash, running.ExeSha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Same app for de-duplication purposes (ignores volatile details like the unsigned hash).</summary>
    public static bool SameIdentity(AppIdentity a, AppIdentity b) =>
        a.Kind == b.Kind && (a.Kind == AppKind.Packaged
            ? string.Equals(a.PackageFamilyName, b.PackageFamilyName, StringComparison.OrdinalIgnoreCase)
            : SamePath(a.ExePath, b.ExePath));

    private static bool SamePath(string? a, string? b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)
        && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
