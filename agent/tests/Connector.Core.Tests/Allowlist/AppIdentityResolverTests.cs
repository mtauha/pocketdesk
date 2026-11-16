using Connector.Core.Allowlist;

namespace Connector.Core.Tests.Allowlist;

/// <summary>Uses real binaries on this machine; skipped where a fixture isn't present.</summary>
public class AppIdentityResolverTests
{
    private static readonly string DotnetExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");

    [Fact]
    public void Own_process_resolves_as_unpackaged_with_its_exe_path()
    {
        var identity = new AppIdentityResolver().FromProcessId(Environment.ProcessId);

        Assert.NotNull(identity);
        Assert.Equal(AppKind.Unpackaged, identity.Kind);
        Assert.Equal(Environment.ProcessPath, identity.ExePath, ignoreCase: true);
        Assert.True(identity.Publisher is not null || identity.ExeSha256 is { Length: 64 });
    }

    [Fact]
    public void Signed_exe_reports_its_verified_publisher()
    {
        Assert.SkipUnless(File.Exists(DotnetExe), "dotnet.exe not in Program Files");

        Assert.Contains("Microsoft", Authenticode.VerifiedPublisher(DotnetExe));
    }

    [Fact]
    public void Tampered_copy_of_a_signed_exe_is_not_trusted()
    {
        Assert.SkipUnless(File.Exists(DotnetExe), "dotnet.exe not in Program Files");
        using var dir = new TempDir();
        var copy = dir.File("dotnet-copy.exe");
        File.Copy(DotnetExe, copy);
        using (var stream = File.Open(copy, FileMode.Open, FileAccess.ReadWrite))
        {
            stream.Seek(0x400, SeekOrigin.Begin); // inside the signed image, past the headers
            var b = stream.ReadByte();
            stream.Seek(-1, SeekOrigin.Current);
            stream.WriteByte((byte)(b ^ 0xFF));
        }

        Assert.Null(Authenticode.VerifiedPublisher(copy));
        var identity = AppIdentityResolver.FromExecutable(copy);
        Assert.Null(identity.Publisher);
        Assert.NotNull(identity.ExeSha256);
    }

    [Fact]
    public void Unsigned_file_gets_a_hash_instead_of_a_publisher()
    {
        using var dir = new TempDir();
        var fake = dir.File("tool.exe");
        File.WriteAllBytes(fake, [0x4D, 0x5A, 1, 2, 3]);

        var identity = AppIdentityResolver.FromExecutable(fake);

        Assert.Equal(AppKind.Unpackaged, identity.Kind);
        Assert.Null(identity.Publisher);
        Assert.Equal(64, identity.ExeSha256!.Length);
        Assert.Equal("tool", identity.DisplayName);
    }

    [Fact]
    public void Nonexistent_process_resolves_to_null()
    {
        Assert.Null(new AppIdentityResolver().FromProcessId(int.MaxValue - 7));
    }

    [Fact]
    public void Running_apps_never_include_this_process()
    {
        var apps = new RunningApps(new AppIdentityResolver()).List();

        Assert.DoesNotContain(apps, a => a.Windows.Any(w => w.ProcessId == Environment.ProcessId));
    }
}
