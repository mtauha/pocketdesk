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
