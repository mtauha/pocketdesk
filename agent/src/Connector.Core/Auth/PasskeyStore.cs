using System.Globalization;
using Connector.Core.Storage;

namespace Connector.Core.Auth;

public sealed record StoredPasskey(string CredentialId, byte[] PublicKey, byte[] UserHandle, uint SignCount, string? Device, DateTimeOffset Created);

/// <summary>The paired phone's passkey. v0.1 allows exactly one; registering a new one replaces it (SPEC › auth › Pairing).</summary>
public sealed class PasskeyStore(Database database, TimeProvider time)
{
    public bool HasAny()
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM passkeys);";
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }

    public StoredPasskey? Find(string credentialId)
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT credential_id, public_key, user_handle, sign_count, device, created FROM passkeys WHERE credential_id = $id;";
        cmd.Parameters.AddWithValue("$id", credentialId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public IReadOnlyList<StoredPasskey> All()
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT credential_id, public_key, user_handle, sign_count, device, created FROM passkeys;";
        using var r = cmd.ExecuteReader();
        var list = new List<StoredPasskey>();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    /// <summary>Stores the new passkey and removes every other one, in one transaction.</summary>
    public void ReplaceAll(StoredPasskey passkey)
    {
        using var c = database.Open();
        using var tx = c.BeginTransaction();
        using (var del = c.CreateCommand()) { del.Transaction = tx; del.CommandText = "DELETE FROM passkeys;"; del.ExecuteNonQuery(); }
        using (var ins = c.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO passkeys (credential_id, public_key, user_handle, sign_count, device, created)
                VALUES ($id, $pk, $uh, $count, $device, $created);
                """;
            ins.Parameters.AddWithValue("$id", passkey.CredentialId);
            ins.Parameters.AddWithValue("$pk", passkey.PublicKey);
            ins.Parameters.AddWithValue("$uh", passkey.UserHandle);
            ins.Parameters.AddWithValue("$count", (long)passkey.SignCount);
            ins.Parameters.AddWithValue("$device", (object?)passkey.Device ?? DBNull.Value);
            ins.Parameters.AddWithValue("$created", passkey.Created.ToString("O", CultureInfo.InvariantCulture));
            ins.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void RecordUse(string credentialId, uint signCount)
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE passkeys SET sign_count = $count, last_used = $now WHERE credential_id = $id;";
        cmd.Parameters.AddWithValue("$count", (long)signCount);
        cmd.Parameters.AddWithValue("$now", time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$id", credentialId);
        cmd.ExecuteNonQuery();
    }

    public int DeleteAll()
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM passkeys;";
        return cmd.ExecuteNonQuery();
    }

    private static StoredPasskey Read(Microsoft.Data.Sqlite.SqliteDataReader r) => new(
        r.GetString(0), (byte[])r.GetValue(1), (byte[])r.GetValue(2), (uint)r.GetInt64(3),
        r.IsDBNull(4) ? null : r.GetString(4), DateTimeOffset.Parse(r.GetString(5), CultureInfo.InvariantCulture));
}
