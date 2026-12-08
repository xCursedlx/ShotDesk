using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>
/// Выбор брифинга для кадра по времени снимка. Шёл один брифинг: он и берётся. Шло несколько: спрашиваем, какой.
/// Ни одного: предупреждаем, что кадр снят вне брифинга, и только если человек согласен, даём выбрать вручную.
/// </summary>
public static class BriefingChoice
{
    /// <summary>
    /// Брифинг для группы кадров: если все кадры сняты в одном и том же брифинге, берётся он, иначе даём выбрать из всех.
    /// </summary>
    public static string? ChooseForGroup(MoveService mover, IReadOnlyList<string> paths,
        Func<IReadOnlyList<string>, string?>? pick, out string message)
    {
        message = "";
        var all = mover.Briefings().Select(b => b.Name).ToList();
        if (all.Count == 0) { message = "Брифингов пока нет: создайте его кнопкой «+ Брифинг»."; return null; }
        var sets = paths.Select(p => mover.BriefingsAt(p).Select(b => b.Name).ToList()).ToList();
        if (sets.All(s => s.Count == 1) && sets.Select(s => s[0]).Distinct().Count() == 1) return sets[0][0];
        var chosen = pick?.Invoke(all);
        if (chosen == null) message = "Брифинг не выбран.";
        return chosen;
    }

    /// <summary>Сколько кадров группы снято не во время этого брифинга.</summary>
    public static int OutsideCount(MoveService mover, IReadOnlyList<string> paths, string name) =>
        paths.Count(p => !mover.BriefingsAt(p).Any(b => b.Name == name));

    /// <summary>Имя выбранного брифинга; null — переносить не надо (причина в message).</summary>
    public static string? Choose(MoveService mover, string path, Func<string, bool>? confirm,
        Func<IReadOnlyList<string>, string?>? pick, out string message)
    {
        message = "";
        var all = mover.Briefings().Select(b => b.Name).ToList();
        if (all.Count == 0) { message = "Брифингов пока нет: создайте его кнопкой «+ Брифинг»."; return null; }

        var at = mover.BriefingsAt(path).Select(b => b.Name).ToList();
        if (at.Count == 1) return at[0];
        if (at.Count > 1)
        {
            var chosen = pick?.Invoke(at);
            if (chosen == null) message = "Брифинг не выбран.";
            return chosen;
        }

        var t = mover.ShotTime(path);
        var ask = confirm?.Invoke($"Кадр снят {t:dd.MM.yyyy HH:mm} (МСК), в это время брифинга не было. Выбрать брифинг вручную?") ?? false;
        if (!ask) { message = "Кадр снят вне брифинга: не перенесён."; return null; }
        var manual = pick?.Invoke(all);
        if (manual == null) message = "Брифинг не выбран.";
        return manual;
    }
}
