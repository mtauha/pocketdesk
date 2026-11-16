using Connector.Core.Audit;
using Connector.Core.Storage;

namespace Connector.Core.Tests.Audit;

public class AuditLogTests
{
    private static (AuditLog Log, ManualTimeProvider Clock, TempDir Dir) Create()
    {
        var dir = new TempDir();
        var db = new Database(dir.File("audit.db"));
        db.Migrate();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));
        return (new AuditLog(db, clock), clock, dir);
    }

    [Fact]
    public void Recent_returns_newest_first_with_all_fields()
    {
        var (log, clock, dir) = Create();
        using var _ = dir;

        log.Write("agent.start", null, "ok");
        clock.Advance(TimeSpan.FromSeconds(5));
        log.Write("windows.invoke", "Workfolio/Clock out", "ok", "s1", "owner@example", "my-phone");

        var entries = log.Recent();

        Assert.Equal(2, entries.Count);
        var latest = entries[0];
        Assert.Equal("windows.invoke", latest.Action);
        Assert.Equal("Workfolio/Clock out", latest.Target);
        Assert.Equal("s1", latest.SessionId);
        Assert.Equal("owner@example", latest.TailscaleLogin);
        Assert.Equal("my-phone", latest.TailscaleNode);
        Assert.Equal(clock.Now, latest.Timestamp);
        Assert.Null(entries[1].Target);
    }

    [Fact]
    public void Prune_removes_entries_older_than_30_days()
    {
        var (log, clock, dir) = Create();
        using var _ = dir;

        log.Write("old", null, "ok");
        clock.Advance(TimeSpan.FromDays(31));
        log.Write("new", null, "ok");

        var removed = log.Prune();

        Assert.Equal(1, removed);
        Assert.Equal("new", Assert.Single(log.Recent()).Action);
    }
}
