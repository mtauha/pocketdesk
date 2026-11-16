namespace Connector.Core.Hosting;

/// <summary>Whether remote access is currently accepted. Toggled from the tray ("Pause remote access").</summary>
public sealed class RemoteAccessState
{
    private int _paused;

    public bool IsPaused => Volatile.Read(ref _paused) == 1;

    public event Action<bool>? PausedChanged;

    public void SetPaused(bool paused)
    {
        var next = paused ? 1 : 0;
        if (Interlocked.Exchange(ref _paused, next) != next)
        {
            PausedChanged?.Invoke(paused);
        }
    }
}
