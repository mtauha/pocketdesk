using System.Diagnostics;

namespace Connector.Core.Tailscale;

/// <summary>Runs read-only `tailscale` CLI commands. Returns stdout, or null if Tailscale is missing, fails or times out.</summary>
public static class TailscaleCli
{
    private static readonly string[] Candidates =
    [
        "tailscale",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe"),
    ];

    public static Task<string?> StatusJsonAsync(CancellationToken ct = default) => RunAsync(["status", "--json"], ct);

    /// <summary>Best-effort device name for a tailnet IP (e.g. "my-phone"), or null.</summary>
    public static async Task<string?> DeviceNameAsync(string ip, CancellationToken ct = default)
    {
        if (!System.Net.IPAddress.TryParse(ip, out _)) return null;
        var json = await RunAsync(["whois", "--json", ip], ct).ConfigureAwait(false);
        if (json is null) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Node", out var node)) return null;
            foreach (var key in new[] { "ComputedName", "Name" })
            {
                if (node.TryGetProperty(key, out var v) && v.GetString() is { Length: > 0 } name) return name.Split('.')[0];
            }
            return null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    public static async Task<string?> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default)
    {
        foreach (var exe in Candidates)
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
            catch (System.ComponentModel.Win32Exception) { /* not at this path; try next */ }
            catch (OperationCanceledException) { return null; }
        }
        return null;
    }
}
