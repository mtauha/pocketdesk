namespace Connector.Core.Locking;

/// <summary>
/// Tracks whether the Windows session is locked. Session lock/unlock notifications (WTS) are authoritative;
/// until the first one arrives (e.g. the agent started while already locked) the input-desktop probe is used.
/// Spike finding: LogonUI.exe presence is unreliable on this machine, so it is never used.
/// </summary>
public sealed class LockMonitor(Func<bool> probe)
{
    private readonly Lock _gate = new();
    private bool? _fromEvents;

    public event Action<bool>? Changed;

    public bool IsLocked
    {
        get
        {
            lock (_gate)
            {
                if (_fromEvents is { } known)
                {
                    return known;
                }
            }
            return probe();
        }
    }

    public void OnSessionLocked() => Set(true);

    public void OnSessionUnlocked() => Set(false);

    private void Set(bool locked)
    {
        bool changed;
        lock (_gate)
        {
            changed = _fromEvents != locked;
            _fromEvents = locked;
        }
        if (changed)
        {
            Changed?.Invoke(locked);
        }
    }
}
