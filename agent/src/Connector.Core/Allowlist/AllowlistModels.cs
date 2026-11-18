using System.Text.Json.Serialization;
namespace Connector.Core.Allowlist;

public enum AppKind { Packaged, Unpackaged }

/// <summary>
/// How an app is recognised (SPEC › allowlist › App):
/// packaged (MSIX/Store) apps by Package Family Name — stable across updates that change the install path;
/// unpackaged apps by exe path + verified Authenticode publisher, or exe path + SHA-256 when unsigned.
/// </summary>
public sealed record AppIdentity(
    AppKind Kind,
    string DisplayName,
    string ExePath,
    string? PackageFamilyName = null,
    string? Aumid = null,
    string? Publisher = null,
    string? ExeSha256 = null);

public sealed record AllowedApp(
    string Id,
    string Name,
    AppIdentity Identity,
    string? TitlePattern,
    bool Sensitive,
    DateTimeOffset Created);

/// <summary>Always "read" / "read-write" on the wire — the phone and settings page compare these strings.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FolderMode>))]
public enum FolderMode
{
    [JsonStringEnumMemberName("read")] Read,
    [JsonStringEnumMemberName("read-write")] ReadWrite,
}

public sealed record AllowedFolder(string Id, string Path, FolderMode Mode, DateTimeOffset Created);

/// <summary>System capabilities the phone may use. All off by default.</summary>
public enum Capability
{
    Lock,
    Sleep,
    KeepAwake,
    ShutdownRestart,
    ClipboardRead,
    ClipboardWrite,
    /// <summary>Phone as mouse and keyboard (SPEC › input, amendment r4).</summary>
    RemoteInput,
    /// <summary>Delayed, clock-time and repeating actions run by the agent (SPEC › schedules, amendment r5).</summary>
    Schedules,
    /// <summary>A push notification on the phone shortly before a schedule runs (SPEC › schedule-reminders, amendment r6).</summary>
    ScheduleReminders,
}

public static class CapabilityNames
{
    public static string Wire(Capability c) => c switch
    {
        Capability.Lock => "lock",
        Capability.Sleep => "sleep",
        Capability.KeepAwake => "keep-awake",
        Capability.ShutdownRestart => "shutdown-restart",
        Capability.ClipboardRead => "clipboard-read",
        Capability.ClipboardWrite => "clipboard-write",
        Capability.RemoteInput => "remote-input",
        Capability.Schedules => "schedules",
        Capability.ScheduleReminders => "schedule-reminders",
        _ => throw new ArgumentOutOfRangeException(nameof(c)),
    };

    public static bool TryParse(string? wire, out Capability capability)
    {
        foreach (var c in Enum.GetValues<Capability>())
        {
            if (Wire(c) == wire) { capability = c; return true; }
        }
        capability = default;
        return false;
    }
}
