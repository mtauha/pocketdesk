using Connector.Core.Storage;

namespace Connector.Core.Tests.Storage;

public class DatabaseTests
{
    [Fact]
    public void Migrate_brings_schema_to_latest_version()
    {
        using var dir = new TempDir();
        var db = new Database(dir.File("test.db"));

        db.Migrate();

        using var connection = db.Open();
        Assert.Equal(Database.SchemaVersion, Database.GetUserVersion(connection));
    }

    [Fact]
    public void Migrate_is_idempotent()
    {
        using var dir = new TempDir();
        var db = new Database(dir.File("test.db"));

        db.Migrate();
        db.Migrate();

        using var connection = db.Open();
        Assert.Equal(Database.SchemaVersion, Database.GetUserVersion(connection));
    }

    [Fact]
    public void Creates_missing_directory()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "nested", "deeper", "test.db");

        new Database(path).Migrate();

        Assert.True(File.Exists(path));
    }
}
