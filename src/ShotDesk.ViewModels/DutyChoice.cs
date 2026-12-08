using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>
/// Выбор дежурства для кадра по времени снимка. Шло одно дежурство: оно и берётся. Шло несколько: спрашиваем, какое.
/// Ни одного: предупреждаем, что кадр снят вне дежурства, и только если человек согласен, даём выбрать вручную.
/// </summary>
public static class DutyChoice
{
    /// <summary>
    /// Дежурство для группы кадров: если все кадры сняты в одном и том же дежурстве, берётся оно, иначе даём выбрать из всех.
    /// </summary>
    public static string? ChooseForGroup(MoveService mover, IReadOnlyList<string> paths,
        Func<IReadOnlyList<string>, string?>? pick, out string message)
    {
        message = "";
        var all = mover.Duties().Select(d => d.Name).ToList();
        if (all.Count == 0) { message = "Дежурств пока нет: создайте его кнопкой «+ Дежурство»."; return null; }
        var sets = paths.Select(p => mover.DutiesAt(p).Select(d => d.Name).ToList()).ToList();
        if (sets.All(s => s.Count == 1) && sets.Select(s => s[0]).Distinct().Count() == 1) return sets[0][0];
        var chosen = pick?.Invoke(all);
        if (chosen == null) message = "Дежурство не выбрано.";
        return chosen;
    }

    /// <summary>Сколько кадров группы снято не во время этого дежурства.</summary>
    public static int OutsideCount(MoveService mover, IReadOnlyList<string> paths, string name) =>
        paths.Count(p => !mover.DutiesAt(p).Any(d => d.Name == name));

    /// <summary>Имя выбранного дежурства; null — переносить не надо (причина в message).</summary>
    public static string? Choose(MoveService mover, string path, Func<string, bool>? confirm,
        Func<IReadOnlyList<string>, string?>? pick, out string message)
    {
        message = "";
        var all = mover.Duties().Select(d => d.Name).ToList();
        if (all.Count == 0) { message = "Дежурств пока нет: создайте его кнопкой «+ Дежурство»."; return null; }

        var at = mover.DutiesAt(path).Select(d => d.Name).ToList();
        if (at.Count == 1) return at[0];
        if (at.Count > 1)
        {
            var chosen = pick?.Invoke(at);
            if (chosen == null) message = "Дежурство не выбрано.";
            return chosen;
        }

        var t = mover.ShotTime(path);
        var ask = confirm?.Invoke($"Кадр снят {t:dd.MM.yyyy HH:mm} (МСК), в это время дежурства не было. Выбрать дежурство вручную?") ?? false;
        if (!ask) { message = "Кадр снят вне дежурства: не перенесён."; return null; }
        var manual = pick?.Invoke(all);
        if (manual == null) message = "Дежурство не выбрано.";
        return manual;
    }
}
