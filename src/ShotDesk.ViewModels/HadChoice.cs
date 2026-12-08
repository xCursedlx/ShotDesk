using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Выбор события отдела (и сотрудника) для переноса кадра: рация, проверка прогулов, инвентарь.</summary>
public static class HadChoice
{
    /// <summary>Подпись выбранной папки; null — переносить не надо (причина в message).</summary>
    public static string? Choose(MoveService mover, Func<IReadOnlyList<string>, string?>? pick, out string message)
    {
        message = "";
        var labels = mover.HadTargets().Select(t => t.Label).ToList();
        if (labels.Count == 0) { message = "Событий отдела пока нет: начните его на странице «Работа отдела»."; return null; }
        var chosen = labels.Count == 1 ? labels[0] : pick?.Invoke(labels);
        if (chosen == null) message = "Событие не выбрано.";
        return chosen;
    }
}
