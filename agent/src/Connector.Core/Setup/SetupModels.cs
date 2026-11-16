namespace Connector.Core.Setup;

public enum CheckStatus { Pass, Fail, Unknown }

/// <summary>One setup check. <see cref="Fix"/> is a human step or exact command; the agent never applies it itself.</summary>
public sealed record CheckResult(string Id, string Title, CheckStatus Status, string Detail, string? Fix = null);

public sealed record FirewallRuleFact(
    string Name, bool Enabled, bool Inbound, bool Allow, int Protocol, string? LocalPorts, string? ApplicationName, string? RemoteAddresses);

/// <summary>AC power values in seconds (0 = never) and lid action (0 = do nothing). Null when unreadable.</summary>
public sealed record PowerFact(uint? SleepAfterSeconds, uint? LidCloseAction, uint? DisplayOffAfterSeconds);

/// <summary>Raw facts gathered by <see cref="SetupProbe"/>; evaluated by <see cref="SetupEvaluator"/>.</summary>
public sealed record SetupSnapshot(
    int AgentPort,
    string? TailscaleStatusJson,
    string? TailscalePrefsJson,
    string? TailscaleServeJson,
    IReadOnlyList<FirewallRuleFact>? FirewallRules,
    PowerFact? Power);
