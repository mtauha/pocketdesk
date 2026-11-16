using Connector.Core.Hosting;
using Connector.Core.Storage;

namespace Connector.Core.Power;

/// <summary>A held Windows power request (display + system required). <see cref="DisplayKeepAwake"/> in production.</summary>
public interface IPowerRequest
{
    bool IsActive { get; }
    void Enable();
    void Disable();
}

/// <summary>
/// Decides whether the agent holds its keep-awake power request: only while remote access is on and the owner
/// hasn't switched keep-awake off from the phone (SPEC › system: "held by the agent until turned off").
/// Slice 0 S5: on this Modern Standby laptop display-off = standby, so off means the phone may lose the laptop.
/// </summary>
public sealed class KeepAwake(IPowerRequest request, RemoteAccessState remote, SettingsStore settings)
{
    private const string Key = "power.keep-awake";

    public bool IsActive => request.IsActive;

    /// <summary>The owner's choice; on unless turned off.</summary>
    public bool Wanted => settings.Get(Key) != "off";

    public void SetWanted(bool on)
    {
        settings.Set(Key, on ? "on" : "off");
        Apply();
    }

    /// <summary>Holds or releases the request to match pause state and the owner's choice.</summary>
    public void Apply()
    {
        if (!remote.IsPaused && Wanted) request.Enable(); else request.Disable();
    }

    /// <summary>Lets an explicit sleep go through; <see cref="Apply"/> again after the laptop is back.</summary>
    public void ReleaseForSleep() => request.Disable();
}
