using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Connector.Core.Allowlist;
using Microsoft.Win32.SafeHandles;

namespace Connector.Core.Files;

/// <summary>
/// Keeps every file operation inside an allowed folder (SPEC › files › Path safety). Two layers:
/// 1. the phone's relative path is checked lexically (no "..", ":" streams, device names, UNC or \\?\ forms);
/// 2. the opened handle's <i>final</i> path (after junctions and symlinks) must still be inside the root's final path.
/// </summary>
public static class PathGuard
{
    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>True if <paramref name="name"/> is a plain file or folder name that's safe to create or open.</summary>
    public static bool IsSafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255) return false;
        if (name is "." or "..") return false;
        if (name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|', '\0']) >= 0) return false;
        if (name.Any(char.IsControl)) return false;
        if (name.EndsWith('.') || name.EndsWith(' ') || name.StartsWith(' ')) return false;
        var stem = name.Split('.')[0].TrimEnd();
        return !DeviceNames.Contains(stem);
    }

    /// <summary>Splits a phone path ("a/b/c", either slash) into safe segments; null if any segment is unsafe.</summary>
    public static IReadOnlyList<string>? Segments(string? relative)
    {
        if (string.IsNullOrEmpty(relative)) return [];
        if (relative.StartsWith(@"\\", StringComparison.Ordinal) || relative.StartsWith("//", StringComparison.Ordinal)) return null;
        var parts = relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return parts.All(IsSafeName) ? parts : null;
    }

    /// <summary>Lexical resolution: the full path under the root, or null if it isn't safe.</summary>
    public static string? Resolve(AllowedFolder root, string? relative)
    {
        if (Segments(relative) is not { } parts) return null;
        var full = Path.GetFullPath(Path.Combine([root.Path, .. parts]));
        return IsInside(full, root.Path) ? full : null;
    }

    /// <summary>The root itself or something below it (case-insensitive, segment boundary).</summary>
    public static bool IsInside(string path, string root)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        path = Path.TrimEndingDirectorySeparator(path);
        return path.Equals(root, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Relative path of <paramref name="full"/> under the root, with forward slashes ("" for the root).</summary>
    public static string Relative(AllowedFolder root, string full) =>
        Path.GetRelativePath(root.Path, full) is "." ? "" : Path.GetRelativePath(root.Path, full).Replace('\\', '/');

    // ---- final-path checks ---------------------------------------------------------------------------------

    /// <summary>Opens a directory (following links) and checks its final path is inside the root's final path.</summary>
    public static bool DirectoryIsInside(string directory, AllowedFolder root)
    {
        using var handle = OpenDirectory(directory);
        return handle is not null && FinalPathIsInside(handle, root);
    }

    /// <summary>Checks an already-opened handle's final path against the root's final path.</summary>
    public static bool FinalPathIsInside(SafeFileHandle handle, AllowedFolder root)
    {
        using var rootHandle = OpenDirectory(root.Path);
        if (rootHandle is null) return false;
        var rootFinal = FinalPath(rootHandle);
        var final = FinalPath(handle);
        return rootFinal is not null && final is not null && IsInside(final, rootFinal);
    }

    public static SafeFileHandle? OpenDirectory(string path)
    {
        var handle = CreateFileW(path, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) { handle.Dispose(); return null; }
        return handle;
    }

    /// <summary>GetFinalPathNameByHandle as a normal DOS path; null for UNC/device results or on failure.</summary>
    public static string? FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(1024);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0) return null;
        if (length >= buffer.Capacity)
        {
            buffer = new StringBuilder((int)length + 1);
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0 || length >= buffer.Capacity) return null;
        }
        var path = buffer.ToString();
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return null; // network shares are never allowed
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? null : path;
    }

    private const uint FileShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

    internal static Win32Exception LastError() => new(Marshal.GetLastPInvokeError());
}
