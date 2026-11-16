using System.Runtime.InteropServices;

namespace Connector.Agent;

/// <summary>
/// Colours a window's title bar in Connector blue (Windows 11 DWM). On older Windows the attributes are ignored and
/// the default title bar is shown.
/// </summary>
internal static class WindowChrome
{
    private const int DwmwaUseImmersiveDarkMode = 20; // white caption buttons
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    public static readonly Color Accent = Color.FromArgb(10, 124, 255);

    /// <summary>Applies the blue title bar now (if the handle exists) and whenever the handle is recreated.</summary>
    public static void Apply(Form form)
    {
        if (form.IsHandleCreated) Paint(form.Handle);
        form.HandleCreated += (_, _) => Paint(form.Handle);
    }

    private static void Paint(IntPtr hwnd)
    {
        Set(hwnd, DwmwaUseImmersiveDarkMode, 1);
        Set(hwnd, DwmwaCaptionColor, ColorRef(Accent));
        Set(hwnd, DwmwaBorderColor, ColorRef(Accent));
        Set(hwnd, DwmwaTextColor, ColorRef(Color.White));
    }

    private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    private static void Set(IntPtr hwnd, int attribute, int value) => DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
