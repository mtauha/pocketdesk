using System.Runtime.InteropServices;
using System.Text;

namespace Connector.Core.Locking;

/// <summary>Fallback lock probe: the session is locked when the input desktop is not "Default" or cannot be opened.</summary>
public static class InputDesktop
{
    private const uint DesktopReadObjects = 0x0001;
    private const int UoiName = 2;

    public static bool IsLocked()
    {
        var handle = OpenInputDesktop(0, false, DesktopReadObjects);
        if (handle == IntPtr.Zero)
        {
            return true; // access denied => secure desktop (lock screen)
        }
        try
        {
            var buffer = new StringBuilder(256);
            return !GetUserObjectInformation(handle, UoiName, buffer, buffer.Capacity * 2, out _)
                || !string.Equals(buffer.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseDesktop(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint desiredAccess);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder buffer, int length, out int needed);
}
