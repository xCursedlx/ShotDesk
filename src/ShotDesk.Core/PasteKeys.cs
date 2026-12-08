namespace ShotDesk.Core;

/// <summary>Распознаёт нажатие «вставить» (Ctrl+V, Shift+Insert) по потоку нажатий и отпусканий.
/// Удержание клавиши даёт повторы нажатия — засчитывается только первое, следующее — после отпускания.</summary>
public sealed class PasteKeys
{
    const int V = 0x56, Insert = 0x2D;
    bool _v, _insert;

    public bool IsPaste(int vk, bool down, bool ctrl, bool shift)
    {
        if (vk != V && vk != Insert) return false;
        bool held = vk == V ? _v : _insert;
        if (vk == V) _v = down; else _insert = down;
        if (!down || held) return false;
        return vk == V ? ctrl : shift;
    }
}
