namespace ShotDesk.Core;

/// <summary>Разбор строки вида «Ctrl+Num7» в модификаторы и код клавиши Windows (без обращения к Windows API).</summary>
public static class HotkeyParser
{
    public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;

    public static (uint Mods, uint Vk) Parse(string combo)
    {
        uint mods = ModNoRepeat;
        uint vk = 0;
        foreach (var raw in combo.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var p = raw.ToLowerInvariant();
            switch (p)
            {
                case "ctrl": case "control": mods |= ModControl; break;
                case "alt": mods |= ModAlt; break;
                case "shift": mods |= ModShift; break;
                case "win": mods |= ModWin; break;
                default: vk = KeyCode(p, combo); break;
            }
        }
        if (vk == 0) throw new FormatException($"В сочетании «{combo}» нет клавиши.");
        return (mods, vk);
    }

    /// <summary>Клавиши с именами (кроме букв, цифр, Num0–9 и F1–F24): имя → код Windows.</summary>
    public static readonly IReadOnlyDictionary<string, uint> NamedKeys = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
    {
        ["Insert"] = 0x2D, ["Delete"] = 0x2E, ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22,
        ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25, ["Right"] = 0x27, ["Space"] = 0x20,
        ["NumMultiply"] = 0x6A, ["NumAdd"] = 0x6B, ["NumSubtract"] = 0x6D, ["NumDecimal"] = 0x6E, ["NumDivide"] = 0x6F,
        ["`"] = 0xC0, ["-"] = 0xBD, ["="] = 0xBB, ["["] = 0xDB, ["]"] = 0xDD, ["\\"] = 0xDC,
        [";"] = 0xBA, ["'"] = 0xDE, [","] = 0xBC, ["."] = 0xBE, ["/"] = 0xBF,
    };

    /// <summary>Сочетание без Ctrl, Alt, Shift и Win: одна клавиша. Занимать её глобально опасно, поэтому приложение держит её только пока игра в фокусе.</summary>
    public static bool IsBare(string combo) => (Parse(combo).Mods & (ModAlt | ModControl | ModShift | ModWin)) == 0;

    static uint KeyCode(string p, string combo)
    {
        if (NamedKeys.TryGetValue(p, out var named)) return named;
        if (p.Length == 4 && p.StartsWith("num") && char.IsDigit(p[3])) return 0x60u + (uint)(p[3] - '0');   // Num0..Num9
        if (p.Length >= 2 && p[0] == 'f' && int.TryParse(p.AsSpan(1), out var n) && n is >= 1 and <= 24)
            return 0x70u + (uint)(n - 1);                                                                      // F1..F24
        if (p.Length == 1 && char.IsLetterOrDigit(p[0])) return char.ToUpperInvariant(p[0]);                  // A..Z, 0..9
        throw new FormatException($"Неизвестная клавиша «{p}» в сочетании «{combo}».");
    }
}
