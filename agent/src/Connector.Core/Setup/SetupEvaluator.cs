using System.Text.Json;

namespace Connector.Core.Setup;

/// <summary>
/// Turns raw setup facts into checks (SPEC › agent-host › Setup checks). Pure: no I/O, fully unit-tested.
/// Order is the order a user should fix things in.
/// </summary>
public static class SetupEvaluator
{
    private const int TcpProtocol = 6;

    public static IReadOnlyList<CheckResult> Evaluate(SetupSnapshot snapshot)
    {
        var status = Parse(snapshot.TailscaleStatusJson);
        var phoneIp = FindPhoneIp(status);
        return
        [
            CheckTailscaleRunning(status),
            CheckHttpsCertificates(status),
            CheckIncomingAllowed(Parse(snapshot.TailscalePrefsJson)),
            CheckServe(Parse(snapshot.TailscaleServeJson), snapshot.AgentPort, status is not null),
            CheckFirewall(snapshot.FirewallRules, status, phoneIp),
            CheckPower(snapshot.Power),
        ];
    }

    private static CheckResult CheckTailscaleRunning(JsonElement? status)
    {
        const string id = "tailscale.running", title = "Tailscale connected";
        if (status is not { } s) return new(id, title, CheckStatus.Fail, "Tailscale isn't installed or isn't responding.", "Install Tailscale and sign in.");
        var state = Str(s, "BackendState");
        return state == "Running"
            ? new(id, title, CheckStatus.Pass, $"Connected as {Str(s, "Self", "DNSName")?.TrimEnd('.') ?? "this device"}.")
            : new(id, title, CheckStatus.Fail, $"Tailscale state is '{state ?? "unknown"}'.", "Open Tailscale and connect.");
    }

    private static CheckResult CheckHttpsCertificates(JsonElement? status)
    {
        const string id = "tailscale.https", title = "HTTPS certificates enabled";
        if (status is not { } s) return new(id, title, CheckStatus.Unknown, "Tailscale status unavailable.");
        var domains = s.TryGetProperty("CertDomains", out var d) && d.ValueKind == JsonValueKind.Array ? d.GetArrayLength() : 0;
        return domains > 0
            ? new(id, title, CheckStatus.Pass, $"Certificate name: {d[0].GetString()}.")
            : new(id, title, CheckStatus.Fail, "The tailnet has no HTTPS certificates.",
                "Tailscale admin console → DNS → HTTPS Certificates → Enable.");
    }

    private static CheckResult CheckIncomingAllowed(JsonElement? prefs)
    {
        const string id = "tailscale.incoming", title = "Tailscale allows incoming connections";
        if (prefs is not { } p || !p.TryGetProperty("ShieldsUp", out var shields))
            return new(id, title, CheckStatus.Unknown, "Couldn't read Tailscale preferences.");
        return shields.GetBoolean()
            ? new(id, title, CheckStatus.Fail,
                "\"Block incoming connections\" is on, so Tailscale drops every connection from the phone (Slice 0 finding).",
                "tailscale set --shields-up=false   (or tray → Preferences → Allow incoming connections)")
            : new(id, title, CheckStatus.Pass, "Incoming connections are allowed; the tailnet policy decides who gets in.");
    }

    private static CheckResult CheckServe(JsonElement? serve, int port, bool tailscaleUp)
    {
        const string id = "tailscale.serve", title = "Tailscale Serve points at the agent";
        var target = $"http://127.0.0.1:{port}";
        var fix = $"tailscale serve --bg {target}";
        if (serve is not { } s) return new(id, title, tailscaleUp ? CheckStatus.Fail : CheckStatus.Unknown, "No Serve configuration.", fix);
        if (s.TryGetProperty("Web", out var web) && web.ValueKind == JsonValueKind.Object)
        {
            foreach (var site in web.EnumerateObject())
            {
                if (!site.Name.EndsWith(":443", StringComparison.Ordinal)) continue;
                if (site.Value.TryGetProperty("Handlers", out var handlers)
                    && handlers.TryGetProperty("/", out var root)
                    && string.Equals(Str(root, "Proxy")?.TrimEnd('/'), target, StringComparison.OrdinalIgnoreCase))
                {
                    return new(id, title, CheckStatus.Pass, $"https://{site.Name[..^4]}/ → {target}");
                }
            }
        }
        if (s.TryGetProperty("AllowFunnel", out var funnel) && funnel.ValueKind == JsonValueKind.Object && funnel.EnumerateObject().Any(f => f.Value.ValueKind == JsonValueKind.True))
        {
            return new(id, title, CheckStatus.Fail, "Funnel is enabled — that exposes the laptop to the public internet, which this app never allows.",
                "tailscale funnel reset   then   " + fix);
        }
        return new(id, title, CheckStatus.Fail, $"Serve isn't forwarding HTTPS (443) to {target}.", fix);
    }

