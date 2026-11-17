using System.Globalization;
using Connector.Core.Storage;

namespace Connector.Core.Auth;

public sealed record Session(string Id, string CredentialId, DateTimeOffset Created, DateTimeOffset LastActivity)
{
    public DateTimeOffset ExpiresAt => Min(LastActivity + SessionStore.IdleTimeout, Created + SessionStore.AbsoluteLifetime);

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}

/// <summary>
/// Sessions (SPEC › auth › Session): expire 10 minutes after the last user-initiated request, and 12 hours after
/// creation regardless. The cookie carries a random token; only its SHA-256 is stored.
/// </summary>
public sealed class SessionStore(Database database, TimeProvider time)
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan AbsoluteLifetime = TimeSpan.FromHours(12);

    /// <summary>Creates a session and returns it with the raw token to put in the cookie.</summary>
    public (Session Session, string Token) Create(string credentialId)
    {
        var now = time.GetUtcNow();
        var token = Base64Url.NewToken();
        var session = new Session(Base64Url.NewToken(16), credentialId, now, now);
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO sessions (id, token_hash, credential_id, created, last_activity)
            VALUES ($id, $hash, $cred, $now, $now);
            """;
        cmd.Parameters.AddWithValue("$id", session.Id);
        cmd.Parameters.AddWithValue("$hash", Base64Url.Sha256Hex(token));
        cmd.Parameters.AddWithValue("$cred", credentialId);
        cmd.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        return (session, token);
    }

    /// <summary>Returns the live session for a cookie token, or null if unknown, revoked or expired.</summary>
    public Session? Validate(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128) return null;
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, credential_id, created, last_activity FROM sessions WHERE token_hash = $hash AND revoked = 0;";
        cmd.Parameters.AddWithValue("$hash", Base64Url.Sha256Hex(token));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var session = new Session(r.GetString(0), r.GetString(1),
            DateTimeOffset.Parse(r.GetString(2), CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture));
        return time.GetUtcNow() < session.ExpiresAt ? session : null;
    }

    /// <summary>
    /// If the token belongs to a session that has lapsed (idle 10 min or 12 h cap) but was never ended, ends it and
    /// returns it with the reason — once, so the end is audited exactly once.
    /// </summary>
    public (Session Session, string Reason)? EndIfExpired(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128) return null;
        Session session;
        using (var c = database.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT id, credential_id, created, last_activity FROM sessions WHERE token_hash = $hash AND revoked = 0;";
            cmd.Parameters.AddWithValue("$hash", Base64Url.Sha256Hex(token));
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            session = new Session(r.GetString(0), r.GetString(1),
                DateTimeOffset.Parse(r.GetString(2), CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture));
        }
        if (time.GetUtcNow() < session.ExpiresAt) return null;
        if (Exec("UPDATE sessions SET revoked = 1 WHERE id = $id AND revoked = 0;", ("$id", session.Id)) == 0) return null;
        return (session, ReasonFor(session));
    }

    /// <summary>Ends every session that has lapsed but was never ended; each is returned (and so audited) once.</summary>
    public IReadOnlyList<(Session Session, string Reason)> EndAllExpired()
    {
        var lapsed = new List<Session>();
        using (var c = database.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT id, credential_id, created, last_activity FROM sessions WHERE revoked = 0;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var session = new Session(r.GetString(0), r.GetString(1),
                    DateTimeOffset.Parse(r.GetString(2), CultureInfo.InvariantCulture),
                    DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture));
                if (time.GetUtcNow() >= session.ExpiresAt) lapsed.Add(session);
            }
        }
        return lapsed
            .Where(s => Exec("UPDATE sessions SET revoked = 1 WHERE id = $id AND revoked = 0;", ("$id", s.Id)) == 1)
            .Select(s => (s, ReasonFor(s)))
            .ToList();
    }

    private static string ReasonFor(Session session) =>
        session.ExpiresAt == session.Created + AbsoluteLifetime ? "12 h limit" : "idle 10 min";

    /// <summary>Records user activity; the idle window restarts. Has no effect past the absolute cap.</summary>
    public Session Touch(Session session)
    {
        var now = time.GetUtcNow();
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE sessions SET last_activity = $now WHERE id = $id AND revoked = 0;";
        cmd.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$id", session.Id);
        cmd.ExecuteNonQuery();
        return session with { LastActivity = now };
    }

    public void Revoke(string sessionId) => Exec("UPDATE sessions SET revoked = 1 WHERE id = $id;", ("$id", sessionId));

    public int RevokeAll() => Exec("UPDATE sessions SET revoked = 1 WHERE revoked = 0;");

    public int CountActive()
    {
        var cutoffIdle = (time.GetUtcNow() - IdleTimeout).ToString("O", CultureInfo.InvariantCulture);
        var cutoffAbs = (time.GetUtcNow() - AbsoluteLifetime).ToString("O", CultureInfo.InvariantCulture);
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sessions WHERE revoked = 0 AND last_activity > $idle AND created > $abs;";
        cmd.Parameters.AddWithValue("$idle", cutoffIdle);
        cmd.Parameters.AddWithValue("$abs", cutoffAbs);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private int Exec(string sql, params (string Name, object Value)[] args)
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return cmd.ExecuteNonQuery();
    }
}
