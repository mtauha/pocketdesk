using Connector.Core.Hosting;

namespace Connector.Core.Tests.Hosting;

public class RemoteAccessStateTests
{
    [Fact]
    public void Starts_enabled_and_raises_event_only_on_change()
    {
        var state = new RemoteAccessState();
        var events = new List<bool>();
        state.PausedChanged += events.Add;

        Assert.False(state.IsPaused);
        state.SetPaused(true);
        state.SetPaused(true);
        state.SetPaused(false);

        Assert.Equal([true, false], events);
        Assert.False(state.IsPaused);
    }
}
