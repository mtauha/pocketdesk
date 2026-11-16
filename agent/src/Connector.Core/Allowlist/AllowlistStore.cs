using System.Globalization;
using Connector.Core.Auth;
using Connector.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Connector.Core.Allowlist;

/// <summary>
/// Deny-by-default registry of what the phone may see (SPEC › allowlist). Only ever edited from the laptop's settings
/// window through the in-process bridge — no HTTP endpoint writes here.
/// </summary>
public sealed class AllowlistStore(Database database, SettingsStore settings, TimeProvider time)
{
    public event Action? Changed;

    // ---- apps ----------------------------------------------------------------------------------------------

    public IReadOnlyList<AllowedApp> Apps()
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, kind, package_family, aumid, exe_path, publisher, exe_sha256, title_pattern, sensitive, created
            FROM allowed_apps ORDER BY name COLLATE NOCASE;
            """;
        using var r = cmd.ExecuteReader();
        var list = new List<AllowedApp>();
        while (r.Read()) list.Add(ReadApp(r));
        return list;
    }

    public AllowedApp? App(string id) => Apps().FirstOrDefault(a => a.Id == id);

    /// <summary>Adds an app, or returns the existing entry when the same identity is already allowed.</summary>
    public AllowedApp AddApp(AppIdentity identity, string? name = null, bool sensitive = false, string? titlePattern = null)
    {
        if (Apps().FirstOrDefault(a => AppMatcher.SameIdentity(a.Identity, identity)) is { } existing) return existing;
        var app = new AllowedApp(Base64Url.NewToken(9), name ?? identity.DisplayName, identity, titlePattern, sensitive, time.GetUtcNow());
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO allowed_apps (id, name, kind, package_family, aumid, exe_path, publisher, exe_sha256, title_pattern, sensitive, created)
            VALUES ($id, $name, $kind, $pfn, $aumid, $exe, $pub, $sha, $title, $sensitive, $created);
            """;
        cmd.Parameters.AddWithValue("$id", app.Id);
        cmd.Parameters.AddWithValue("$name", app.Name);
        cmd.Parameters.AddWithValue("$kind", identity.Kind == AppKind.Packaged ? "packaged" : "unpackaged");
        cmd.Parameters.AddWithValue("$pfn", (object?)identity.PackageFamilyName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$aumid", (object?)identity.Aumid ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$exe", identity.ExePath);
        cmd.Parameters.AddWithValue("$pub", (object?)identity.Publisher ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sha", (object?)identity.ExeSha256 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$title", (object?)titlePattern ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sensitive", sensitive ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", app.Created.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        Changed?.Invoke();
        return app;
    }

    public bool SetSensitive(string id, bool sensitive) => Exec("UPDATE allowed_apps SET sensitive = $v WHERE id = $id;", ("$v", sensitive ? 1 : 0), ("$id", id));

    public bool RenameApp(string id, string name) =>
        !string.IsNullOrWhiteSpace(name) && Exec("UPDATE allowed_apps SET name = $v WHERE id = $id;", ("$v", name.Trim()), ("$id", id));

    public bool RemoveApp(string id) => Exec("DELETE FROM allowed_apps WHERE id = $id;", ("$id", id));

    // ---- folders -------------------------------------------------------------------------------------------

    public IReadOnlyList<AllowedFolder> Folders()
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, path, mode, created FROM allowed_folders ORDER BY path COLLATE NOCASE;";
        using var r = cmd.ExecuteReader();
        var list = new List<AllowedFolder>();
        while (r.Read())
        {
            list.Add(new AllowedFolder(r.GetString(0), r.GetString(1), r.GetString(2) == "read-write" ? FolderMode.ReadWrite : FolderMode.Read,
                DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture)));
        }
        return list;
    }

    /// <summary>Adds a folder (canonical full path, must exist). Re-adding the same path returns the existing entry.</summary>
    public AllowedFolder AddFolder(string path, FolderMode mode = FolderMode.Read)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("Network and device paths can't be allowed.", nameof(path));
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException(full);
        if (Folders().FirstOrDefault(f => string.Equals(f.Path, full, StringComparison.OrdinalIgnoreCase)) is { } existing) return existing;
        var folder = new AllowedFolder(Base64Url.NewToken(9), full, mode, time.GetUtcNow());
        Exec("INSERT INTO allowed_folders (id, path, mode, created) VALUES ($id, $path, $mode, $created);",
            ("$id", folder.Id), ("$path", folder.Path), ("$mode", Wire(mode)), ("$created", folder.Created.ToString("O", CultureInfo.InvariantCulture)));
        return folder;
    }

    public bool SetFolderMode(string id, FolderMode mode) => Exec("UPDATE allowed_folders SET mode = $m WHERE id = $id;", ("$m", Wire(mode)), ("$id", id));

    public bool RemoveFolder(string id) => Exec("DELETE FROM allowed_folders WHERE id = $id;", ("$id", id));

    // ---- capabilities ---------------------------------------------------------------------------------------

    public IReadOnlyDictionary<Capability, bool> Capabilities() =>
        Enum.GetValues<Capability>().ToDictionary(c => c, IsAllowed);

    public bool IsAllowed(Capability capability) => settings.Get(Key(capability)) == "1";

    public void SetCapability(Capability capability, bool allowed)
    {
        settings.Set(Key(capability), allowed ? "1" : "0");
        Changed?.Invoke();
    }

    // ---- helpers -------------------------------------------------------------------------------------------

    public static string Wire(FolderMode mode) => mode == FolderMode.ReadWrite ? "read-write" : "read";

    private static string Key(Capability c) => "cap." + CapabilityNames.Wire(c);

    private bool Exec(string sql, params (string Name, object Value)[] args)
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        var changed = cmd.ExecuteNonQuery() > 0;
        if (changed) Changed?.Invoke();
        return changed;
    }

    private static AllowedApp ReadApp(SqliteDataReader r)
    {
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        var identity = new AppIdentity(
            r.GetString(2) == "packaged" ? AppKind.Packaged : AppKind.Unpackaged,
            r.GetString(1), S(5) ?? "", S(3), S(4), S(6), S(7));
        return new AllowedApp(r.GetString(0), r.GetString(1), identity, S(8), r.GetInt64(9) == 1,
            DateTimeOffset.Parse(r.GetString(10), CultureInfo.InvariantCulture));
    }
}
