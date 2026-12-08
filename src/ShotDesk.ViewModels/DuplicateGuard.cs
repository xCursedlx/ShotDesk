using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Перед ручным переносом: не плодить дубли. Если такой кадр в папке уже есть, спрашиваем, заменять ли его.</summary>
public static class DuplicateGuard
{
    /// <summary>True — переносить можно (дубля нет или старый файл убран в корзину). False — перенос отменён, причина в <paramref name="message"/>.</summary>
    public static bool Resolve(MoveService mover, ITrash trash, MovePlan plan, Func<string, bool>? confirm, out string message)
    {
        message = "";
        var dup = mover.FindDuplicate(plan);
        if (dup == null) return true;
        var name = System.IO.Path.GetFileName(dup);
        var (label, inAction) = mover.InspectDuplicate(dup);
        // «Вопрос? Пояснение.»: окно показывает вопрос заголовком, остальное серым текстом
        var ask = $"Заменить кадр в папке? Такой кадр уже лежит здесь: «{name}». Старый файл уйдёт в корзину, этот ляжет на его место. Если отказаться, кадр останется где был.";
        if (label != null && !inAction)
            ask = $"Заменить кадр в папке? Он уже лежит здесь как «{label}» («{name}»), а в папке «{label}» его нет.\n\nПосле замены кадр останется только здесь и без действия. Чтобы сохранить действие, откажитесь и сначала разберите кадр кнопкой «{label}» на проверке.";
        if (confirm == null || !confirm(ask)) { message = "Перенос отменён: такой кадр уже есть в папке («" + name + "»)."; return false; }
        try { trash.Delete(dup); }
        catch (Exception ex) { message = "Не удалось убрать старый файл: " + ex.Message; return false; }
        return true;
    }
}
