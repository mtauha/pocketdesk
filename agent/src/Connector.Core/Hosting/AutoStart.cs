using Microsoft.Win32;

namespace Connector.Core.Hosting;

/// <summary>
/// Opt-in "Start with Windows" via the per-user Run key (no admin rights). The agent must run as the
/// logged-in user, never as a service (SPEC › Assumptions 4), so HKCU Run is the right mechanism.
/// </summary>
public sealed class AutoStart(string executablePath, string runKeyPath = AutoStart.DefaultRunKey, string valueName = "Connector")
{
    public const string DefaultRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private string Command => $"\"{executablePath}\"";

    /// <summary>True when the Run entry exists and points at this executable.</summary>
    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKeyPath);
            return key?.GetValue(valueName) is string value
                && string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Enable()
    {
        using var key = Registry.CurrentUser.CreateSubKey(runKeyPath, writable: true);
        key.SetValue(valueName, Command, RegistryValueKind.String);
    }

    public void Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(runKeyPath, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }
}
