using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Kestrel.App.Helpers;

public static class WindowChromeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyLightIndustrialTitleBar(Window window)
    {
        if (window is null) return;

        if (window.IsLoaded)
        {
            ApplyAttributes(window);
        }
        else
        {
            window.SourceInitialized += (_, _) => ApplyAttributes(window);
        }
    }

    private static void ApplyAttributes(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var darkMode = 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

            var captionColor = ToColorRef(Color.FromRgb(0xEC, 0xEF, 0xF4));
            _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));

            var textColor = ToColorRef(Color.FromRgb(0x11, 0x18, 0x27));
            _ = DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref textColor, sizeof(int));

            var borderColor = ToColorRef(Color.FromRgb(0xC6, 0xCD, 0xD8));
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
        }
        catch
        {
            // Older Windows builds ignore DWMWA_CAPTION_COLOR gracefully.
        }
    }

    private static int ToColorRef(Color color) =>
        color.R | (color.G << 8) | (color.B << 16);
}
