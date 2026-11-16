namespace Connector.Agent;

/// <summary>The Connector icon (blue ring), shared by the tray and every window.</summary>
internal static class AppIcon
{
    private static readonly Lazy<Icon> Default = new(() => Load(null));
    private static readonly Lazy<Icon> Tray = new(() => Load(SystemInformation.SmallIconSize));

    /// <summary>Window/taskbar icon (Windows picks the right size from the multi-size icon).</summary>
    public static Icon Window => Default.Value;

    /// <summary>Notification-area icon at the system's small-icon size (DPI-aware).</summary>
    public static Icon Notification => Tray.Value;

    private static Icon Load(Size? size)
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("Connector.Agent.connector.ico")
            ?? throw new InvalidOperationException("Embedded icon missing.");
        return size is { } s ? new Icon(stream, s) : new Icon(stream);
    }
}
