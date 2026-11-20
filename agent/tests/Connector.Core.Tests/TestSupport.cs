using Microsoft.Data.Sqlite;

namespace Connector.Core.Tests;

/// <summary>A temporary data directory, deleted on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "connector-tests", Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Manually advanced clock.</summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>Records wake timers and hold-awake requests instead of making them.</summary>
internal sealed class FakeWakeHardware : Connector.Core.Power.IWakeHardware
{
    public List<DateTimeOffset?> WakeTimes { get; } = [];
    public bool Held { get; private set; }
    public Connector.Core.Power.WakePolicy Current { get; set; } = new("on", "off");

    public void WakeAt(DateTimeOffset? at) { lock (WakeTimes) WakeTimes.Add(at); }
    public void HoldAwake(bool hold) => Held = hold;
    public Connector.Core.Power.WakePolicy Policy() => Current;
}
