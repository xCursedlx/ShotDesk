namespace ShotDesk.Core;

/// <summary>Стиль интерфейса ShotDesk 2.0: «Классический» (как было) или «Новый» (оболочка с боковой панелью).
/// Выбирается в настройках и применяется при запуске программы, поэтому после смены нужен перезапуск.</summary>
public static class UiStyles
{
    public const string Classic = "classic";
    public const string New = "new";

    /// <summary>Неизвестное или пустое значение — классический стиль.</summary>
    public static string Normalize(string? value) =>
        string.Equals(value?.Trim(), New, StringComparison.OrdinalIgnoreCase) ? New : Classic;
}
