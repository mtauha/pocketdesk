using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Connector.Core.Allowlist;

/// <summary>Works out a running process's <see cref="AppIdentity"/>. Results are cached per exe path + package.</summary>
public sealed class AppIdentityResolver
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;

    private readonly ConcurrentDictionary<string, AppIdentity> _cache = new(StringComparer.OrdinalIgnoreCase);

    public AppIdentity? FromProcessId(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (handle == IntPtr.Zero) return null; // elevated or protected process: unsupported (SPEC › Assumptions 4)
        try
        {
            var exe = QueryImageName(handle);
            if (exe is null) return null;
            var pfn = ReadString(handle, GetPackageFamilyName);
            var aumid = pfn is null ? null : ReadString(handle, GetApplicationUserModelId);
            return _cache.GetOrAdd($"{exe}|{pfn}|{aumid}", _ => Build(exe, pfn, aumid));
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static AppIdentity Build(string exePath, string? packageFamilyName, string? aumid)
    {
        var name = DisplayName(exePath);
        if (packageFamilyName is not null)
        {
            return new AppIdentity(AppKind.Packaged, PackagedDisplayName(aumid) ?? name, exePath, packageFamilyName, aumid);
        }
        var publisher = Authenticode.VerifiedPublisher(exePath);
        return new AppIdentity(AppKind.Unpackaged, name, exePath,
            Publisher: publisher,
            ExeSha256: publisher is null && File.Exists(exePath) ? Authenticode.Sha256(exePath) : null);
    }

    /// <summary>Identity for an exe picked from disk (not running). Packaged apps can't be picked this way.</summary>
    public static AppIdentity FromExecutable(string exePath) => Build(Path.GetFullPath(exePath), null, null);

    /// <summary>The Start-menu name of a packaged app (e.g. "WhatsApp" rather than "WhatsApp.Root").</summary>
    private static string? PackagedDisplayName(string? aumid)
    {
        if (aumid is null) return null;
        try
        {
            var name = global::Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(aumid).DisplayInfo.DisplayName;
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception ex) when (ex is ArgumentException or COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string DisplayName(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            foreach (var candidate in new[] { info.FileDescription, info.ProductName })
            {
                if (!string.IsNullOrWhiteSpace(candidate)) return candidate.Trim();
            }
        }
        catch (FileNotFoundException) { }
        return Path.GetFileNameWithoutExtension(exePath);
    }

    private static string? QueryImageName(IntPtr handle)
    {
        var buffer = new StringBuilder(1024);
        var size = buffer.Capacity;
        return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
    }

    private delegate int StringQuery(IntPtr process, ref uint length, StringBuilder? buffer);

    private static string? ReadString(IntPtr handle, StringQuery query)
    {
        uint length = 0;
        var rc = query(handle, ref length, null);
        if (rc != ErrorInsufficientBuffer || length == 0) return null; // APPMODEL_ERROR_NO_PACKAGE etc.
        var buffer = new StringBuilder((int)length);
        return query(handle, ref length, buffer) == ErrorSuccess ? buffer.ToString() : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackageFamilyName(IntPtr process, ref uint length, StringBuilder? name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder? id);
}
