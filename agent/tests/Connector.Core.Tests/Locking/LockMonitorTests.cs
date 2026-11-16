using Connector.Core.Locking;

namespace Connector.Core.Tests.Locking;

public class LockMonitorTests
{
    [Fact]
    public void Uses_probe_until_first_session_event()
    {
        var probeResult = true;
        var monitor = new LockMonitor(() => probeResult);

        Assert.True(monitor.IsLocked);
        probeResult = false;
        Assert.False(monitor.IsLocked);
    }

    [Fact]
    public void Session_events_override_probe()
    {
        var monitor = new LockMonitor(() => true);

        monitor.OnSessionUnlocked();
        Assert.False(monitor.IsLocked);

        monitor.OnSessionLocked();
        Assert.True(monitor.IsLocked);
    }

    [Fact]
    public void Changed_fires_only_on_transitions()
    {
        var monitor = new LockMonitor(() => false);
        var changes = new List<bool>();
        monitor.Changed += changes.Add;

        monitor.OnSessionLocked();
        monitor.OnSessionLocked();
        monitor.OnSessionUnlocked();

        Assert.Equal([true, false], changes);
    }
}
