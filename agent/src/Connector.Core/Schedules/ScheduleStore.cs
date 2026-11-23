using System.Globalization;
using System.Text.Json;
using Connector.Core.Auth;
using Connector.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Connector.Core.Schedules;

/// <summary>Schedules in SQLite (SPEC › schedules). <see cref="Changed"/> fires after every change, so the phone stays in sync.</summary>
public sealed class ScheduleStore(Database database)
{
    public event Action? Changed;

    public IReadOnlyList<Schedule> All()
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, label, trigger, action, enabled, created, next_run, last_run, last_result, runs, wake, retry, retry_from, skip_until FROM schedules ORDER BY created;";
        using var r = cmd.ExecuteReader();
        var list = new List<Schedule>();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    public Schedule? Find(string id) => All().FirstOrDefault(s => s.Id == id);

    public int Count() => All().Count;

    /// <summary>The schedules that run before or after <paramref name="id"/>.</summary>
    public IReadOnlyList<Schedule> ChainedTo(string id) => All().Where(s => s.Trigger.Chained && s.Trigger.ScheduleId == id).ToList();

    public Schedule Add(string label, ScheduleTrigger trigger, ScheduleAction action, DateTimeOffset created, DateTimeOffset? nextRun,
        bool wake = false, bool retry = false)
    {
        var schedule = new Schedule(Base64Url.NewToken(9), label, trigger, action, true, created, nextRun, null, null, 0, wake, retry);
        Exec("""
            INSERT INTO schedules (id, label, trigger, action, enabled, created, next_run, wake, retry)
            VALUES ($id, $label, $trigger, $action, 1, $created, $next, $wake, $retry);
            """,
            ("$id", schedule.Id), ("$label", label), ("$trigger", Json(trigger)), ("$action", Json(action)),
            ("$created", Iso(created)), ("$next", Date(nextRun)), ("$wake", wake ? 1 : 0), ("$retry", retry ? 1 : 0));
        return schedule;
    }

    /// <summary>A chained schedule's next run moved (or it now waits: null). Only a real change counts.</summary>
    public bool SetNext(string id, DateTimeOffset? next) =>
        Exec("UPDATE schedules SET next_run = $next, retry_from = NULL WHERE id = $id AND next_run IS NOT $next;", ("$id", id), ("$next", Date(next)));

    /// <summary>Skips runs until <paramref name="until"/> (null stops skipping) and sets the next run.</summary>
    public bool Skip(string id, DateTimeOffset? until, DateTimeOffset? next) =>
        Exec("UPDATE schedules SET skip_until = $until, next_run = $next, retry_from = NULL WHERE id = $id;",
            ("$id", id), ("$until", Date(until)), ("$next", Date(next)));

    public bool SetOptions(string id, bool wake, bool retry) =>
        Exec("UPDATE schedules SET wake = $wake, retry = $retry, retry_from = CASE WHEN $retry = 1 THEN retry_from ELSE NULL END WHERE id = $id;",
            ("$id", id), ("$wake", wake ? 1 : 0), ("$retry", retry ? 1 : 0));

    /// <summary>Tries the occurrence that was due at <paramref name="occurrence"/> again at <paramref name="at"/>.</summary>
    public bool RetryAt(string id, DateTimeOffset at, DateTimeOffset occurrence) =>
        Exec("UPDATE schedules SET next_run = $at, retry_from = $from, enabled = 1 WHERE id = $id;",
            ("$id", id), ("$at", Iso(at)), ("$from", Iso(occurrence)));

    /// <summary>
    /// Records a run (or a skip / miss) and sets when it fires next; null ends it — unless it <paramref name="waits"/>
    /// for another schedule. <paramref name="retryFrom"/>: retrying that occurrence.
    /// </summary>
    public void Record(string id, DateTimeOffset at, string result, DateTimeOffset? next, bool counted, DateTimeOffset? retryFrom = null, bool waits = false) =>
        Exec("""
            UPDATE schedules SET last_run = $at, last_result = $result, next_run = $next, retry_from = $from,
                enabled = CASE WHEN $next IS NULL AND $waits = 0 THEN 0 ELSE enabled END, runs = runs + $n
            WHERE id = $id;
            """,
            ("$id", id), ("$at", Iso(at)), ("$result", result), ("$next", next is { } n ? Iso(n) : DBNull.Value), ("$n", counted ? 1 : 0),
            ("$from", retryFrom is { } f ? Iso(f) : DBNull.Value), ("$waits", waits ? 1 : 0));

    /// <summary>A workflow run that a schedule started has ended: its result replaces "running".</summary>
    public bool Finish(string id, string result) =>
        Exec("UPDATE schedules SET last_result = $result WHERE id = $id;", ("$id", id), ("$result", result));

    /// <summary>Runs live in memory, so ones still "running" when Connector last stopped never finished.</summary>
    public int EndInterruptedRuns() =>
        ExecCount("UPDATE schedules SET last_result = 'stopped: Connector restarted' WHERE last_result = 'running';");

    public bool Pause(string id) => Exec("UPDATE schedules SET enabled = 0 WHERE id = $id AND enabled = 1;", ("$id", id));

    public bool Resume(string id, DateTimeOffset? nextRun) =>
        Exec("UPDATE schedules SET enabled = 1, next_run = $next, retry_from = NULL, skip_until = NULL WHERE id = $id;", ("$id", id), ("$next", Date(nextRun)));

    public int PauseAll() => ExecCount("UPDATE schedules SET enabled = 0 WHERE enabled = 1;");

    public bool Delete(string id) => Exec("DELETE FROM schedules WHERE id = $id;", ("$id", id));

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

    private static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static object Date(DateTimeOffset? value) => value is { } v ? Iso(v) : DBNull.Value;

    private static Schedule Read(SqliteDataReader r)
    {
        DateTimeOffset? Date(int i) => r.IsDBNull(i) ? null : DateTimeOffset.Parse(r.GetString(i), CultureInfo.InvariantCulture);
        return new Schedule(
            r.GetString(0), r.GetString(1),
            JsonSerializer.Deserialize<ScheduleTrigger>(r.GetString(2), JsonSerializerOptions.Web)!,
            JsonSerializer.Deserialize<ScheduleAction>(r.GetString(3), JsonSerializerOptions.Web)!,
            r.GetInt64(4) == 1, Date(5)!.Value, Date(6), Date(7), r.IsDBNull(8) ? null : r.GetString(8), r.GetInt32(9),
            r.GetInt64(10) == 1, r.GetInt64(11) == 1, Date(12), Date(13));
    }

    private bool Exec(string sql, params (string Name, object Value)[] args) => ExecCount(sql, args) > 0;

    private int ExecCount(string sql, params (string Name, object Value)[] args)
    {
        int count;
        using (var c = database.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = sql;
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            count = cmd.ExecuteNonQuery();
        }
        if (count > 0) Changed?.Invoke();
        return count;
    }
}
