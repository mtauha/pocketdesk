using System.Runtime.InteropServices;

namespace Connector.Agent;

/// <summary>
/// Seamless dark title bar (Windows 11 DWM): the caption matches the app's surface colour, the title is soft
/// off-white, and a thin muted-navy border is the only hint of the accent. Older Windows ignores these attributes.
/// </summary>
internal static class WindowChrome
{
    private const int DwmwaUseImmersiveDarkMode = 20; // light caption-button glyphs
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    public static readonly Color Surface = Color.FromArgb(15, 17, 21);     // --color-surface (dark)
    public static readonly Color Title = Color.FromArgb(214, 216, 222);    // softer than pure white
    public static readonly Color Border = Color.FromArgb(29, 58, 102);     // muted navy, from the accent family

    /// <summary>Applies the title bar now (if the handle exists) and whenever the handle is recreated.</summary>
    public static void Apply(Form form)
    {
        if (form.IsHandleCreated) Paint(form.Handle);
        form.HandleCreated += (_, _) => Paint(form.Handle);
    }

    private static void Paint(IntPtr hwnd)
    {
        Set(hwnd, DwmwaUseImmersiveDarkMode, 1);
        Set(hwnd, DwmwaCaptionColor, ColorRef(Surface));
        Set(hwnd, DwmwaBorderColor, ColorRef(Border));
        Set(hwnd, DwmwaTextColor, ColorRef(Title));
    }

    private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    private static void Set(IntPtr hwnd, int attribute, int value) => DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
