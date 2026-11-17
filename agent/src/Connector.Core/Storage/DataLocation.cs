using Connector.Core.Files;
using Microsoft.Data.Sqlite;

namespace Connector.Core.Storage;

/// <summary>
/// Startup checks on the data folder (passkeys, sessions, allowlist, audit).
///
/// Why: a program started from inside a packaged (MSIX) app — e.g. a terminal or "Run" button in the Claude desktop
/// app — gets Windows' package file redirection: its writes under %LocalAppData% go to a private copy in
/// <c>Packages\&lt;app&gt;\LocalCache\Local\…</c>. For SQLite that splits one database in two: the main file comes
/// from the private copy while the existing write-ahead log stays in the real folder. Passkeys registered in one
/// world are missing in the other ("Face ID stops working after a restart"), and the mix corrupts the database.
/// Found 2026-11-17.
/// </summary>
public static class DataLocation
{
    /// <summary>
    /// Returns the folder Windows really writes to, if that isn't <paramref name="dataDirectory"/> — or null when all
    /// is well. Compares a probe file's final path with the folder's own final path, so a folder that is a junction
    /// or symlink on purpose still passes.
    /// </summary>
    public static string? RedirectedTo(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        using var folder = PathGuard.OpenDirectory(dataDirectory);
        var folderFinal = folder is null ? null : PathGuard.FinalPath(folder);
        if (folderFinal is null) return null; // can't tell; don't block startup

        var probe = Path.Combine(dataDirectory, $".location-probe-{Environment.ProcessId}");
        try
        {
            string? fileFinal;
            using (var handle = File.OpenHandle(probe, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fileFinal = PathGuard.FinalPath(handle);
            }
            var actual = fileFinal is null ? null : Path.GetDirectoryName(fileFinal);
            return actual is not null && !string.Equals(Trim(actual), Trim(folderFinal), StringComparison.OrdinalIgnoreCase) ? actual : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            try { File.Delete(probe); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>SQLite's quick integrity check. Returns null when healthy, else what SQLite reported.</summary>
    public static string? DatabaseProblem(string databasePath)
    {
        if (!File.Exists(databasePath)) return null;
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA quick_check;";
            var result = Convert.ToString(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            return result == "ok" ? null : result;
        }
        catch (SqliteException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Renames the database and its WAL/SHM files to <c>connector.db.damaged-&lt;time&gt;…</c> so a fresh one can be
    /// created. Never deletes. Returns the new name of the main file.
    /// </summary>
    public static string SetAside(string databasePath, DateTimeOffset now)
    {
        SqliteConnection.ClearAllPools();
        var stamp = now.ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var target = $"{databasePath}.damaged-{stamp}";
        foreach (var suffix in new[] { "-wal", "-shm", "" })
        {
            var from = databasePath + suffix;
            if (File.Exists(from)) File.Move(from, target + suffix);
        }
        return target;
    }

    private static string Trim(string path) => path.TrimEnd('\\', '/');
}
