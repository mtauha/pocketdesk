using Connector.Core.Setup;

namespace Connector.Core.Tests.Setup;

public class SetupEvaluatorTests
{
    private const int Port = 47821;

    private const string RunningStatus = """
        {
          "BackendState": "Running",
          "CertDomains": ["laptop.tailnet-example.ts.net"],
          "Self": { "DNSName": "laptop.tailnet-example.ts.net.", "TailscaleIPs": ["100.64.0.10", "fd7a:115c:a1e0::a"] },
          "Peer": {
            "nodekey:1": { "OS": "linux", "TailscaleIPs": ["100.64.0.20"] },
            "nodekey:2": { "OS": "iOS",   "TailscaleIPs": ["100.64.0.30", "fd7a:115c:a1e0::1e"] }
          }
        }
        """;

    private const string ShieldsDown = """{ "ShieldsUp": false }""";
    private const string ShieldsUp = """{ "ShieldsUp": true }""";

    private const string ServeOk = """
        { "TCP": { "443": { "HTTPS": true } },
          "Web": { "laptop.tailnet-example.ts.net:443": { "Handlers": { "/": { "Proxy": "http://127.0.0.1:47821" } } } } }
        """;

    private static readonly FirewallRuleFact GoodRule =
        new("Connector - Tailscale HTTPS from iPhone", true, true, true, 6, "443", @"C:\Program Files\Tailscale\tailscaled.exe", "100.64.0.30");

    private static readonly FirewallRuleFact UdpOnlyTailscaleRule =
        new("Tailscale-Process", true, true, true, 17, "*", @"C:\Program Files\Tailscale\tailscaled.exe", "*");

    private static readonly PowerFact GoodPower = new(0, 0, 0);

    private static SetupSnapshot Healthy() =>
        new(Port, RunningStatus, ShieldsDown, ServeOk, [UdpOnlyTailscaleRule, GoodRule], GoodPower);

    private static CheckResult Check(SetupSnapshot snapshot, string id) =>
        SetupEvaluator.Evaluate(snapshot).Single(c => c.Id == id);

    [Fact]
    public void Healthy_machine_passes_every_check()
    {
        var results = SetupEvaluator.Evaluate(Healthy());

        Assert.All(results, r => Assert.Equal(CheckStatus.Pass, r.Status));
        Assert.Equal(6, results.Count);
    }

    [Fact]
    public void Missing_tailscale_fails_first_check_and_others_are_unknown_not_failed()
    {
        var results = SetupEvaluator.Evaluate(Healthy() with { TailscaleStatusJson = null, TailscalePrefsJson = null, TailscaleServeJson = null });

        Assert.Equal(CheckStatus.Fail, results.Single(r => r.Id == "tailscale.running").Status);
        Assert.Equal(CheckStatus.Unknown, results.Single(r => r.Id == "tailscale.https").Status);
        Assert.Equal(CheckStatus.Unknown, results.Single(r => r.Id == "tailscale.incoming").Status);
        Assert.Equal(CheckStatus.Unknown, results.Single(r => r.Id == "tailscale.serve").Status);
    }

    [Fact]
    public void Stopped_tailscale_fails()
    {
        var check = Check(Healthy() with { TailscaleStatusJson = """{ "BackendState": "Stopped" }""" }, "tailscale.running");

        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("Stopped", check.Detail);
    }

    [Fact]
    public void No_cert_domains_fails_https()
    {
        var check = Check(Healthy() with { TailscaleStatusJson = """{ "BackendState": "Running", "CertDomains": null }""" }, "tailscale.https");

        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("HTTPS Certificates", check.Fix);
    }

    [Fact]
    public void Shields_up_fails_with_exact_command()
    {
        var check = Check(Healthy() with { TailscalePrefsJson = ShieldsUp }, "tailscale.incoming");

        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.StartsWith("tailscale set --shields-up=false", check.Fix);
    }

    [Fact]
    public void Serve_pointing_elsewhere_fails_with_command_for_our_port()
    {
        var other = ServeOk.Replace("47821", "8080");

        var check = Check(Healthy() with { TailscaleServeJson = other }, "tailscale.serve");

        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("tailscale serve --bg http://127.0.0.1:47821", check.Fix);
    }