    private static CheckResult CheckFirewall(IReadOnlyList<FirewallRuleFact>? rules, JsonElement? status, string? phoneIp)
    {
        const string id = "windows.firewall", title = "Windows Firewall lets the phone in on 443";
        if (rules is null) return new(id, title, CheckStatus.Unknown, "Couldn't read Windows Firewall rules.");
        var match = rules.FirstOrDefault(r =>
            r is { Enabled: true, Inbound: true, Allow: true }
            && (r.Protocol == TcpProtocol || r.Protocol == 256 /* any */)
            && PortsInclude(r.LocalPorts, 443)
            && (string.IsNullOrEmpty(r.ApplicationName) || r.ApplicationName.EndsWith("tailscaled.exe", StringComparison.OrdinalIgnoreCase)));
        if (match is not null) return new(id, title, CheckStatus.Pass, $"Rule '{match.Name}' allows TCP 443 to Tailscale.");

        var localIp = status is { } s ? FirstIPv4(s, "Self") : null;
        var fix = "Admin PowerShell: New-NetFirewallRule -DisplayName \"Connector - Tailscale HTTPS from phone\" -Direction Inbound -Action Allow " +
                  "-Protocol TCP -LocalPort 443 -Program \"C:\\Program Files\\Tailscale\\tailscaled.exe\"" +
                  (localIp is null ? "" : $" -LocalAddress {localIp}") +
                  (phoneIp is null ? "" : $" -RemoteAddress {phoneIp}") +
                  " -Profile Any";
        return new(id, title, CheckStatus.Fail,
            "No inbound TCP 443 rule for Tailscale; Windows' default is to block, and Tailscale's own rule covers UDP only (Slice 0 finding).", fix);
    }

    private static CheckResult CheckPower(PowerFact? power)
    {
        const string id = "windows.power", title = "Power settings keep the laptop reachable";
        if (power is null) return new(id, title, CheckStatus.Unknown, "Couldn't read power settings.");
        var problems = new List<string>();
        var fixes = new List<string>();
        if (power.SleepAfterSeconds is not 0) { problems.Add("sleeps on AC"); fixes.Add("powercfg /setacvalueindex SCHEME_CURRENT SUB_SLEEP STANDBYIDLE 0"); }
        if (power.LidCloseAction is not 0) { problems.Add("closing the lid isn't 'do nothing'"); fixes.Add("powercfg /setacvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION 0"); }
        if (power.DisplayOffAfterSeconds is not 0) { problems.Add("turns the display off (which means Modern Standby here)"); fixes.Add("powercfg /setacvalueindex SCHEME_CURRENT SUB_VIDEO VIDEOIDLE 0"); }
        if (problems.Count == 0) return new(id, title, CheckStatus.Pass, "On AC: never sleep, lid does nothing, display stays on.");
        fixes.Add("powercfg /setactive SCHEME_CURRENT");
        return new(id, title, CheckStatus.Fail, "On AC the laptop " + string.Join(", ", problems) + ".", string.Join("   ", fixes));
    }

    internal static bool PortsInclude(string? ports, int port)
    {
        if (string.IsNullOrWhiteSpace(ports)) return false;
        foreach (var part in ports.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "*") return true;
            var dash = part.IndexOf('-');
            if (dash > 0 && int.TryParse(part[..dash], out var lo) && int.TryParse(part[(dash + 1)..], out var hi) && port >= lo && port <= hi) return true;
            if (int.TryParse(part, out var single) && single == port) return true;
        }
        return false;
    }

    /// <summary>First phone peer's (iOS or Android) Tailscale IPv4 — used only to pre-fill fix commands until pairing pins the phone.</summary>
    internal static string? FindPhoneIp(JsonElement? status)
    {
        if (status is not { } s || !s.TryGetProperty("Peer", out var peers) || peers.ValueKind != JsonValueKind.Object) return null;
        foreach (var peer in peers.EnumerateObject())
        {
            if (Security.TrustBootstrap.IsPhone(Str(peer.Value, "OS")) && FirstIPv4(peer.Value) is { } ip) return ip;
        }
        return null;
    }

    private static string? FirstIPv4(JsonElement node, string? child = null)
    {
        if (child is not null && !node.TryGetProperty(child, out node)) return null;
        if (!node.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array) return null;
        return ips.EnumerateArray().Select(i => i.GetString()).FirstOrDefault(i => i is not null && !i.Contains(':'));
    }

    private static string? Str(JsonElement node, params string[] path)
    {
        foreach (var segment in path)
        {
            if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(segment, out node)) return null;
        }
        return node.ValueKind == JsonValueKind.String ? node.GetString() : null;
    }

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonDocument.Parse(json).RootElement.Clone(); }
        catch (JsonException) { return null; }
    }
}
