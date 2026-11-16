using Connector.Core.Hosting;
using Microsoft.Win32;

namespace Connector.Core.Tests.Hosting;

/// <summary>Uses a throwaway HKCU key, never the real Run key.</summary>
public sealed class AutoStartTests : IDisposable
{
    private readonly string _keyPath = $@"Software\ConnectorTests\{Guid.NewGuid():N}\Run";

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath.Substring(0, _keyPath.LastIndexOf('\\')), throwOnMissingSubKey: false);
        using var parent = Registry.CurrentUser.OpenSubKey(@"Software\ConnectorTests");
        if (parent is { SubKeyCount: 0, ValueCount: 0 })
        {
            parent.Dispose();
            try { Registry.CurrentUser.DeleteSubKey(@"Software\ConnectorTests", throwOnMissingSubKey: false); }
            catch (InvalidOperationException) { /* another test created a child meanwhile */ }
        }
    }

    [Fact]
    public void Enable_then_disable_round_trips()
    {
        var autoStart = new AutoStart(@"C:\Apps\Connector\Connector.exe", _keyPath);

        Assert.False(autoStart.IsEnabled);
        autoStart.Enable();
        Assert.True(autoStart.IsEnabled);
        autoStart.Disable();
        Assert.False(autoStart.IsEnabled);
    }

    [Fact]
    public void Entry_for_a_different_executable_does_not_count_as_enabled()
    {
        new AutoStart(@"C:\Old\Connector.exe", _keyPath).Enable();

        Assert.False(new AutoStart(@"C:\New\Connector.exe", _keyPath).IsEnabled);
    }

    [Fact]
    public void Executable_path_is_quoted()
    {
        new AutoStart(@"C:\Program Files\Connector\Connector.exe", _keyPath).Enable();

        using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
        Assert.Equal("\"C:\\Program Files\\Connector\\Connector.exe\"", key!.GetValue("Connector"));
    }

    [Fact]
    public void Disable_when_missing_is_a_no_op()
    {
        new AutoStart(@"C:\Apps\Connector.exe", _keyPath).Disable();
    }
}
