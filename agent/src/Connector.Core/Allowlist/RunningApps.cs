using System.Runtime.InteropServices;
using System.Text;

namespace Connector.Core.Allowlist;

public sealed record RunningWindow(IntPtr Handle, string Title, int ProcessId);

public sealed record RunningApp(AppIdentity Identity, IReadOnlyList<RunningWindow> Windows);

/// <summary>Visible, titled, top-level app windows on the user's desktop, grouped by app identity.</summary>
public sealed class RunningApps(AppIdentityResolver resolver)
{
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080;
    private const uint GwOwner = 4;
    private const int DwmwaCloaked = 14;

    public IReadOnlyList<RunningApp> List()
    {
        var ownPid = Environment.ProcessId;
        var windows = new List<RunningWindow>();
        EnumWindows((hwnd, _) =>
        {
            if (IsCandidate(hwnd))
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid != ownPid) windows.Add(new RunningWindow(hwnd, Title(hwnd), (int)pid));
            }
            return true;
        }, IntPtr.Zero);

        var byIdentity = new List<(AppIdentity Identity, List<RunningWindow> Windows)>();
        foreach (var window in windows)
        {
            if (resolver.FromProcessId(window.ProcessId) is not { } identity) continue;
            var group = byIdentity.FirstOrDefault(g => AppMatcher.SameIdentity(g.Identity, identity));
            if (group.Windows is null) byIdentity.Add((identity, [window]));
            else group.Windows.Add(window);
        }
        return byIdentity
            .Select(g => new RunningApp(g.Identity, g.Windows))
            .OrderBy(a => a.Identity.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsCandidate(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero) return false;
        if ((GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() & WsExToolWindow) != 0) return false;
        if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        return GetWindowTextLength(hwnd) > 0;
    }

    private static string Title(IntPtr hwnd)
    {
        var sb = new StringBuilder(GetWindowTextLength(hwnd) + 1);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
