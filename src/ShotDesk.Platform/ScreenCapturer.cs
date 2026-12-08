using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using ShotDesk.Core;

namespace ShotDesk.Platform;

public sealed record CaptureResult(byte[] Png, string Source, int Width, int Height);

/// <summary>
/// Снимок клиентской области окна игры; если окна нет или оно свёрнуто — весь основной экран.
/// Захват копированием экрана: видит то, что на экране (для безрамочного режима этого достаточно).
/// </summary>
public sealed class ScreenCapturer
{
    public IntPtr FindGameWindow(string processName)
    {
        foreach (var p in Process.GetProcessesByName(processName))
        {
            using (p)
            {
                var h = p.MainWindowHandle;
                if (h != IntPtr.Zero) return h;
            }
        }
        return IntPtr.Zero;
    }

    sealed record FocusCache(uint Pid, string Name, bool IsGame);
    FocusCache? _focus;

    /// <summary>
    /// Игра ли в фокусе. Вызывается часто (раз в 400 мс), поэтому смотрим только процесс активного окна
    /// и запоминаем ответ для него, а не перебираем все процессы системы каждый раз.
    /// </summary>
    public bool GameInFocus(string processName)
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(fg, out var pid);
        if (pid == 0) return false;
        if (_focus is { } c && c.Pid == pid && c.Name == processName) return c.IsGame;
        bool isGame;
        try { using var p = Process.GetProcessById((int)pid); isGame = string.Equals(p.ProcessName, processName, StringComparison.OrdinalIgnoreCase); }
        catch { isGame = false; }
        _focus = new FocusCache(pid, processName, isGame);
        return isGame;
    }

    public static (int Width, int Height) ScreenSize() => (Native.GetSystemMetrics(0), Native.GetSystemMetrics(1));

    (Rectangle Rect, string Source) ResolveRect(string processName, bool fullScreen = false)
    {
        var hwnd = FindGameWindow(processName);
        if (fullScreen)
            return (GameMonitorRect(hwnd), "весь экран");
        if (hwnd != IntPtr.Zero && !Native.IsIconic(hwnd) && Native.GetClientRect(hwnd, out var rc)
            && rc.Right - rc.Left > 0 && rc.Bottom - rc.Top > 0)
        {
            var pt = new Native.POINT();
            Native.ClientToScreen(hwnd, ref pt);
            return (new Rectangle(pt.X, pt.Y, rc.Right - rc.Left, rc.Bottom - rc.Top), "окно игры");
        }
        return (new Rectangle(0, 0, Native.GetSystemMetrics(0), Native.GetSystemMetrics(1)), "весь экран");
    }

    /// <summary>Экран, на котором окно игры (если игра на втором мониторе, снимается он, а не основной); без окна игры: основной экран.</summary>
    static Rectangle GameMonitorRect(IntPtr hwnd)
    {
        try
        {
            if (hwnd != IntPtr.Zero && !Native.IsIconic(hwnd))
            {
                var mon = Native.MonitorFromWindow(hwnd, 2);   // MONITOR_DEFAULTTONEAREST
                var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
                if (mon != IntPtr.Zero && Native.GetMonitorInfo(mon, ref info))
                {
                    var r = info.rcMonitor;
                    if (r.Right > r.Left && r.Bottom > r.Top) return new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return new Rectangle(0, 0, Native.GetSystemMetrics(0), Native.GetSystemMetrics(1));
    }

    public CaptureResult Capture(string processName, bool fullScreen = false)
    {
        var (rect, source) = ResolveRect(processName, fullScreen);
        return Grab(rect, source);
    }

    /// <summary>Снимок только части кадра (зона в долях окна), например области плашки бодикамеры.</summary>
    public CaptureResult CaptureZone(string processName, Zone zone, bool fullScreen = false)
    {
        var (rect, source) = ResolveRect(processName, fullScreen);
        var part = new Rectangle(
            rect.X + (int)Math.Round(zone.X0 * rect.Width), rect.Y + (int)Math.Round(zone.Y0 * rect.Height),
            Math.Max(1, (int)Math.Round((zone.X1 - zone.X0) * rect.Width)),
            Math.Max(1, (int)Math.Round((zone.Y1 - zone.Y0) * rect.Height)));
        return Grab(part, source);
    }

    /// <summary>Вырезает зону (в долях кадра) из готового PNG, например область плашки бодикамеры из сохранённого скриншота.</summary>
    public static byte[] CropZone(byte[] png, Zone zone)
    {
        using var input = new MemoryStream(png);
        using var src = new Bitmap(input);
        var rect = new Rectangle(
            (int)Math.Round(zone.X0 * src.Width), (int)Math.Round(zone.Y0 * src.Height),
            Math.Max(1, (int)Math.Round((zone.X1 - zone.X0) * src.Width)),
            Math.Max(1, (int)Math.Round((zone.Y1 - zone.Y0) * src.Height)));
        rect.Intersect(new Rectangle(0, 0, src.Width, src.Height));
        using var part = src.Clone(rect, PixelFormat.Format32bppArgb);
        using var output = new MemoryStream();
        part.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    static CaptureResult Grab(Rectangle rect, string source)
    {
        using var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(rect.Location, Point.Empty, rect.Size, CopyPixelOperation.SourceCopy);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return new CaptureResult(ms.ToArray(), source, rect.Width, rect.Height);
    }
}
