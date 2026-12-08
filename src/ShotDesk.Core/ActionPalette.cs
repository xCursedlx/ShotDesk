namespace ShotDesk.Core;

/// <summary>Цвет действия: номер оттенка 0–5 (в тексте оформления Hue0…Hue5). Встроенные действия имеют постоянные оттенки.</summary>
public static class ActionPalette
{
    public const int HueCount = 6;
    public const int None = -1;
    /// <summary>Оттенки кадров, не привязанных к действию: дежурство и брифинг.</summary>
    public const int DutyHue = 6, BriefingHue = 7;

    public static int HueOf(Settings s, ActionKind? kind)
    {
        if (kind is not { } k) return None;
        if (k == ActionKind.Pill) return 0;
        if (k == ActionKind.Vaccine) return 1;
        if (k == ActionKind.Pmp) return 2;
        if (k == ActionKind.Cert) return 3;
        // свои действия: по порядку в настройках, оттенки 4 и 5 по очереди
        var custom = s.Actions.Where(a => a.Kind != ActionKind.Pill && a.Kind != ActionKind.Vaccine
                                          && a.Kind != ActionKind.Pmp && a.Kind != ActionKind.Cert).ToList();
        var i = custom.FindIndex(a => a.Kind == k);
        return i < 0 ? None : 4 + i % 2;
    }

    /// <summary>Оттенок папки действия по её имени (для строк дерева).</summary>
    public static int HueOfFolder(Settings s, string folderName)
    {
        if (string.Equals(folderName, s.DutyFolder, StringComparison.OrdinalIgnoreCase)) return DutyHue;
        if ((string.Equals(folderName, s.BriefingFolder, StringComparison.OrdinalIgnoreCase) || string.Equals(folderName, Settings.LegacyBriefingFolder, StringComparison.OrdinalIgnoreCase))) return BriefingHue;
        var def = s.Actions.FirstOrDefault(a => string.Equals(a.Folder, folderName, StringComparison.OrdinalIgnoreCase));
        return def == null ? None : HueOf(s, def.Kind);
    }
}
