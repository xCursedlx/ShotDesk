using System.Runtime.InteropServices;

namespace ShotDesk.Platform;

/// <summary>Системные вызовы Windows. Только захват экрана и RegisterHotKey, никакого вмешательства в игру.</summary>
internal static class Native
{
    public const uint WM_HOTKEY = 0x0312;
    public const uint WM_QUIT = 0x0012;

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public UIntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] public static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint idThread, uint msg, UIntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT pt);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
}

public static class Dpi
{
    /// <summary>Без этого на экранах с масштабом 125–150% координаты окна и размер кадра расходятся.</summary>
    public static void Enable()
    {
        try { Native.SetProcessDPIAware(); }
        catch (DllNotFoundException) { }   // не Windows (проверки на другой системе)
        catch (EntryPointNotFoundException) { }
    }
}

/// <summary>Регистрация горячих клавиш для окна WPF (сообщение WM_HOTKEY приходит в его обработчик).</summary>
public static class HotkeyApi
{
    public const int WmHotkey = 0x0312;
    public static bool Register(IntPtr hwnd, int id, uint modifiers, uint vk) => Native.RegisterHotKey(hwnd, id, modifiers, vk);
    public static void Unregister(IntPtr hwnd, int id) => Native.UnregisterHotKey(hwnd, id);
    public static int LastError => System.Runtime.InteropServices.Marshal.GetLastWin32Error();
}
