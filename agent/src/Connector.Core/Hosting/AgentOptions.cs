namespace Connector.Core.Hosting;

/// <summary>Runtime settings for the agent. Defaults match SPEC.md (loopback port 47821, data in %LocalAppData%).</summary>
public sealed record AgentOptions
{
    public const int DefaultPort = 47821;

    public int Port { get; init; } = DefaultPort;

    public string DataDirectory { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Connector");

    public string DatabasePath => Path.Combine(DataDirectory, "connector.db");

    /// <summary>Built web app (phone PWA + desktop settings). `npm --prefix web run build` writes here.</summary>
    public string WebRootPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "wwwroot");
}
