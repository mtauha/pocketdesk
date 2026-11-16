using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Connector.Core.Setup;

/// <summary>Gathers raw setup facts from Tailscale's CLI, Windows Firewall (COM) and power settings. Read-only.</summary>
public static class SetupProbe
{
    private static readonly string[] TailscaleCandidates =
    [
        "tailscale",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe"),
    ];

    public static async Task<SetupSnapshot> CaptureAsync(int agentPort, CancellationToken ct = default)
    {
        var status = RunTailscaleAsync(["status", "--json"], ct);
        var prefs = RunTailscaleAsync(["debug", "prefs"], ct);
        var serve = RunTailscaleAsync(["serve", "status", "--json"], ct);
        var firewall = Task.Run(ReadFirewallRules, ct);
        var power = Task.Run(ReadPower, ct);
        await Task.WhenAll(status, prefs, serve, firewall, power).ConfigureAwait(false);
        return new SetupSnapshot(agentPort, status.Result, prefs.Result, serve.Result, firewall.Result, power.Result);
    }

    private static async Task<string?> RunTailscaleAsync(string[] args, CancellationToken ct)
    {
        foreach (var exe in TailscaleCandidates)
        {
            try
            {
                var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var process = Process.Start(psi);
                if (process is null) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var output = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                return process.ExitCode == 0 ? output : null;
            }
            catch (System.ComponentModel.Win32Exception) { /* not found at this path; try next */ }
            catch (OperationCanceledException) { return null; }
        }
        return null;
    }

    private static IReadOnlyList<FirewallRuleFact>? ReadFirewallRules()
    {
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type is null) return null;
            dynamic policy = Activator.CreateInstance(type)!;
            var rules = new List<FirewallRuleFact>();
            foreach (dynamic rule in policy.Rules)
            {
                rules.Add(new FirewallRuleFact(
                    (string)rule.Name,
                    (bool)rule.Enabled,
                    (int)rule.Direction == 1,
                    (int)rule.Action == 1,
                    (int)rule.Protocol,
                    (string?)rule.LocalPorts,
                    (string?)rule.ApplicationName,
                    (string?)rule.RemoteAddresses));
            }
            return rules;
        }
        catch (COMException) { return null; }
        catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return null; }
        catch (NotSupportedException) { return null; } // built-in COM disabled (trimmed/AOT hosts) => check reports Unknown
    }

    // powrprof GUIDs: SUB_SLEEP/STANDBYIDLE, SUB_BUTTONS/LIDACTION, SUB_VIDEO/VIDEOIDLE
    private static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid StandbyIdle = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    private static readonly Guid SubButtons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    private static readonly Guid LidAction = new("5ca83367-6e45-459f-a27b-476b1d01c936");
    private static readonly Guid SubVideo = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");

    private static PowerFact? ReadPower()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var schemePtr) != 0) return null;
        try
        {
            var scheme = Marshal.PtrToStructure<Guid>(schemePtr);
            return new PowerFact(ReadAc(scheme, SubSleep, StandbyIdle), ReadAc(scheme, SubButtons, LidAction), ReadAc(scheme, SubVideo, VideoIdle));
        }
        finally
        {
            LocalFree(schemePtr);
        }
    }

    private static uint? ReadAc(Guid scheme, Guid subgroup, Guid setting) =>
        PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out var value) == 0 ? value : null;

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint value);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);
}
