namespace ShotDesk.Core;

/// <summary>Тема оформления: сама по времени смены (МСК) или закреплена вручную.</summary>
public enum ThemeMode { Auto, Day, Night }

/// <summary>Схема оформления: светлая или тёмная. День и ночь меняют оттенок внутри схемы.</summary>
public enum ThemeScheme { Light, Dark }

public static class ThemeRules
{
    /// <summary>Нужна ли тёмная (ночная) тема в данный момент. Время МСК, границы смены из настроек.</summary>
    public static bool IsNight(Settings s, DateTime nowMsk) => IsNight(s.ThemeMode, s, nowMsk);

    /// <summary>То же для оттенка, выбранного в настройках, но ещё не сохранённого.</summary>
    public static bool IsNight(ThemeMode mode, Settings s, DateTime nowMsk) => mode switch
    {
        ThemeMode.Day => false,
        ThemeMode.Night => true,
        _ => TimeRules.ShiftOf(nowMsk, s) == Shift.Night,
    };
}
