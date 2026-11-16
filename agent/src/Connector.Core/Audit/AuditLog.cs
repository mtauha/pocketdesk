using System.Globalization;
using Connector.Core.Storage;

namespace Connector.Core.Audit;

public sealed record AuditEntry(
    DateTimeOffset Timestamp,
    string Action,
    string? Target,
    string Result,
    string? SessionId = null,
    string? TailscaleLogin = null,
    string? TailscaleNode = null);

/// <summary>Append-only record of remote activity (SPEC `agent-host` › Audit log). Retained 30 days.</summary>
public sealed class AuditLog(Database database, TimeProvider time)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    public void Write(string action, string? target, string result,
        string? sessionId = null, string? tailscaleLogin = null, string? tailscaleNode = null)
    {
        using var connection = database.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO audit_log (ts, action, target, result, session_id, tailscale_login, tailscale_node)
            VALUES ($ts, $action, $target, $result, $session, $login, $node);
            """;
        cmd.Parameters.AddWithValue("$ts", time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$action", action);
        cmd.Parameters.AddWithValue("$target", (object?)target ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$result", result);
        cmd.Parameters.AddWithValue("$session", (object?)sessionId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$login", (object?)tailscaleLogin ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$node", (object?)tailscaleNode ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AuditEntry> Recent(int limit = 100)
    {
        using var connection = database.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT ts, action, target, result, session_id, tailscale_login, tailscale_node
            FROM audit_log ORDER BY id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        var entries = new List<AuditEntry>();
        while (reader.Read())
        {
            entries.Add(new AuditEntry(
                DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }
        return entries;
    }

    /// <summary>Deletes entries older than <see cref="Retention"/>. Returns rows removed.</summary>
    public int Prune()
    {
        using var connection = database.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM audit_log WHERE ts < $cutoff;";
        cmd.Parameters.AddWithValue("$cutoff", (time.GetUtcNow() - Retention).ToString("O", CultureInfo.InvariantCulture));
        return cmd.ExecuteNonQuery();
    }
}
