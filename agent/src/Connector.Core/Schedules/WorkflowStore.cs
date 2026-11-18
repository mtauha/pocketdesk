using System.Globalization;
using System.Text.Json;
using Connector.Core.Auth;
using Connector.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Connector.Core.Schedules;

/// <summary>The saved-workflow library in SQLite (SPEC › workflows). <see cref="Changed"/> fires after every change.</summary>
public sealed class WorkflowStore(Database database)
{
    public event Action? Changed;

    public IReadOnlyList<Workflow> All()
    {
        using var c = database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, name, steps, created, updated FROM workflows ORDER BY created;";
        using var r = cmd.ExecuteReader();
        var list = new List<Workflow>();
        while (r.Read())
        {
            list.Add(new Workflow(r.GetString(0), r.GetString(1),
                JsonSerializer.Deserialize<List<WorkflowStep>>(r.GetString(2), JsonSerializerOptions.Web)!,
                Date(r.GetString(3)), Date(r.GetString(4))));
        }
        return list;
    }

    public Workflow? Find(string id) => All().FirstOrDefault(w => w.Id == id);

    public Workflow Add(string name, IReadOnlyList<WorkflowStep> steps, DateTimeOffset now)
    {
        var w = new Workflow(Base64Url.NewToken(9), name, steps, now, now);
        Exec("INSERT INTO workflows (id, name, steps, created, updated) VALUES ($id, $name, $steps, $now, $now);",
            ("$id", w.Id), ("$name", name), ("$steps", Json(steps)), ("$now", Iso(now)));
        return w;
    }

    public bool Update(string id, string name, IReadOnlyList<WorkflowStep> steps, DateTimeOffset now) =>
        Exec("UPDATE workflows SET name = $name, steps = $steps, updated = $now WHERE id = $id;",
            ("$id", id), ("$name", name), ("$steps", Json(steps)), ("$now", Iso(now)));

    public bool Delete(string id) => Exec("DELETE FROM workflows WHERE id = $id;", ("$id", id));

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
    private static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Date(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    private bool Exec(string sql, params (string Name, object Value)[] args)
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
        return count > 0;
    }
}
