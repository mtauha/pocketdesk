using Connector.Core.Storage;

namespace Connector.Core.Tests.Storage;

public class DataLocationTests
{
    [Fact]
    public void A_normal_folder_is_not_redirected_and_the_probe_is_cleaned_up()
    {
        using var dir = new TempDir();
        var data = Path.Combine(dir.Path, "Connector");

        Assert.Null(DataLocation.RedirectedTo(data));
        Assert.Empty(Directory.GetFiles(data));
    }

    [Fact]
    public void A_healthy_or_missing_database_has_no_problem()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "connector.db");
        Assert.Null(DataLocation.DatabaseProblem(path));

        new Database(path).Migrate();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        Assert.Null(DataLocation.DatabaseProblem(path));
    }

    [Fact]
    public void A_damaged_database_is_reported()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "connector.db");
        new Database(path).Migrate();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        // Cut the file short, as the split between a redirected copy and the real write-ahead log did.
        using (var f = new FileStream(path, FileMode.Open)) f.SetLength(4096);

        Assert.NotNull(DataLocation.DatabaseProblem(path));
    }

    [Fact]
    public void Setting_aside_renames_every_file_and_deletes_nothing()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "connector.db");
        foreach (var suffix in new[] { "", "-wal", "-shm" }) File.WriteAllText(path + suffix, suffix);

        var moved = DataLocation.SetAside(path, new DateTimeOffset(2026, 11, 17, 22, 30, 0, TimeSpan.Zero));

        Assert.False(File.Exists(path));
        Assert.Equal("-wal", File.ReadAllText(moved + "-wal"));
        Assert.Equal(3, Directory.GetFiles(dir.Path, "connector.db.damaged-*").Length);
    }
}