    [Fact]
    public void Empty_serve_config_fails()
    {
        var check = Check(Healthy() with { TailscaleServeJson = "{}" }, "tailscale.serve");

        Assert.Equal(CheckStatus.Fail, check.Status);
    }

    [Fact]
    public void Funnel_is_called_out()
    {
        const string funnel = """{ "AllowFunnel": { "laptop.tailnet-example.ts.net:443": true } }""";

        var check = Check(Healthy() with { TailscaleServeJson = funnel }, "tailscale.serve");

        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("public internet", check.Detail);
    }

    [Fact]
    public void Udp_only_tailscale_rule_is_not_enough_and_fix_prefills_addresses()
    {
        var check = Check(Healthy() with { FirewallRules = [UdpOnlyTailscaleRule] }, "windows.firewall");

        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("-LocalAddress 100.64.0.10", check.Fix);
        Assert.Contains("-RemoteAddress 100.64.0.30", check.Fix);
    }

    [Theory]
    [InlineData(false, true, true)]   // disabled
    [InlineData(true, false, true)]   // outbound
    [InlineData(true, true, false)]   // block
    public void Firewall_rule_must_be_enabled_inbound_allow(bool enabled, bool inbound, bool allow)
    {
        var rule = GoodRule with { Enabled = enabled, Inbound = inbound, Allow = allow };

        var check = Check(Healthy() with { FirewallRules = [rule] }, "windows.firewall");

        Assert.Equal(CheckStatus.Fail, check.Status);
    }

    [Fact]
    public void Firewall_rule_for_another_program_does_not_count()
    {
        var rule = GoodRule with { ApplicationName = @"C:\Something\else.exe" };

        Assert.Equal(CheckStatus.Fail, Check(Healthy() with { FirewallRules = [rule] }, "windows.firewall").Status);
    }

    [Fact]
    public void Unreadable_firewall_is_unknown()
    {
        Assert.Equal(CheckStatus.Unknown, Check(Healthy() with { FirewallRules = null }, "windows.firewall").Status);
    }

    [Theory]
    [InlineData("443", true)]
    [InlineData("80,443", true)]
    [InlineData("400-500", true)]
    [InlineData("*", true)]
    [InlineData("4430", false)]
    [InlineData("80", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Port_lists_are_parsed(string? ports, bool includes443)
    {
        Assert.Equal(includes443, SetupEvaluator.PortsInclude(ports, 443));
    }

    [Fact]
    public void Display_timeout_fails_power_and_mentions_standby()
    {
        var check = Check(Healthy() with { Power = new PowerFact(0, 0, 600) }, "windows.power");

        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("Modern Standby", check.Detail);
        Assert.Contains("VIDEOIDLE 0", check.Fix);
        Assert.EndsWith("powercfg /setactive SCHEME_CURRENT", check.Fix);
    }

    [Fact]
    public void Sleep_and_lid_problems_are_all_listed()
    {
        var check = Check(Healthy() with { Power = new PowerFact(1800, 1, 0) }, "windows.power");

        Assert.Contains("sleeps on AC", check.Detail);
        Assert.Contains("lid", check.Detail);
        Assert.Contains("STANDBYIDLE 0", check.Fix);
        Assert.Contains("LIDACTION 0", check.Fix);
    }

    [Fact]
    public void Phone_ip_comes_from_ios_peer_ipv4()
    {
        var status = System.Text.Json.JsonDocument.Parse(RunningStatus).RootElement;

        Assert.Equal("100.64.0.30", SetupEvaluator.FindPhoneIp(status));
    }

    [Fact]
    public void Phone_ip_comes_from_android_peer_ipv4()
    {
        var status = System.Text.Json.JsonDocument.Parse(RunningStatus.Replace("\"OS\": \"iOS\"", "\"OS\": \"android\"")).RootElement;

        Assert.Equal("100.64.0.30", SetupEvaluator.FindPhoneIp(status));
    }

    [Fact]
    public void Garbage_json_is_treated_as_unavailable()
    {
        var results = SetupEvaluator.Evaluate(Healthy() with { TailscaleStatusJson = "not json" });

        Assert.Equal(CheckStatus.Fail, results.Single(r => r.Id == "tailscale.running").Status);
    }
}
