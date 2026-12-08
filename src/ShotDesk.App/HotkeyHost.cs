using System.Windows.Interop;
using ShotDesk.Core;
using ShotDesk.Platform;

namespace ShotDesk.UI;

/// <summary>Горячие клавиши через RegisterHotKey: скрытое окно принимает сообщение WM_HOTKEY (без хуков клавиатуры).</summary>
public sealed class HotkeyHost : IDisposable
{
    readonly HwndSource _source;
    readonly List<int> _ids = new();

    public HotkeyHost()
    {
        var p = new HwndSourceParameters("ShotDeskHotkeys", 0, 0) { WindowStyle = 0 };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
    }

    public event Action<int>? Pressed;

    public void Register(int id, string combo)
    {
        var (mods, vk) = HotkeyParser.Parse(combo);
        if (!HotkeyApi.Register(_source.Handle, id, mods, vk))
            throw new InvalidOperationException(
                $"Не удалось занять «{combo}» (код {HotkeyApi.LastError}). Возможно, сочетание занято другой программой, например запущенной консольной командой run.");
        _ids.Add(id);
    }

    /// <summary>Снимает одну клавишу (для клавиш без модификаторов: они занимаются, только пока игра в фокусе).</summary>
    public void Unregister(int id)
    {
        if (_ids.Remove(id)) HotkeyApi.Unregister(_source.Handle, id);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == HotkeyApi.WmHotkey)
        {
            handled = true;
            Pressed?.Invoke(wParam.ToInt32());
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var id in _ids) HotkeyApi.Unregister(_source.Handle, id);
        _ids.Clear();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
