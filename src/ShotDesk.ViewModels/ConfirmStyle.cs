namespace ShotDesk.ViewModels;

/// <summary>Подпись кнопки подтверждения и признак «опасное действие» для вопроса по его тексту. Вынесено из окна, чтобы проверять тестами.</summary>
public static class ConfirmStyle
{
    public static (string Yes, bool Danger) For(string text) => text switch
    {
        var s when s.StartsWith("Переместить в корзину") => ("В корзину", true),
        var s when s.StartsWith("Убрать") => ("Убрать", true),
        var s when s.StartsWith("Удалить безвозвратно") => ("Удалить", true),
        var s when s.StartsWith("Отбросить") => ("Отбросить", true),
        var s when s.StartsWith("Заменить") => ("Заменить", false),
        var s when s.StartsWith("Исправить") => ("Исправить", false),
        var s when s.StartsWith("Завершить") => ("Завершить", false),
        var s when s.StartsWith("Начать") => ("Начать", false),
        var s when s.StartsWith("Вернуть") => ("Вернуть", false),
        var s when s.StartsWith("Установить") => ("Установить", false),
        var s when s.StartsWith("Доступна версия") => ("Обновить", false),
        var s when s.StartsWith("Перезапустить") || s.Contains("Перезапустить ShotDesk") => ("Перезапустить", false),
        _ => ("Да", false),
    };
}
