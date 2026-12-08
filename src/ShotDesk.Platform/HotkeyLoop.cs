using System.Runtime.InteropServices;
using ShotDesk.Core;

namespace ShotDesk.Platform;

/// <summary>
/// Горячие клавиши через RegisterHotKey (без хуков клавиатуры). Run занимает вызвавший поток
/// и крутит цикл сообщений, пока не будет вызван Stop.
/// </summary>
public sealed class HotkeyLoop
{
    uint _threadId;

    public void Run(IReadOnlyDictionary<int, string> combos, Action<int> onPressed)
    {
        _threadId = Native.GetCurrentThreadId();
        var registered = new List<int>();
        try
        {
            foreach (var (id, combo) in combos)
            {
                var (mods, vk) = HotkeyParser.Parse(combo);
                if (!Native.RegisterHotKey(IntPtr.Zero, id, mods, vk))
                    throw new InvalidOperationException(
                        $"Не удалось занять «{combo}» (код {Marshal.GetLastWin32Error()}). Возможно, сочетание уже занято другой программой.");
                registered.Add(id);
            }
            while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                if (msg.message == Native.WM_HOTKEY) onPressed((int)msg.wParam);
        }
        finally
        {
            foreach (var id in registered) Native.UnregisterHotKey(IntPtr.Zero, id);
        }
    }

    public void Stop()
    {
        if (_threadId != 0) Native.PostThreadMessage(_threadId, Native.WM_QUIT, UIntPtr.Zero, IntPtr.Zero);
    }
}
