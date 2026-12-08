using System.Runtime.InteropServices;

namespace ShotDesk.Platform;

/// <summary>Красит системную полосу заголовка окна в цвета программы (Windows 11; на Windows 10 — только тёмный режим).</summary>
public static class TitleBarTheme
{
    const int DarkMode = 20, DarkModeOld = 19, BorderColor = 34, CaptionColor = 35, TextColor = 36;

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    static int Bgr(byte r, byte g, byte b) => r | (g << 8) | (b << 16);

    public static void Apply(IntPtr hwnd, (byte R, byte G, byte B) caption, (byte R, byte G, byte B) border, (byte R, byte G, byte B) text, bool dark = true)
    {
        try
        {
            int on = dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DarkMode, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DarkModeOld, ref on, sizeof(int));
            int c = Bgr(caption.R, caption.G, caption.B), b = Bgr(border.R, border.G, border.B), t = Bgr(text.R, text.G, text.B);
            DwmSetWindowAttribute(hwnd, CaptionColor, ref c, sizeof(int));   // Windows 11: на старых системах вернёт ошибку, это нормально
            DwmSetWindowAttribute(hwnd, BorderColor, ref b, sizeof(int));
            DwmSetWindowAttribute(hwnd, TextColor, ref t, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}
